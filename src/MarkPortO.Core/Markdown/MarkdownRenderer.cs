// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 umineko73
//
// This file is part of MarkPortO.
//
// MarkPortO is free software: you can redistribute it and/or modify it under the terms of
// the GNU General Public License, version 3 only, as published by the Free Software Foundation.
//
// MarkPortO is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY;
// without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.
// See the GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License along with MarkPortO.
// If not, see <https://www.gnu.org/licenses/gpl-3.0.html>.

using MarkPortO.Core.Localization;
using System.Globalization;
using System.Text;
using MarkPortO.Core.IO;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Logging;
using MarkPortO.Core.Ooxml;

namespace MarkPortO.Core.Markdown;

/// <summary>
/// Builds the Markdown of one document from its model, following <c>contracts/markdown-format.md</c>.
/// The whole file is built again after each step, so a stopped run still gives a consistent result (research R13).
/// </summary>
public static partial class MarkdownRenderer
{
    /// <summary>Digits of the page number in image names: at least three (<c>page-001.png</c>).</summary>
    public const int MinimumImageDigits = 3;

    /// <summary>The Markdown of the document. The VLM results are in it unless they are written to a separate file (FR-058).</summary>
    public static string Render(DocumentRecord document) => Render(document, vlmFile: false);

    /// <summary>The separate file of the VLM results (FR-058): the page separators, the results, the usage, the failed and deleted
    /// pages.</summary>
    public static string RenderVlm(DocumentRecord document) => Render(document, vlmFile: true);

    /// <summary>The Markdown of one sheet of an xlsx that is written sheet by sheet (FR-153): the same as that of the book, with the pages
    /// of the sheet only.</summary>
    public static string Render(DocumentRecord document, SheetOutput sheet, bool vlmFile = false) => Render(document, vlmFile, sheet);

    /// <summary>One file of a sheet of an xlsx written sheet by sheet (FR-153).</summary>
    /// <param name="Sheet">The name of the sheet.</param>
    /// <param name="BaseName">The name of its files without extension: <c>&lt;book&gt;_&lt;sheet&gt;</c>, numbered when two sheets give the
    /// same name.</param>
    /// <param name="Pages">The pages of the sheet (its parts and the pages it runs over).</param>
    public sealed record SheetOutput(string Sheet, string BaseName, IReadOnlySet<int> Pages);

    /// <summary>The document is an xlsx written as one Markdown for each sheet (FR-153). An xlsx of an extractor is one Markdown: the
    /// extractor writes it.</summary>
    public static bool IsPerSheet(DocumentRecord document) =>
        document.ExcelPerSheet && document.Kind == DocumentKind.Xlsx && document.Extractor is null;

    /// <summary>The files of the sheets, in the order of the sheets; empty when the document is not written sheet by sheet.</summary>
    public static IReadOnlyList<SheetOutput> SheetOutputs(DocumentRecord document)
    {
        if (!IsPerSheet(document))
        {
            return [];
        }

        var book = Jobs.OutputNamer.Sanitize(Path.GetFileNameWithoutExtension(document.SourcePath));
        var groups = new List<(string Sheet, HashSet<int> Pages)>();
        foreach (var page in document.Pages.OrderBy(p => p.Index))
        {
            // A page without a sheet (it should not be) stays with the sheet before it.
            var sheet = page.Sheet?.Name;
            if (groups.Count == 0 || (sheet is not null && !string.Equals(groups[^1].Sheet, sheet, StringComparison.Ordinal)))
            {
                groups.Add((sheet ?? string.Empty, []));
            }

            groups[^1].Pages.Add(page.Index);
        }

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<SheetOutput>();
        foreach (var (sheet, pages) in groups)
        {
            var baseName = book + "_" + Jobs.OutputNamer.Sanitize(sheet.Length > 0 ? sheet : "Sheet");
            var name = baseName;
            for (var n = 2; !used.Add(name); n++)
            {
                name = baseName + " (" + n.ToString(CultureInfo.InvariantCulture) + ")";
            }

            result.Add(new SheetOutput(sheet, name, pages));
        }

        return result;
    }

    private static string Render(DocumentRecord document, bool vlmFile, SheetOutput? sheet = null)
    {
        var includeImages = document.Step2 == StepStatus.Done && !vlmFile;
        var hasVlm = document.Step3 != StepStatus.NotApplicable;
        var includeVlm = hasVlm && (vlmFile || !document.VlmInSeparateFile);
        var fileName = Path.GetFileName(document.SourcePath);
        var language = document.MarkdownLanguage;
        var name = Path.GetFileNameWithoutExtension(document.SourcePath);
        // The files of a sheet have names of their own (FR-153); the other parts of the Markdown are those of the book, for the pages of
        // the sheet.
        var mainName = sheet is null ? MarkdownFileName(name) : sheet.BaseName + ".md";
        var vlmName = sheet is null ? VlmFileName(name) : sheet.BaseName + "_vlm.md";
        var pages = sheet is null ? document.Pages : [.. document.Pages.Where(p => sheet.Pages.Contains(p.Index))];

        var builder = new StringBuilder();
        var title = sheet is null || sheet.Sheet.Trim().Length == 0 ? fileName : fileName + " - " + sheet.Sheet.Trim();
        builder.Append("# ").Append(MarkdownText.Escape(title).Replace("\n", " ", StringComparison.Ordinal)).Append("\n\n");
        // What the VLM read in the pictures (FR-150), by file: a picture is written once, after its first reference.
        var figures = new Dictionary<string, string>(StringComparer.Ordinal);
        if (includeVlm)
        {
            foreach (var page in document.Pages.Where(p => p.Step3 != PageStep3Status.Skipped && p.ReadAs == PageReading.Pictures
                && p.Figures is not null))
            {
                foreach (var figure in page.Figures!.Where(f => f.Text.Trim().Length > 0))
                {
                    figures.TryAdd(figure.File, figure.Text.Trim());
                }
            }
        }

        // The file of the VLM results has the text of the document on the pages where the VLM only added to it (FR-150).
        var step1InVlmFile = vlmFile && document.Pages.Any(AddsToStep1);
        // A reader of the document may not want the description (FR-151): the title, the comment of the converter and the page marks stay.
        if (document.StructureNote)
        {
            AppendStructureNote(builder, fileName, document.Kind, includeImages, document.PageImage,
                includeVlm, document.Pages.Any(p => p.Bands > 1),
                document.TableStyle, HasTableMarks(document), document.Blocks.Any(b
                    => b.JoinedToPage is not null), document.ExtractPictures && (!vlmFile || step1InVlmFile), language,
                vlmFile ? mainName : null, !vlmFile && hasVlm && document.VlmInSeparateFile ? vlmName : null,
                    figures.Count > 0, step1InVlmFile);
        }

        if (document.Converter is not null)
        {
            // The tools that made this Markdown. A line of its own, so that it can be read by a program.
            builder.Append("\n<!-- converter: ").Append(SafeComment(document.Converter))
                .Append(document.VlmModel is null ? string.Empty : "; vlm: " + SafeComment(document.VlmModel))
                .Append(document.VlmModel is null || document.VlmPrompt is null ? string.Empty
                    : "; prompt: " + SafeComment(document.VlmPrompt))
                .Append(document.Preset is null ? string.Empty : "; preset: " + SafeComment(document.Preset))
                .Append(" -->\n");
        }

        if (includeVlm && TryUsageLine(pages, language) is { } usageLine)
        {
            builder.Append('\n').Append(usageLine).Append('\n');
            if (pages.Where(p => !p.IsDeleted && p.CostUsd.HasValue).Sum(p => p.CostUsd) is > 0 and var total)
            {
                builder.Append("> ").Append(Loc.M("**VLM cost**: {0} US dollars in total", language,
                    total.ToString("0.####", CultureInfo.InvariantCulture))).Append('\n');
            }
        }

        var effectivePages = DocxPageAssigner.EffectivePages(document.Blocks, document.Pages.Count);
        var blockTexts = JoinTableParts(document.Blocks, effectivePages, language);
        var vlmTexts = includeVlm ? VlmTableJoiner.Join(document, effectivePages, language) : new Dictionary<int, string>();
        if (includeVlm && document.Step1Tables != Step1TablesMode.Off)
        {
            vlmTexts = Step1Tables.Apply(document, effectivePages, vlmTexts, language);
        }

        if (includeVlm && document.DropRepeatedTables)
        {
            vlmTexts = VlmRepeatedTables.Apply(document, vlmTexts, language);
        }

        foreach (var page in pages.OrderBy(p => p.Index))
        {
            builder.Append('\n');
            AppendPage(builder, document, page, effectivePages, blockTexts, vlmTexts, figures, includeImages,
                includeVlm, vlmFile, language);
        }

        return builder.ToString().TrimEnd('\n') + "\n";
    }

    /// <summary>The name of the image file of a page: <c>images/page-003.png</c>.</summary>
    public static string ImageFileName(int pageIndex, int pageCount)
    {
        var digits = Math.Max(MinimumImageDigits, pageCount.ToString(CultureInfo.InvariantCulture).Length);
        return "images/page-" + pageIndex.ToString("D" + digits, CultureInfo.InvariantCulture) + ".png";
    }

    /// <summary>The name of the file of a picture of the document (FR-133): <c>pictures/page-003-1.png</c>, the first picture on page
    /// 3.</summary>
    public static string PictureFileName(int pageIndex, int pageCount, int number, string extension)
    {
        var digits = Math.Max(MinimumImageDigits, pageCount.ToString(CultureInfo.InvariantCulture).Length);
        return "pictures/page-" + pageIndex.ToString("D" + digits, CultureInfo.InvariantCulture) + "-"
            + number.ToString(CultureInfo.InvariantCulture) + extension;
    }

    private static void AppendStructureNote(
        StringBuilder builder, string fileName, DocumentKind kind, bool includeImages,
        PageImageStyle pageImage, bool includeVlm, bool hasBands, TableStyle tableStyle, bool hasMergedCells, bool hasJoinedTables, bool hasPictures,
        string language, string? mainFile, string? vlmFile, bool hasFigures, bool step1InVlmFile)
    {
        void Line(string text) => builder.Append("> ").Append(text).Append('\n');

        Line(Loc.M("**About this Markdown**", language));
        builder.Append(">\n");
        Line(Loc.M("- Source file: `{0}`", language, fileName.Replace("`", string.Empty, StringComparison.Ordinal)));
        Line(Loc.M(
            "- Page separator: `<!-- page: N -->` (N is the page number). Everything from this line to the next separator is the content of that page.",
            language));
        Line(includeImages
            ? pageImage == PageImageStyle.Reference
                ? Loc.M(
                    "- Page images (Step2): `<!-- page-image: images/page-NNN.png -->`. The file of an image of the page as it is printed. It is a comment, so a Markdown viewer does not show it.",
                    language)
                : pageImage == PageImageStyle.Link
                    ? Loc.M(
                        "- Page images (Step2): `[Page N](images/page-NNN.png)`. A link to the file of an image of the page as it is printed. A Markdown viewer shows the link, not the image.",
                        language)
                    : Loc.M("- Page images (Step2): `![Page N](images/page-NNN.png)`. An image of the page as it is printed.", language)
            : Loc.M("- Page images (Step2): not included in this Markdown. The image files are saved in `images/`.", language));
        Line(includeVlm
            ? Loc.M(
                "- VLM results (Step3): between `<!-- vlm:begin page=N -->` and `<!-- vlm:end -->`. The text read from the image. The usage is written in `<!-- usage page=N prompt=… completion=… total=… -->`.",
                language)
            : vlmFile is not null
                ? Loc.M("- VLM results (Step3): not included in this Markdown. They are in `{0}`.", language, vlmFile)
                : Loc.M("- VLM results (Step3): not included in this Markdown.", language));
        if (hasPictures)
        {
            Line(Loc.M(
                "- Pictures of the document (Step1): `![text](pictures/page-NNN-K.png)`, or an `img` tag with `src`, `alt` and `width` (in pixels, as wide as in the document) when the size is known. The file of a picture in the document, or of a drawn shape cut out of the page image (K counts them on page NNN); the same picture is one file.",
                language));
        }

        if (mainFile is not null)
        {
            Line(step1InVlmFile
                ? Loc.M(
                    "- The text of the document is in `{0}`. This file has the results of Step3: on a page that the VLM read whole, what it read; on the other pages, the text of the document with what the VLM read in its figures.",
                    language, mainFile)
                : Loc.M("- The text of the document is in `{0}`. This file has only the results of Step3.", language, mainFile));
        }

        if (hasFigures)
        {
            Line(Loc.M(
                "- What the VLM read in a figure (Step3): a quote after the figure, between `<!-- vlm:figure picture=pictures/page-NNN-K.png -->` and `<!-- vlm:figure-end -->`. The VLM read the figure on its own and wrote only what the text around it does not have.",
                language));
        }

        if (includeVlm && hasBands)
        {
            Line(Loc.M(
                "- Pages read in bands: `<!-- vlm:begin page=N bands=M -->`. A page with many lines was read in M parts, from the top, and the results were joined.",
                language));
        }

        Line(Loc.M(
            "- Deleted pages: a quote that starts with `> **{0}**`, after the marker `<!-- deleted page=N -->`. A page that was marked with an X in the original document. The text and the image reference of the page are not included.",
            language, Loc.M("[Deleted page]", language)));
        if (hasMergedCells)
        {
            Line(tableStyle switch
            {
                TableStyle.Pipe => Loc.M(
                    "- Merged table cells: a Markdown table cannot merge cells, so each cell that a merged cell covers has the value of the merged cell. The header row cannot be merged: its value is repeated. An empty cell is left empty.",
                    language),
                TableStyle.Html => Loc.M(
                    "- Tables are written as HTML tables, and a merged cell is one cell with `rowspan` and `colspan`. The header row cannot be merged: its value is repeated. An empty cell is left empty.",
                    language),
                _ => Loc.M(
                    "- Merged table cells: `<` is merged with the cell on its left, `^` with the cell above (the notePM style). A Markdown table cannot merge cells, so a cell that is hidden by a merged cell is written as `<` or `^`. The header row cannot be merged: its value is repeated. An empty cell is left empty.",
                    language),
            });
        }

        if (hasJoinedTables)
        {
            Line(Loc.M(
                "- A table that runs over several pages is one table, written where it starts. On the later pages a quote tells that the rows were joined to the table of the first page.",
                language));
        }

        if (kind == DocumentKind.Xlsx)
        {
            Line(Loc.M(
                "- Sheets (xlsx): `<!-- sheet: name part=2/3 columns=I:P -->`. Written on every page; it shows which sheet and which columns. When a sheet with many columns is split into several images, the part is 2/3 and so on.",
                language));
        }
    }

    private static string? TryUsageLine(IReadOnlyList<PageRecord> pages, string language)
    {
        var read = pages.Where(p => p.ReadsInStep3 && !(p.Step3 == PageStep3Status.Done && p.ReadAs == PageReading.None)).ToList();
        if (read.Count == 0)
        {
            return null;
        }

        var withUsage = read.Where(p => p.Usage is { IsAvailable: true }).ToList();
        if (withUsage.Count == 0)
        {
            return Loc.M("> **VLM usage**: **unavailable** (pages: {0}, pages with usage: 0)", language, read.Count);
        }

        string Sum(IEnumerable<int?> values) =>
            values.Any(v => v.HasValue)
                ? values.Sum(v => v ?? 0).ToString(CultureInfo.InvariantCulture)
                : Loc.M("unavailable", language);

        return Loc.M(
            "> **VLM usage**: total prompt={0} completion={1} total={2} (pages: {3}, pages with usage: {4})",
            language,
            Sum(withUsage.Select(p => p.Usage!.PromptTokens)),
            Sum(withUsage.Select(p => p.Usage!.CompletionTokens)),
            Sum(withUsage.Select(p => p.Usage!.TotalTokens)),
            read.Count,
            withUsage.Count);
    }

    private static void AppendPage(
        StringBuilder builder,
        DocumentRecord document,
        PageRecord page,
        IReadOnlyList<int> effectivePages,
        IReadOnlyList<string> blockTexts,
        IReadOnlyDictionary<int, string> vlmTexts,
        Dictionary<string, string> figures,
        bool includeImages,
        bool includeVlm,
        bool vlmOnly,
        string language)
    {
        builder.Append("<!-- page: ").Append(page.Index.ToString(CultureInfo.InvariantCulture)).Append(" -->\n");
        if (page.Sheet is { } sheet)
        {
            builder.Append("<!-- sheet: ").Append(SafeComment(sheet.Name))
                .Append(" part=").Append(sheet.Part.ToString(CultureInfo.InvariantCulture)).Append(
                    '/').Append(sheet.PartCount.ToString(CultureInfo.InvariantCulture))
                .Append(" columns=").Append(sheet.ColumnRange).Append(" -->\n");
        }

        if (page.IsDeleted)
        {
            // A mark that does not depend on the language, then the quote in the language of the job.
            builder.Append("<!-- deleted page=").Append(page.Index.ToString(CultureInfo.InvariantCulture)).Append(" -->\n");
            var where = PageLabel.Text(page.SourceLabel, language);
            var notice = page.ImageFile.Length > 0
                ? Loc.M(
                    "{0} of the original document was excluded because an X was drawn over the whole page. The image is saved as `{1}`.",
                    language, where, page.ImageFile)
                : Loc.M("{0} of the original document was excluded because an X was drawn over the whole page.", language, where);
            builder.Append("\n> **").Append(Loc.M("[Deleted page]", language)).Append("** ").Append(notice).Append('\n');
            return;
        }

        if (includeImages && page.ImageFile.Length > 0)
        {
            if (document.PageImage == PageImageStyle.Reference)
            {
                // A comment: a viewer does not show it, a program or a model can read the path (FR-149).
                builder.Append("<!-- page-image: ").Append(page.ImageFile).Append(" -->\n");
            }
            else if (document.PageImage == PageImageStyle.Link)
            {
                // A link: a viewer shows the link, not the image (FR-149).
                builder.Append("\n[").Append(Loc.M("alt|Page {0}", language, page.Index)).Append("](").Append(page.ImageFile).Append(")\n");
            }
            else
            {
                builder.Append("\n![").Append(Loc.M("alt|Page {0}", language,
                    page.Index)).Append("](").Append(page.ImageFile).Append(")\n");
            }
        }

        if (page.IsBlank)
        {
            builder.Append("\n> ").Append(Loc.M("This page is blank.", language)).Append('\n');
        }

        // The file of the VLM results has the text of the document too, where the VLM only added to it (FR-150): read alone, it has the
        // pictures and the text.
        var addsToStep1 = AddsToStep1(page);
        var pending = new StringBuilder(); // what was read in the pictures of the block before, kept for after its caption
        for (var i = 0; i < document.Blocks.Count && (!vlmOnly || addsToStep1); i++)
        {
            if (effectivePages[i] != page.Index || blockTexts[i].Length == 0)
            {
                continue;
            }

            builder.Append('\n').Append(MarkdownText.ResolveMarks(blockTexts[i], TableStyleOf(document, blockTexts[i]),
                MathStyleOf(document))).Append('\n');
            builder.Append(pending);
            pending.Clear();

            // A figure, its caption, then what was read in it: the reading does not come between a figure and its caption.
            AppendFigures(pending, blockTexts[i], figures, language, document.Blocks[i].HasDrawing ? page.ImageFile : null);
            var next = i + 1;
            while (next < document.Blocks.Count && (effectivePages[next] != page.Index || blockTexts[next].Length == 0))
            {
                next++;
            }

            if (next >= document.Blocks.Count || !IsCaption(blockTexts[next]))
            {
                builder.Append(pending);
                pending.Clear();
            }
        }

        builder.Append(pending);

        if (includeVlm)
        {
            AppendVlm(builder, page, vlmTexts);
        }
    }

    /// <summary>
    /// The way the tables in the text of a block are written (FR-160). A block of code is not a table, whatever its lines look like. The
    /// text that is sent to the VLM, the text of the chunks and the Markdown of an extractor do not use this: see the contract in
    /// <c>specs/003-table-output-compatibility/contracts/table-style.md</c>.
    /// </summary>
    internal static TableStyle TableStyleOf(DocumentRecord document, string blockText) =>
        document.TableStyle == TableStyle.NotePm || CodeText.IsBlock(blockText) ? TableStyle.NotePm : document.TableStyle;

    /// <summary>
    /// The way the equations of the blocks are written (FR-200): LaTeX only where the document was read by a version that keeps it, and
    /// only for the equations that MarkPortO reads from a docx or pptx. The Markdown of an extractor and the text of the VLM have none of
    /// the marks, and are not changed.
    /// </summary>
    internal static MathStyle MathStyleOf(DocumentRecord document) =>
        document is { MathStyle: MathStyle.Latex, MathRead: true, Extractor: null, Kind: DocumentKind.Docx or DocumentKind.Pptx }
            ? MathStyle.Latex : MathStyle.Text;

    public const string MathFallbackWarning = "MathLatexFallback";

    public const string MathNeedsReadWarning = "MathLatexNeedsRead";

    /// <summary>The warnings about the equations (FR-200): in the LaTeX style, an equation that stayed a line of text, and a document that
    /// was read before LaTeX was kept and so is written as text. They are of the Markdown that is written now.</summary>
    internal static void MathWarnings(DocumentRecord document)
    {
        document.RemoveWarnings(MathFallbackWarning);
        document.RemoveWarnings(MathNeedsReadWarning);
        if (document is not { MathStyle: MathStyle.Latex, Extractor: null, Kind: DocumentKind.Docx or DocumentKind.Pptx })
        {
            return;
        }

        if (!document.MathRead)
        {
            document.AddWarningOnce(new Warning(MathNeedsReadWarning, Loc.T(
                "This document was converted before equations could be written as LaTeX, so its equations and its $ are written as text. Convert it again to get LaTeX.")));
            return;
        }

        var fallback = document.Blocks.Sum(b => MathText.FallbackCount(b.Markdown));
        if (fallback > 0)
        {
            document.AddWarningOnce(new Warning(MathFallbackWarning, Loc.T(
                "{0} equation(s) could not be written as LaTeX without losing their structure, and are written as text.", fallback)));
        }
    }

    /// <summary>Whether the note about the way tables are written is needed: the notePM style as before (any mark in a block), the plain
    /// pipe style when a cell is covered by a merged cell, the HTML style when there is a table.</summary>
    private static bool HasTableMarks(DocumentRecord document) => document.TableStyle switch
    {
        TableStyle.Pipe => document.Blocks.Any(b => b.Markdown.Contains(MarkdownText.MergedLeft, StringComparison.Ordinal)
            || b.Markdown.Contains(MarkdownText.MergedUp, StringComparison.Ordinal)),
        TableStyle.Html => document.Blocks.Any(b => b.Kind is BlockKind.Table or BlockKind.SheetTable),
        _ => document.Blocks.Any(b => MarkdownText.HasMarks(b.Markdown)),
    };

    /// <summary>The VLM only added to the text of Step1 on the page, or did not read it (FR-150): the text of the page is that of
    /// Step1.</summary>
    /// <remarks>
    /// A page of joined table rows only, that is not sent (FR-117), has the text of Step1 too: the quote that tells where its rows went.
    /// Without it,
    /// the page would be empty in the file of the VLM and in the preview.
    /// </remarks>
    private static bool AddsToStep1(PageRecord page) =>
        (page.Step3 == PageStep3Status.Done && page.ReadAs is PageReading.Pictures or PageReading.None)
        || (page.Step3 == PageStep3Status.Skipped && page.IsJoinedTableOnly && !page.IsDeleted);

    /// <summary>A block that reads as the caption of a figure: one short line that starts with 図, 表, Figure, Fig., Table or Chart (and has
    /// no picture of its own).</summary>
    internal static bool IsCaption(string block)
    {
        var text = block.Trim().TrimStart('*', '_').TrimStart();
        return text.Length is > 0 and <= 200
            && !text.Contains('\n', StringComparison.Ordinal)
            && Pipeline.PictureFiles.References(text).Count == 0
            && CaptionStart().IsMatch(text);
    }

    [System.Text.RegularExpressions.GeneratedRegex(
        @"^(?:(?:図|表|グラフ)\s*[0-9０-９A-Za-z一-九十\-‐.．:：]|(?:Figure|Fig\.|Table|Chart)\s*[0-9]|(?:Figure|Fig\.|Table|Chart)\s+[A-Z][0-9.\-:]*(?:\s|$))",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex CaptionStart();

    /// <summary>The start of what the VLM read in a picture (FR-150), with the file of the picture; it ends with
    /// <see cref="FigureEnd"/>.</summary>
    public const string FigureStart = "<!-- vlm:figure picture=";

    public const string FigureEnd = "<!-- vlm:figure-end -->";

    /// <summary>After a block, what the VLM read in each of its pictures (FR-150), as a quote between two comments. Each is written once
    /// (it is taken out of <paramref name="figures"/>).</summary>
    /// <param name="drawing">The page image, when the block has drawn shapes that were read in it (a Word drawing); null otherwise.</param>
    private static void AppendFigures(StringBuilder builder, string block, Dictionary<string, string> figures,
        string language, string? drawing = null)
    {
        if (figures.Count == 0)
        {
            return;
        }

        var files = Pipeline.PictureFiles.References(block).Select(r => r.File);
        foreach (var file in drawing is { Length: > 0 } ? files.Append(drawing) : files)
        {
            if (!figures.Remove(file, out var text))
            {
                continue;
            }

            builder.Append('\n').Append(FigureStart).Append(SafeComment(file)).Append(" -->\n")
                .Append("> **").Append(Loc.M("What the VLM read in the figure", language)).Append("**\n>\n");
            foreach (var line in MarkdownText.NeutraliseMarkers(text).Split('\n'))
            {
                builder.Append(line.TrimEnd('\r').Length == 0 ? ">" : "> " + line.TrimEnd('\r')).Append('\n');
            }

            builder.Append(FigureEnd).Append('\n');
        }
    }

    /// <summary>
    /// The text of each block as it is written in the Markdown of the document. A table that runs over several pages was cut at the page
    /// breaks (the text sent with each page image is only the rows of the page); here the parts are one table, written where the table
    /// starts, and
    /// on the later pages a quote tells where the rows went.
    /// </summary>
    internal static string[] JoinTableParts(IReadOnlyList<Block> blocks, IReadOnlyList<int> effectivePages, string language)
    {
        var texts = blocks.Select(b => b.Markdown).ToArray();
        var head = -1;
        var paragraphHead = -1;
        for (var i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            if (block.Kind == BlockKind.Paragraph)
            {
                // The part of a paragraph after a page break goes back to the paragraph (FR-091).
                if (block.JoinedToPage is null)
                {
                    paragraphHead = i;
                }
                else if (paragraphHead >= 0 && effectivePages[paragraphHead] == block.JoinedToPage
                    && CodeText.IsBlock(texts[paragraphHead]) && CodeText.IsBlock(block.Markdown))
                {
                    // The lines of a code block after a page break go back to the code block.
                    texts[paragraphHead] = CodeText.Join(texts[paragraphHead], block.Markdown);
                    texts[i] = "> " + Loc.M("The rest of this code is joined to the code on page {0}.", language, block.JoinedToPage.Value);
                }
                else if (paragraphHead >= 0 && effectivePages[paragraphHead] == block.JoinedToPage)
                {
                    texts[paragraphHead] += ParagraphJoin.Separator(texts[paragraphHead], block.Markdown) + block.Markdown;
                    texts[i] = "> " + Loc.M("The rest of this paragraph is joined to the paragraph on page {0}.",
                        language, block.JoinedToPage.Value);
                }

                continue;
            }

            if (block.Kind is not (BlockKind.Table or BlockKind.SheetTable))
            {
                continue;
            }

            if (block.JoinedToPage is null)
            {
                head = i;
                continue;
            }

            // A part whose first part is not there (its page was a deleted page) stays a table of its own.
            if (head < 0 || effectivePages[head] != block.JoinedToPage)
            {
                continue;
            }

            // The first two lines of a part are its header row (the repeated header, or an empty one): they are not rows of the joined
            // table.
            texts[head] += "\n" + string.Join('\n', block.Markdown.Split('\n').Skip(2));
            texts[i] = "> " + Loc.M("The rows of this table are joined to the table on page {0}.", language, block.JoinedToPage.Value);
        }

        return texts;
    }

    private static void AppendVlm(StringBuilder builder, PageRecord page, IReadOnlyDictionary<int, string> vlmTexts)
    {
        var number = page.Index.ToString(CultureInfo.InvariantCulture);
        switch (page.Step3)
        {
            case PageStep3Status.Skipped when page.IsBlank:
                builder.Append("\n<!-- vlm:skipped page=").Append(number).Append(" reason=\"blank page\" -->\n");
                break;
            case PageStep3Status.Skipped when page.IsOutOfRange:
                builder.Append("\n<!-- vlm:skipped page=").Append(number).Append(" reason=\"out of range\" -->\n");
                break;
            case PageStep3Status.Skipped when page.IsJoinedTableOnly:
                builder.Append("\n<!-- vlm:skipped page=").Append(number).Append(" reason=\"joined table\" -->\n");
                break;
            case PageStep3Status.Done when page.ReadAs == PageReading.None:
                builder.Append("\n<!-- vlm:skipped page=").Append(number).Append(" reason=\"step1 text\" -->\n");
                break;
            case PageStep3Status.Done when page.ReadAs == PageReading.Pictures:
                builder.Append(UsageComment(page));
                break;
            case PageStep3Status.Done when page.VlmText is not null:
                builder.Append("\n<!-- vlm:begin page=").Append(number)
                    .Append(page.Bands > 1 ? " bands=" + page.Bands.ToString(CultureInfo.InvariantCulture) : string.Empty)
                    .Append(" -->\n")
                    .Append(MarkdownText.NeutraliseMarkers(vlmTexts.TryGetValue(page.Index, out var joined) ? joined : page.VlmText.Trim()))
                    .Append("\n<!-- vlm:end -->\n");
                builder.Append(UsageComment(page));
                break;
            case PageStep3Status.Failed:
                builder.Append("\n<!-- vlm:failed page=").Append(number).Append(" reason=\"")
                    .Append(SafeComment(page.Error ?? "unknown error").Replace("\"", "'", StringComparison.Ordinal))
                    .Append("\" -->\n");
                break;
        }
    }

    private static string UsageComment(PageRecord page)
    {
        var number = page.Index.ToString(CultureInfo.InvariantCulture);
        if (page.Usage is not { IsAvailable: true } usage)
        {
            return $"<!-- usage page={number} unavailable -->\n";
        }

        string Part(string name, int? value) => value.HasValue ? $" {name}={value.Value.ToString(CultureInfo.InvariantCulture)}"
            : string.Empty;
        var cost = page.CostUsd is { } c ? " cost=" + c.ToString("0.####", CultureInfo.InvariantCulture) : string.Empty;
        return $"<!-- usage page={number}{Part("prompt", usage.PromptTokens)}{Part("completion", usage.CompletionTokens)}"
            + $"{Part("total", usage.TotalTokens)}{cost} -->\n";
    }

    /// <summary>Text for inside an HTML comment: no <c>--</c> or line breaks, and no secret.</summary>
    private static string SafeComment(string text)
    {
        var cleaned = SecretRegistry.Shared.Redact(text)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("--", "- -", StringComparison.Ordinal);
        return cleaned.Trim();
    }

    /// <summary>Writes the Markdown file of a document atomically (UTF-8 without BOM).</summary>
    public static void Write(DocumentRecord document)
    {
        MathWarnings(document);
        var name = Path.GetFileNameWithoutExtension(document.SourcePath);
        var separateVlm = document.VlmInSeparateFile && document.Step3 != StepStatus.NotApplicable;
        var sheets = SheetOutputs(document);
        if (sheets.Count > 0)
        {
            // One Markdown for each sheet (FR-153): no Markdown of the whole book, so that nothing is written twice.
            var written = sheets.Select(s => s.BaseName).ToList();
            DeleteSheetFiles(document, keep: written);
            DeleteQuietly(Path.Combine(document.OutputFolder, MarkdownFileName(name)));
            DeleteQuietly(Path.Combine(document.OutputFolder, VlmFileName(name)));
            DeleteQuietly(Path.Combine(document.OutputFolder, ChunksWriter.FileName(name)));

            // A warning of the chunks is of this run: one sheet that could not be written keeps it, though the next one was.
            document.RemoveWarnings(ChunksWriter.FailedWarning);
            foreach (var sheet in sheets)
            {
                AtomicFile.WriteAllText(Path.Combine(document.OutputFolder, sheet.BaseName + ".md"), Render(document, sheet));
                var sheetVlm = Path.Combine(document.OutputFolder, sheet.BaseName + "_vlm.md");
                if (separateVlm)
                {
                    AtomicFile.WriteAllText(sheetVlm, Render(document, sheet, vlmFile: true));
                }
                else
                {
                    DeleteQuietly(sheetVlm);
                }

                ChunksWriter.Write(document, Path.Combine(document.OutputFolder, sheet.BaseName + "_chunks.jsonl"),
                    sheet.BaseName + ".md", sheet.Pages, oneOfMany: true);
            }

            document.SheetFiles = written;
            return;
        }

        // Written as one Markdown (again): the files of the sheets of an earlier run are of no use.
        DeleteSheetFiles(document, keep: []);
        document.SheetFiles = null;

        var path = Path.Combine(document.OutputFolder, MarkdownFileName(name));
        if (document.Extractor is null)
        {
            AtomicFile.WriteAllText(path, Render(document));
        }

        var vlmPath = Path.Combine(document.OutputFolder, VlmFileName(name));
        if (separateVlm)
        {
            AtomicFile.WriteAllText(vlmPath, RenderVlm(document));
        }
        else
        {
            // The results went back into the Markdown of the document (or Step3 was switched off): the file of an earlier run is of no use.
            DeleteQuietly(vlmPath);
        }

        // The chunks for retrieval follow the Markdown: they are written again each time it is (FR-152).
        ChunksWriter.Write(document);
    }

    /// <summary>Removes the files of the sheets that were written before (FR-153), except those of <paramref name="keep"/>; no other
    /// file.</summary>
    public static void DeleteSheetFiles(DocumentRecord document, IReadOnlyCollection<string> keep)
    {
        foreach (var baseName in document.SheetFiles ?? [])
        {
            if (keep.Contains(baseName, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var suffix in new[] { ".md", "_vlm.md", "_chunks.jsonl" })
            {
                DeleteQuietly(Path.Combine(document.OutputFolder, baseName + suffix));
            }
        }
    }

    private static void DeleteQuietly(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>The file of the VLM results of a document (FR-058): the document name plus <c>_vlm.md</c>.</summary>
    public static string VlmFileName(string nameWithoutExtension) =>
        Jobs.OutputNamer.Sanitize(nameWithoutExtension) + "_vlm.md";

    /// <summary>The Markdown file name of a document: the document name without extension plus <c>.md</c>.</summary>
    public static string MarkdownFileName(string nameWithoutExtension) =>
        Jobs.OutputNamer.Sanitize(nameWithoutExtension) + ".md";
}
