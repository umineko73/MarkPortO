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
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Markdown;

namespace MarkPortO.Core.Ooxml;

/// <summary>A paragraph or table of a docx body, with the plain text that is searched for in the PDF (see DocxPageAssigner).</summary>
/// <param name="Block">The block as Markdown. <see cref="Block.PageIndex"/> is not set yet.</param>
/// <param name="SearchText">Text without Markdown marks, used to find the block in the PDF text.</param>
/// <param name="Table">The rows of a table block, so that a table that runs over several pages can be cut at the page breaks.</param>
public sealed record DocxBlock(Block Block, string SearchText, DocxTable? Table = null)
{
    /// <summary>The page (1-based) of each row of <see cref="Table"/>, set by <see cref="DocxPageAssigner"/>; null when the rows were not
    /// placed.</summary>
    public IReadOnlyList<int>? RowPages { get; set; }

    /// <summary>
    /// The text of a text box, a chart or a SmartArt diagram: a PDF lists it after the text of the page, not where it is in the document,
    /// so
    /// the search for it does not move the place where the next block is looked for.
    /// </summary>
    public bool Floating { get; init; }

    /// <summary>
    /// A plain paragraph (no link, note mark or picture in it): its Markdown is its text, escaped, so it can be cut where a page ends and
    /// written
    /// again as two paragraphs (FR-091).
    /// </summary>
    public bool Splittable { get; init; }

    /// <summary>A line of the table of contents: its text (a title, a dot leader, a page number) is not the text of the PDF, so no warning
    /// when its page is not found.</summary>
    public bool IsToc { get; init; }

    /// <summary>For a chart or a SmartArt diagram of a table cell, written after the table: the row of the table it is in.</summary>
    public int? TableRow { get; init; }

    /// <summary>The parts of a paragraph that runs over a page break, set by <see cref="DocxPageAssigner"/>; null when it is on one
    /// page.</summary>
    public IReadOnlyList<ParagraphSegment>? Segments { get; set; }

    /// <summary>The lines of a code block (FR-140), so that a code block that runs over several pages can be cut at the page breaks; null
    /// for other blocks.</summary>
    public IReadOnlyList<string>? CodeLines { get; init; }

    /// <summary>The page (1-based) of each line of <see cref="CodeLines"/>, set by <see cref="DocxPageAssigner"/>; null when the lines were
    /// not placed.</summary>
    public IReadOnlyList<int>? CodeLinePages { get; set; }
}

/// <summary>The part of a paragraph that is on one page: its place in the normalized text, the page (1-based), and where it ends in the
/// text of the PDF.</summary>
public sealed record ParagraphSegment(int Start, int End, int Page, int HaystackEnd);

/// <summary>The rows of a table, as Markdown cells and as the plain text of the cells that the PDF is searched for.</summary>
/// <param name="Rows">The cells of each row as written in the Markdown table (merged cells are marks).</param>
/// <param name="PlainRows">The plain text of the cells of each row (no marks), in order.</param>
/// <param name="HasHeader">The first row is a header row of the table (FR-060).</param>
/// <param name="RepeatsHeader">Word repeats the first row at the top of every page.</param>
public sealed record DocxTable(IReadOnlyList<IReadOnlyList<string>> Rows, IReadOnlyList<IReadOnlyList<string>> PlainRows,
    bool HasHeader, bool RepeatsHeader);

/// <summary>The shapes of one paragraph of the body, with the block they belong to.</summary>
/// <param name="HostBlockIndex">
/// Index (in <see cref="DocxContent.Blocks"/>) of the block of the paragraph the shapes are anchored in. A paragraph
/// without text has no block of its own: it counts as part of the block before it (-1 before the first block).
/// </param>
/// <param name="Boxes">The drawn shapes, for the "×" check (FR-012); none for a paragraph in a table cell.</param>
/// <param name="Crops">The drawings of the paragraph that are cut out of the page image (FR-136), each as one picture.</param>
/// <param name="HostHasText">The paragraph has text, so <paramref name="HostBlockIndex"/> is its own block; without text, the drawings may
/// be on the next page.</param>
/// <param name="AnchorText">The plain text of the paragraph, to find how far down the page it is; null without text (then the end of the
/// block before it is used).</param>
/// <param name="Row">For a paragraph in a table cell: the row of the table (the block <paramref name="HostBlockIndex"/>) whose page the
/// drawings are on.</param>
/// <param name="CropsCoverAll">Every drawing of <paramref name="Boxes"/> is in <paramref name="Crops"/>: when they are all found, Step3
/// need not read the drawing from the page image.</param>
/// <param name="RightToLeft">The paragraph, or a run of it with a drawing, is written from the right to the left: the first of its inline
/// pictures need not be the left one.</param>
public sealed record DocxShapes(
    int HostBlockIndex,
    IReadOnlyList<ShapeBox> Boxes,
    IReadOnlyList<DocxCrop>? Crops = null,
    bool HostHasText = true,
    string? AnchorText = null,
    int? Row = null,
    bool CropsCoverAll = false,
    IReadOnlyList<DocxCrop>? Pictures = null,
    bool RightToLeft = false);

/// <summary>
/// Drawings of a paragraph that are cut out of the page image as one picture (FR-136). Their place is worked out when the pages are known:
/// <see cref="Area"/>
/// when the document places them on the page; otherwise only their size is known (<see cref="Width"/> and <see cref="Height"/>, parts of
/// the page, and
/// <see cref="Left"/> when the place across is known), and the PDF of the page shows how far down they are.
/// </summary>
/// <param name="Mark">The mark of the cut-out picture (<see cref="PictureCollector.AddShape"/>). When it is not cut out, the pictures of
/// the drawings are written in its place (<see cref="PictureCollector.SetFallback"/>).</param>
/// <param name="Block">The block of its own that has the mark (it is put on the page where the drawings are found); null in a table cell,
/// whose row has the mark.</param>
/// <param name="Top">How far down the drawings are, as a part of the page: from the top of the paragraph when
/// <paramref name="FollowsParagraph"/>, else from the top of the page.</param>
/// <param name="BandLeft">The left margin of the page, as a part of the page: a drawing whose place across is not known is between the
/// margins.</param>
/// <param name="BandRight">The right margin of the page, as a part of the page from its left edge.</param>
/// <param name="OnInlinePicture">Boxes of words that are a drawing only where they are laid over an inline picture of their paragraph
/// (<see cref="DocxReader.MarksOnInlinePicture"/>): elsewhere they are only their text, and are not cut out.</param>
/// <param name="Parts">The drawings of a crop whose <paramref name="Area"/> is known, each where it is on the page; null when that is not
/// known for all of them.</param>
public sealed record DocxCrop(
    string Mark,
    Block? Block,
    ShapeArea? Area,
    double? Left,
    double Width,
    double Height,
    double Top = 0,
    bool FollowsParagraph = true,
    double BandLeft = 0,
    double BandRight = 1,
    string? OriginalMarkdown = null,
    bool IsInlinePicture = false,
    IReadOnlyList<DocxCropMember>? Members = null,
    bool OnInlinePicture = false,
    IReadOnlyList<DocxCropPart>? Parts = null);

/// <summary>A drawing of a <see cref="DocxCrop"/> that the document places on the page: parts of the page, without room.</summary>
public sealed record DocxCropPart(double Left, double Top, double Width, double Height);

/// <summary>
/// A drawing of a <see cref="DocxCrop"/>, as the document places it in the crop: parts of the page, from the top left of the crop without
/// its room.
/// </summary>
/// <param name="Picture">The place of the picture in it without its effects, when it is one picture: the PDF shows where that is.</param>
/// <param name="IsDrawn">It draws something of its own (a text box without a line and a fill does not).</param>
public sealed record DocxCropMember(double Left, double Top, double Width, double Height,
    (double Left, double Top, double Width, double Height)? Picture, bool IsDrawn);

/// <summary>What is read from the body of a .docx file.</summary>
public sealed record DocxContent(IReadOnlyList<DocxBlock> Blocks, IReadOnlyList<DocxShapes> Shapes)
{
    /// <summary>The charts that are cut out of the page image, in the order of the document.</summary>
    public IReadOnlyList<DocxChart> Charts { get; init; } = [];
}

/// <summary>A chart of a paragraph or a table cell that is cut out of the page image. The PDF shows where it is
/// (<see cref="Pipeline.DocxChartPlacer"/>).</summary>
/// <param name="Mark">The mark of the cut-out picture (<see cref="PictureCollector.AddShape"/>).</param>
/// <param name="Picture">The block of its own that has the mark.</param>
/// <param name="Values">The block after it, with the values of the chart.</param>
/// <param name="Host">Where it is, to find the pages that it can be on.</param>
/// <param name="WidthPoints">Its width in points, as the document says.</param>
/// <param name="HeightPoints">Its height in points, as the document says.</param>
/// <param name="Inline">It is in the line of its paragraph: charts in the line are drawn in their order (not from the right to the
/// left).</param>
public sealed record DocxChart(string Mark, Block Picture, Block Values, DocxShapes Host, double WidthPoints, double HeightPoints,
    bool Inline);

/// <summary>Reads the body of a .docx file as Markdown blocks (research R2). The header and footer are not read.</summary>
public static partial class DocxReader
{
    private const double EmuPerTwip = 635;

    public static IReadOnlyList<DocxBlock> Read(string path, bool emphasis = false) => ReadContent(path, emphasis).Blocks;

    /// <summary>
    /// The blocks of the body, and the shapes drawn in it (for the deleted-page check, FR-012). With <paramref name="emphasis"/>, text in
    /// bold or italic
    /// is marked (FR-101).
    /// </summary>
    /// <param name="pictures">Collects the pictures, which are then written with the mark of their file (FR-133); null: a picture is
    /// written by its alternative text only.</param>
    public static DocxContent ReadContent(string path, bool emphasis = false, PictureCollector? pictures = null)
    {
        OoxmlPackage.EnsureOpens(path, DocumentKind.Docx);
        try
        {
            using var document = WordprocessingDocument.Open(path, isEditable: false);
            var main = document.MainDocumentPart ?? throw new InvalidDocumentException(Loc.T("The document has no main part."));
            var body = main.Document?.Body ?? throw new InvalidDocumentException(Loc.T("The document has no body."));

            var (pageWidth, pageHeight) = PageSizeEmu(body);
            var context = new Context(main, emphasis) { Pictures = pictures, PageWidth = pageWidth, PageHeight = pageHeight };
            RemoveHiddenText(main, context);
            var blocks = new List<DocxBlock>();
            var shapes = new List<DocxShapes>();
            var code = new List<string>();
            foreach (var element in Flatten(body.ChildElements))
            {
                switch (element)
                {
                    case Paragraph paragraph when context.IsCodeParagraph(paragraph):
                        context.Numbering.Label(paragraph);
                        code.AddRange(CodeLines(paragraph));
                        break;
                    case Paragraph paragraph when code.Count > 0 && ParagraphText(paragraph).Trim().Length == 0
                        && !paragraph.Descendants<Drawing>().Any():
                        context.Numbering.Label(paragraph);
                        code.Add(string.Empty);
                        // an empty paragraph in the middle of code is an empty line (at the end of the code it goes)
                        break;
                    case Paragraph paragraph:
                        FlushCode(code, blocks);
                        AddParagraph(paragraph, context, blocks, shapes, pageWidth, pageHeight);
                        break;
                    case Table table:
                        FlushCode(code, blocks);
                        AddTable(table, context, blocks, shapes);
                        AddNotes(context, blocks);
                        break;
                }
            }

            FlushCode(code, blocks);

            return new DocxContent(blocks, shapes) { Charts = context.Charts };
        }
        catch (Exception ex) when (ex is OpenXmlPackageException or InvalidDataException or System.Xml.XmlException)
        {
            throw new InvalidDocumentException(Loc.T("The document could not be read."), ex);
        }
    }

    /// <summary>A chart (<paramref name="Chart"/>) or a SmartArt diagram of a paragraph, as text.</summary>
    private sealed record DocxFigure(string Markdown, string SearchText, Drawing Drawing, ChartInfo? Chart = null);

    private sealed class Context(MainDocumentPart main, bool emphasis)
    {
        /// <summary>Bold and italic text is marked (FR-101).</summary>
        public bool Marking { get; } = emphasis;

        /// <summary>For the paragraph being written: may its bold (italic) text be marked? Not when the whole of it is bold (italic), or it
        /// is a heading.</summary>
        public bool BoldAllowed { get; private set; }

        public bool ItalicAllowed { get; private set; }

        /// <summary>Decides which marks the paragraph may have: the whole text of a paragraph in bold (a heading, a header cell) is not
        /// marked.</summary>
        public void BeginParagraph(Paragraph paragraph)
        {
            var (headingLevel, isTitle) = StyleOf(paragraph.ParagraphProperties?.ParagraphStyleId?.Val?.Value);
            var runs = paragraph.Descendants<Run>()
                .Where(r => !r.Ancestors<TextBoxContent>().Any() && !r.Ancestors<DeletedRun>().Any()
                    && r.Descendants<Text>().Any(t => !string.IsNullOrWhiteSpace(t.Text)))
                .ToList();
            var heading = headingLevel is not null || isTitle;
            BoldAllowed = Marking && !heading && runs.Count > 0 && !runs.All(r => IsBold(r, paragraph));
            ItalicAllowed = Marking && !heading && runs.Count > 0 && !runs.All(r => IsItalic(r, paragraph));
        }

        public void EndParagraph()
        {
            BoldAllowed = false;
            ItalicAllowed = false;
        }

        public bool IsBold(Run run, Paragraph paragraph) => Lookup(run, paragraph, e => e?.GetFirstChild<Bold>());

        /// <summary>The styles of a style id and of the styles it is based on, the style itself first.</summary>
        private IEnumerable<Style> StyleChain(string? styleId)
        {
            var id = styleId;
            var seen = new HashSet<Style>(); // styles can be based on each other
            while (id is not null && _styleDefinitions.TryGetValue(id, out var style) && seen.Add(style))
            {
                yield return style;
                id = style.BasedOn?.Val?.Value;
            }
        }

        /// <summary>The paragraph is written from the right to the left (its own setting, else that of its style, else that of the document),
        /// or a run of it with a drawing is.</summary>
        public bool IsRightToLeft(Paragraph paragraph)
        {
            var properties = paragraph.ParagraphProperties;
            var styles = StyleChain(properties?.ParagraphStyleId?.Val?.Value ?? _defaultParagraphStyle).ToList();
            var defaults = main.StyleDefinitionsPart?.Styles?.DocDefaults;
            static bool IsSet(OnOffType? value) => value is not null && (value.Val is null || value.Val.Value);
            // The library does not know w:rtl in a style: it is an element of no type there.
            static bool? RightToLeftOf(OpenXmlCompositeElement? run) =>
                run?.ChildElements.FirstOrDefault(e => e.LocalName == "rtl") is { } rtl
                    ? IsOn(rtl.GetAttributes().FirstOrDefault(a => a.LocalName == "val").Value) : null;
            return IsSet(properties?.BiDi
                    ?? styles.Select(s => s.StyleParagraphProperties?.BiDi).FirstOrDefault(b => b is not null)
                    ?? defaults?.ParagraphPropertiesDefault?.ParagraphPropertiesBaseStyle?.BiDi)
                || paragraph.Descendants<Run>().Where(r => r.Descendants<Drawing>().Any()).Any(r =>
                    RightToLeftOf(r.RunProperties)
                    ?? StyleChain(r.RunProperties?.RunStyle?.Val?.Value).Concat(styles)
                        .Select(s => RightToLeftOf(s.StyleRunProperties)).FirstOrDefault(t => t is not null)
                    ?? RightToLeftOf(defaults?.RunPropertiesDefault?.RunPropertiesBaseStyle) ?? false);
        }

        /// <summary>A style of the table of contents that Word makes ("toc 1", "toc 2", ...).</summary>
        public bool IsTocStyle(string? styleId) =>
            StyleChain(styleId).Any(s => (s.StyleName?.Val?.Value ?? string.Empty).StartsWith("toc ", StringComparison.OrdinalIgnoreCase)
                || (s.StyleId?.Value ?? string.Empty).StartsWith("TOC", StringComparison.OrdinalIgnoreCase)
                    && char.IsDigit((s.StyleId!.Value!)[^1]));

        private bool IsCodeStyle(string? styleId) =>
            StyleChain(styleId).Any(s => CodeText.IsCodeStyleName(s.StyleId?.Value) || CodeText.IsCodeStyleName(s.StyleName?.Val?.Value)
                || IsFixedWidth(s.StyleRunProperties?.RunFonts));

        private static bool IsFixedWidth(RunFonts? fonts) =>
            fonts is not null && (CodeText.IsFixedWidthFont(fonts.Ascii?.Value) || CodeText.IsFixedWidthFont(fonts.HighAnsi?.Value)
                || CodeText.IsFixedWidthFont(fonts.EastAsia?.Value));

        /// <summary>A run in a code style or in a fixed-width font: its own, or that of its character style (the style of its paragraph is
        /// for <see cref="IsCodeParagraph"/>).</summary>
        public bool IsCodeRun(Run run) =>
            IsFixedWidth(run.RunProperties?.RunFonts) || IsCodeStyle(run.RunProperties?.RunStyle?.Val?.Value);

        /// <summary>
        /// A paragraph of code (FR-140): its style is a code style, or all its text is in code runs. Not a heading and not an item of a
        /// list.
        /// </summary>
        public bool IsCodeParagraph(Paragraph paragraph)
        {
            var properties = paragraph.ParagraphProperties;
            var (headingLevel, isTitle) = StyleOf(properties?.ParagraphStyleId?.Val?.Value);
            if (headingLevel is not null || isTitle || NumberingOf(properties) is not null)
            {
                return false;
            }

            if (IsCodeStyle(properties?.ParagraphStyleId?.Val?.Value))
            {
                return true;
            }

            var runs = paragraph.Descendants<Run>()
                .Where(r => !r.Ancestors<TextBoxContent>().Any() && !r.Ancestors<DeletedRun>().Any()
                    && r.Descendants<Text>().Any(t => !string.IsNullOrWhiteSpace(t.Text)))
                .ToList();
            return runs.Count > 0 && runs.All(IsCodeRun);
        }

        public bool IsItalic(Run run, Paragraph paragraph) => Lookup(run, paragraph, e => e?.GetFirstChild<Italic>());

        /// <summary>Hidden text (w:vanish): its own setting, else that of its character style or of the style of its paragraph.</summary>
        public bool IsHidden(Run run) =>
            run.Ancestors<Paragraph>().FirstOrDefault() is { } paragraph && Lookup(run, paragraph, e => e?.GetFirstChild<Vanish>());

        /// <summary>The run's own setting, else that of its character style, else that of the style of its paragraph (each with the styles
        /// it is based on).</summary>
        private bool Lookup(Run run, Paragraph paragraph, Func<OpenXmlCompositeElement?, OnOffType?> pick)
        {
            if (pick(run.RunProperties) is { } own)
            {
                return own.Val is null || own.Val.Value;
            }

            foreach (var styleId in new[] { run.RunProperties?.RunStyle?.Val?.Value,
                paragraph.ParagraphProperties?.ParagraphStyleId?.Val?.Value })
            {
                var id = styleId;
                for (var depth = 0; id is not null && depth < 8 && _styleDefinitions.TryGetValue(id, out var style); depth++)
                {
                    if (pick(style.StyleRunProperties) is { } set)
                    {
                        return set.Val is null || set.Val.Value;
                    }

                    id = style.BasedOn?.Val?.Value;
                }
            }

            return false;
        }

        private readonly Dictionary<string, (int? HeadingLevel, bool IsTitle)> _styles = BuildStyleMap(main);
        private int _footnoteNumber;
        private int _endnoteNumber;

        /// <summary>The automatic numbers ("1.2", "第3章") of the paragraphs; every paragraph of the body is passed to it in order.</summary>
        public DocxNumbering Numbering { get; } = new(main);

        /// <summary>The left indents of the list items that are open (one for each depth) while a run of list items goes on; it is cleared
        /// by any other paragraph.</summary>
        public List<int> ListIndents { get; } = [];

        /// <summary>The notes that the paragraph being read refers to: written after it as <c>[^1]: text</c> (FR-071).</summary>
        public List<(string Label, string Text)> PendingNotes { get; } = [];

        /// <summary>The comments that the paragraph being read refers to: written after it (and after its notes) as <c>&gt; **Comment**:
        /// text</c>.</summary>
        public List<string> PendingComments { get; } = [];

        /// <summary>Keeps the text of a comment for <see cref="PendingComments"/>; the mark of the comment is not written in the
        /// line.</summary>
        public void CommentReference(string? id)
        {
            var comment = main.WordprocessingCommentsPart?.Comments?.Elements<Comment>().FirstOrDefault(c => c.Id?.Value == id);
            if (comment is null)
            {
                return;
            }

            var text = string.Join(" ", comment.Elements<Paragraph>().Select(p => ParagraphText(p).Trim()).Where(t => t.Length > 0));
            if (text.Length > 0)
            {
                PendingComments.Add(text);
            }
        }

        /// <summary>The pictures that float (are anchored, not in the line) in the paragraph being read: written after it, as lines of
        /// their own.</summary>
        public List<string> PendingPictures { get; } = [];

        /// <summary>Collects the pictures (FR-133); null when only their alternative text is written.</summary>
        public PictureCollector? Pictures { get; init; }

        /// <summary>
        /// The drawings of the paragraph being read that are cut out of the page image (FR-136): their pictures are not written in the
        /// text, but kept
        /// in <see cref="CropFallback"/>, to be written if the drawings are not found on the page.
        /// </summary>
        public HashSet<Drawing> CroppedDrawings { get; } = [];

        public Dictionary<Drawing, List<string>> CropFallback { get; } = [];

        public Dictionary<Drawing, WordDrawing> PictureDrawings { get; } = [];

        /// <summary>The floating pictures of the paragraph being read that lie on an earlier copy of themselves
        /// (<see cref="ShapeExtractor.CoveredCopies"/>): the page shows them once, so they are not written again.</summary>
        public HashSet<Drawing> CoveredCopies { get; } = [];

        public List<(WordDrawing Drawing, string Markdown)> PictureOccurrences { get; } = [];

        /// <summary>The crops of the paragraph are <see cref="MarksOnInlinePicture"/>.</summary>
        public bool CropsOnInlinePicture { get; set; }

        /// <summary>The size of the page (of the last section), in EMU: the drawn shapes are measured in parts of it.</summary>
        public double PageWidth { get; init; } = 11906 * EmuPerTwip;

        public double PageHeight { get; init; } = 16838 * EmuPerTwip;

        /// <summary>The row of the table being read (from 0), and the drawings cut out of its cells, which go with the table once it is a
        /// block.</summary>
        public int TableRow { get; set; }

        public List<DocxShapes> PendingCellCrops { get; } = [];

        /// <summary>The charts and the SmartArt of the cells of the table being read, with the row they are in: written after the
        /// table.</summary>
        public List<(int Row, DocxFigure Figure)> PendingCellFigures { get; } = [];

        /// <summary>The charts that are cut out of the page image.</summary>
        public List<DocxChart> Charts { get; } = [];

        /// <summary>How deep the text being read is in table cells: a floating picture of a cell stays in the cell.</summary>
        public int CellDepth { get; set; }

        /// <summary>
        /// The pictures of a drawing, as Markdown. Without <see cref="Pictures"/>, the alternative text of the drawing when it has a
        /// picture (FR-071).
        /// With it, each picture (<c>pic:pic</c>) with the mark of its file, or with its alternative text when its file is not saved
        /// (FR-133).
        /// </summary>
        public IEnumerable<string> PicturesOf(Drawing drawing)
        {
            // A hidden drawing (or a hidden picture in a group) is not shown, so it is not written.
            if (drawing.ChildElements.Any(HiddenObjects.IsHidden) || CoveredCopies.Contains(drawing))
            {
                yield break;
            }

            if (CroppedDrawings.Contains(drawing))
            {
                // The picture cut out of the page has these pictures: they are written only if it cannot be cut out.
                CropFallback[drawing] = [.. MarkdownOf(drawing)];
                yield break;
            }

            foreach (var markdown in MarkdownOf(drawing))
            {
                if (PictureDrawings.TryGetValue(drawing, out var picture))
                {
                    PictureOccurrences.Add((picture, markdown));
                }

                yield return markdown;
            }
        }

        private IEnumerable<string> MarkdownOf(Drawing drawing)
        {
            var properties = drawing.Descendants<DocumentFormat.OpenXml.Drawing.Wordprocessing.DocProperties>().FirstOrDefault();
            var description = properties?.Description?.Value?.Trim();
            var pictures = Pictures is null
                ? []
                : drawing.Descendants<OpenXmlElement>().Where(e => e.LocalName == "pic"
                    && e.NamespaceUri.EndsWith("drawingml/2006/picture", StringComparison.Ordinal)
                    && !HiddenObjects.IsHiddenOrInHidden(e)).ToList();
            if (pictures.Count == 0)
            {
                if (!string.IsNullOrEmpty(description) && drawing.Descendants<OpenXmlElement>().Any(e => e.LocalName == "blip"))
                {
                    yield return PictureCollector.Markdown(description, null);
                }

                yield break;
            }

            var owner = OwnerOf(drawing);

            // The width of a picture alone is the extent of its drawing; a picture of a group is scaled by the group, so its width is not
            // written.
            var width = pictures.Count == 1 ? PictureCollector.PixelsOfEmu(
                drawing.Descendants<DocumentFormat.OpenXml.Drawing.Wordprocessing.Extent>().FirstOrDefault()?.Cx?.Value) : null;
            foreach (var picture in pictures)
            {
                // A picture of a group has its own name and text; a picture alone has those of the drawing.
                var own = picture.Descendants<OpenXmlElement>().FirstOrDefault(e => e.LocalName == "cNvPr");
                var ownDescription = own?.GetAttributes().FirstOrDefault(a => a.LocalName == "descr").Value;
                var ownName = own?.GetAttributes().FirstOrDefault(a => a.LocalName == "name").Value;
                var text = !string.IsNullOrWhiteSpace(ownDescription) ? ownDescription : pictures.Count == 1 ? description : null;
                var blip = picture.Descendants<OpenXmlElement>().FirstOrDefault(e => e.LocalName == "blip");
                var mark = blip is null ? null : Pictures!.Add(owner, RelationshipOf(blip, "embed"),
                    pictures.Count == 1 ? properties?.Name?.Value ?? ownName : ownName);
                if (PictureCollector.Markdown(text, mark, width) is { Length: > 0 } markdown)
                {
                    yield return markdown;
                }
            }
        }

        /// <summary>The pictures of an old (VML) picture, with the mark of their file (FR-133); nothing without
        /// <see cref="Pictures"/>.</summary>
        public IEnumerable<(string Markdown, bool Floating)> VmlPicturesOf(DocumentFormat.OpenXml.Wordprocessing.Picture picture)
        {
            if (Pictures is null)
            {
                yield break;
            }

            var owner = OwnerOf(picture);
            foreach (var data in picture.Descendants<OpenXmlElement>().Where(e
                => e.LocalName == "imagedata" && !e.Ancestors<TextBoxContent>().Any()).ToList())
            {
                var shape = data.Parent;
                string? Attribute(OpenXmlElement? element, string name)
                    => element?.GetAttributes().FirstOrDefault(a => a.LocalName == name && a.NamespaceUri.Length == 0).Value;
                var floating = Attribute(shape, "style")?.Contains("position:absolute", StringComparison.OrdinalIgnoreCase) == true;
                var mark = Pictures.Add(owner, RelationshipOf(data, "id"), Attribute(shape, "id"));
                var vmlWidth = System.Text.RegularExpressions.Regex.Match(
                    Attribute(shape, "style") ?? string.Empty,
                    @"(?:^|;)\s*width\s*:\s*([0-9.]+)pt",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
                int? vmlPixels = vmlWidth.Success
                    && double.TryParse(vmlWidth.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var points)
                    && points > 0
                    ? Math.Max(1, (int)Math.Round(points * 96 / 72))
                    : null;
                if (PictureCollector.Markdown(Attribute(shape, "alt"), mark, vmlPixels) is { Length: > 0 } markdown)
                {
                    yield return (markdown, floating);
                }
            }
        }

        // The part whose relationships a picture names: the notes and the comments have their own.
        private OpenXmlPart OwnerOf(OpenXmlElement element) =>
            element.Ancestors<Footnotes>().Any() && main.FootnotesPart is { } footnotes ? footnotes
            : element.Ancestors<Endnotes>().Any() && main.EndnotesPart is { } endnotes ? endnotes
            : element.Ancestors<Comments>().Any() && main.WordprocessingCommentsPart is { } comments ? comments
            : main;

        /// <summary>The address of an outside link of the body, or null (a link inside the document has no address to write).</summary>
        public string? LinkTarget(string relationshipId)
        {
            var uri = main.HyperlinkRelationships.FirstOrDefault(r => r.Id == relationshipId)?.Uri;
            return uri?.OriginalString.Replace(" ", "%20", StringComparison.Ordinal).Replace(")", "%29", StringComparison.Ordinal);
        }

        /// <summary>The mark <c>[^1]</c> for a reference to a footnote or an endnote; its text is kept for
        /// <see cref="PendingNotes"/>.</summary>
        public string NoteReference(long? id, bool endnote)
        {
            if (id is null)
            {
                return string.Empty;
            }

            IEnumerable<OpenXmlElement>? paragraphs = endnote
                ? main.EndnotesPart?.Endnotes?.Elements<Endnote>().FirstOrDefault(n => n.Id?.Value == id)?.Elements<Paragraph>()
                : main.FootnotesPart?.Footnotes?.Elements<Footnote>().FirstOrDefault(n => n.Id?.Value == id)?.Elements<Paragraph>();
            if (paragraphs is null)
            {
                return string.Empty;
            }

            var text = string.Join(" ", paragraphs.Select(p => ParagraphText(p, this).Trim()).Where(t => t.Length > 0));
            var label = endnote
                ? "e" + (++_endnoteNumber).ToString(System.Globalization.CultureInfo.InvariantCulture)
                : (++_footnoteNumber).ToString(System.Globalization.CultureInfo.InvariantCulture);
            PendingNotes.Add((label, text));
            return "[^" + label + "]";
        }

        /// <summary>
        /// The charts and the SmartArt diagrams drawn in a paragraph (FR-084): a chart as its title and the values that the file keeps, a
        /// diagram as
        /// the text of its nodes. The text of a picture of them is not in the file as text, so this is the only way to have it. The search
        /// text finds the page.
        /// </summary>
        public IEnumerable<DocxFigure> Figures(Paragraph paragraph)
        {
            foreach (var drawing in paragraph.Descendants<Drawing>())
            {
                // A deleted drawing is not shown.
                if (drawing.Ancestors<DeletedRun>().Any() || drawing.Ancestors<AlternateContentFallback>().Any()
                    || drawing.ChildElements.Any(HiddenObjects.IsHidden))
                {
                    continue;
                }

                foreach (var element in drawing.Descendants<OpenXmlElement>())
                {
                    if (element.LocalName == "chart" && element.NamespaceUri.EndsWith("drawingml/2006/chart", StringComparison.Ordinal)
                        && RelationshipOf(element, "id") is { } chartId && main.GetPartById(chartId) is ChartPart chartPart
                        && ChartReader.Read(chartPart) is { } chart)
                    {
                        yield return new DocxFigure(chart.ToMarkdown(), chart.TypedTitle, drawing, chart);
                    }
                    else if (element.LocalName == "relIds" && element.NamespaceUri.EndsWith("drawingml/2006/diagram",
                        StringComparison.Ordinal)
                        && RelationshipOf(element, "dm") is { } diagramId && main.GetPartById(diagramId) is DiagramDataPart diagramPart
                        && PptxReader.DiagramText(diagramPart) is { Length: > 0 } text)
                    {
                        yield return new DocxFigure(text, text.Split('\n')[0].TrimStart('-', ' '), drawing);
                    }
                }
            }
        }

        private static string? RelationshipOf(OpenXmlElement element, string name) =>
            element.GetAttributes().FirstOrDefault(a
                => a.LocalName == name && a.NamespaceUri.EndsWith("officeDocument/2006/relationships", StringComparison.Ordinal)).Value;

        /// <summary>The run has a strikethrough: its own (single or double), or the one of its character style.</summary>
        public bool IsStruck(Run run)
        {
            var properties = run.RunProperties;
            if (properties?.Strike is { } strike)
            {
                return strike.Val is null || strike.Val.Value;
            }

            if (properties?.DoubleStrike is { } doubleStrike)
            {
                return doubleStrike.Val is null || doubleStrike.Val.Value;
            }

            var styleId = properties?.RunStyle?.Val?.Value;
            for (var depth = 0; styleId is not null && depth < 8; depth++)
            {
                if (!_styleDefinitions.TryGetValue(styleId, out var style))
                {
                    return false;
                }

                if (style.StyleRunProperties?.Strike is { } styleStrike)
                {
                    return styleStrike.Val is null || styleStrike.Val.Value;
                }

                if (style.StyleRunProperties?.DoubleStrike is { } styleDouble)
                {
                    return styleDouble.Val is null || styleDouble.Val.Value;
                }

                styleId = style.BasedOn?.Val?.Value;
            }

            return false;
        }

        /// <summary>The style of the paragraphs that name none.</summary>
        private readonly string? _defaultParagraphStyle = main.StyleDefinitionsPart?.Styles?.Elements<Style>()
            .LastOrDefault(s => s.Type?.Value == StyleValues.Paragraph && s.Default?.Value == true)?.StyleId?.Value;

        private readonly Dictionary<string, Style> _styleDefinitions = (main.StyleDefinitionsPart?.Styles?.Elements<Style>() ?? [])
            .Where(s => s.StyleId?.Value is not null)
            .GroupBy(s => s.StyleId!.Value!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        public (int? HeadingLevel, bool IsTitle) StyleOf(string? styleId) =>
            styleId is not null && _styles.TryGetValue(styleId, out var style) ? style : (null, false);

        /// <summary>
        /// The numbering of a paragraph: its own, or the one of its style (a style such as "List Bullet" carries the numbering, and the
        /// paragraphs
        /// that use it have none of their own). <c>numId</c> 0 is "no numbering". <c>null</c> when the paragraph is not in a list.
        /// </summary>
        public NumberingProperties? NumberingOf(ParagraphProperties? properties)
        {
            var own = properties?.NumberingProperties;
            // A numbering with a level but no number (numId) is no list: the "Subtitle" style of many templates has one.
            if (own?.NumberingId is not null)
            {
                return own.NumberingId.Val?.Value == 0 ? null : own;
            }

            var styleId = properties?.ParagraphStyleId?.Val?.Value;
            for (var depth = 0; styleId is not null && depth < 20 && _styleDefinitions.TryGetValue(styleId, out var style); depth++)
            {
                if (style.StyleParagraphProperties?.NumberingProperties is { NumberingId: not null } fromStyle)
                {
                    return fromStyle.NumberingId?.Val?.Value == 0 ? null : fromStyle;
                }

                styleId = style.BasedOn?.Val?.Value;
            }

            return null;
        }

        /// <summary>
        /// The depth of a list item: the level of the list, and, when the list has no deeper levels in use (every item at level 0), the
        /// step that a larger
        /// left indent makes inside a run of list items.
        /// </summary>
        public int ListDepth(Paragraph paragraph, int level)
        {
            var indent = Numbering.ListIndent(paragraph);
            if (level > 0)
            {
                ListIndents.Clear();
                return level;
            }

            while (ListIndents.Count > 0 && ListIndents[^1] > indent)
            {
                ListIndents.RemoveAt(ListIndents.Count - 1);
            }

            if (ListIndents.Count == 0 || ListIndents[^1] < indent)
            {
                ListIndents.Add(indent);
            }

            return ListIndents.Count - 1;
        }

        public bool IsBullet(NumberingProperties numbering) =>
            Numbering.IsBullet(numbering.NumberingId?.Val?.Value, numbering.NumberingLevelReference?.Val?.Value ?? 0);

        private static Dictionary<string, (int? HeadingLevel, bool IsTitle)> BuildStyleMap(MainDocumentPart main)
        {
            var map = new Dictionary<string, (int?, bool)>(StringComparer.OrdinalIgnoreCase);
            var styles = main.StyleDefinitionsPart?.Styles;
            if (styles is null)
            {
                return map;
            }

            foreach (var style in styles.Elements<Style>())
            {
                var id = style.StyleId?.Value;
                if (id is null)
                {
                    continue;
                }

                var name = style.StyleName?.Val?.Value ?? string.Empty;
                int? level = null;
                var match = HeadingName().Match(name);
                if (match.Success)
                {
                    level = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                }
                else if (style.StyleParagraphProperties?.OutlineLevel?.Val?.Value is { } outline && outline < 9)
                {
                    level = outline + 1;
                }

                map[id] = (level, name.Equals("title", StringComparison.OrdinalIgnoreCase));
            }

            return map;
        }
    }

    // The paragraphs and tables of a body (or of a cell), also those inside a content control (w:sdt): the table of contents that Word
    // makes is one,
    // and so is the whole body of many forms. What is inside is read as if it were not in the control (FR-088).
    private static IEnumerable<OpenXmlElement> Flatten(IEnumerable<OpenXmlElement> elements)
    {
        foreach (var element in elements)
        {
            if (element is SdtBlock control)
            {
                foreach (var inner in Flatten(control.SdtContentBlock?.ChildElements ?? Enumerable.Empty<OpenXmlElement>()))
                {
                    yield return inner;
                }
            }
            else if (element is CustomXmlBlock custom)
            {
                foreach (var inner in Flatten(custom.ChildElements))
                {
                    yield return inner;
                }
            }
            else
            {
                yield return element;
            }
        }
    }

    /// <summary>
    /// Takes the hidden text (w:vanish) out of the body, the notes and the comments as they are read (the file is not changed): Word
    /// neither shows nor prints it, so it is not written, and the text that is looked for in the PDF does not have it either.
    /// </summary>
    private static void RemoveHiddenText(MainDocumentPart main, Context context)
    {
        OpenXmlElement?[] roots = [main.Document?.Body, main.FootnotesPart?.Footnotes, main.EndnotesPart?.Endnotes,
            main.WordprocessingCommentsPart?.Comments];
        foreach (var root in roots.OfType<OpenXmlElement>())
        {
            foreach (var run in root.Descendants<Run>().Where(context.IsHidden).ToList())
            {
                run.Remove();
            }
        }
    }

    private static (double Width, double Height) PageSizeEmu(Body body)
    {
        var size = body.Elements<SectionProperties>().LastOrDefault()?.GetFirstChild<PageSize>();
        double width = size?.Width?.Value ?? 11906;
        double height = size?.Height?.Value ?? 16838;
        return (width * EmuPerTwip, height * EmuPerTwip);
    }

    private static void AddParagraph(
        Paragraph paragraph,
        Context context,
        List<DocxBlock> blocks,
        List<DocxShapes> shapes,
        double pageWidth,
        double pageHeight)
    {
        // The number of a list is counted for every paragraph, also for one without text (FR-077).
        var number = context.Numbering.Label(paragraph);
        var drawn = ShapeExtractor.Extract(paragraph, pageWidth, pageHeight);
        var crops = BeginCrops(paragraph, context, drawn);
        // The straight lines of old VML drawings count for the "×" check only (FR-012); they are not cut out.
        IReadOnlyList<ShapeBox> boxes = [.. drawn, .. ShapeExtractor.ExtractVmlLines(paragraph, pageWidth, pageHeight)];

        // The plain text finds the page of the block; the Markdown text also has links, note marks and the alternative text of pictures.
        var text = ParagraphText(paragraph).Trim();
        var markdown = ParagraphText(paragraph, context).Trim();
        if (text.Length > 0 || markdown.Length > 0)
        {
            var properties = paragraph.ParagraphProperties;
            var (headingLevel, isTitle) = context.StyleOf(properties?.ParagraphStyleId?.Val?.Value);
            var escaped = MarkdownText.Escape(markdown).Replace("\n", "  \n", StringComparison.Ordinal);

            if (headingLevel is not null || isTitle)
            {
                var level = Math.Clamp(headingLevel ?? 1, 1, 6);
                // The number that Word shows in front of a heading (1.2, 第3章) is not in its text: it is written here.
                var title = escaped.Replace("  \n", " ", StringComparison.Ordinal);
                blocks.Add(New(BlockKind.Heading, $"{new string('#', level)} {(number is null ? string.Empty : number + " ")}{title}",
                    text));
            }
            else if (context.NumberingOf(properties) is { } numbering)
            {
                var level = numbering.NumberingLevelReference?.Val?.Value ?? 0;
                var depth = context.ListDepth(paragraph, level);
                var numbered = !context.IsBullet(numbering);

                // A number is kept when Markdown can show it (1. 2.), so that a list that goes on after another list goes on in the text
                // too. Another number (1-1., 1-1-①, (a), 第1条) is written after the marker as text, so that it is not lost.
                var simple = number is not null && Regex.IsMatch(number, @"^\d{1,4}\.$");
                var marker = numbered ? (simple ? number : "1.") : "-";
                var content = numbered && !simple && number is not null ? MarkdownText.Escape(number + " ") + escaped : escaped;
                blocks.Add(New(BlockKind.ListItem, $"{new string(' ', depth * (numbered ? 3 : 2))}{marker} {content}", text));
            }
            else
            {
                context.ListIndents.Clear();
                var isToc = context.IsTocStyle(properties?.ParagraphStyleId?.Val?.Value);
                var item = New(BlockKind.Paragraph, escaped, text) with { Splittable = markdown == text, IsToc = isToc };
                item.Block.IsToc = isToc;
                blocks.Add(item);
            }
        }

        AddNotes(context, blocks);

        // The floating pictures of the paragraph follow it, each in a line of its own.
        foreach (var picture in context.PendingPictures)
        {
            blocks.Add(New(BlockKind.Paragraph, picture, string.Empty) with { Floating = true });
        }

        context.PendingPictures.Clear();

        // The charts and the SmartArt of the paragraph follow it.
        var figureHost = new DocxShapes(blocks.Count - 1, [], null, text.Length > 0);
        foreach (var figure in context.Figures(paragraph))
        {
            AddFigure(figure, figureHost, context, blocks);
        }

        // Shapes (for the "×" check) belong to the block of this paragraph, or to the one before it if it has no text.
        if (boxes.Count > 0 || context.PictureOccurrences.Count > 0)
        {
            var host = blocks.Count - 1;

            // What the shapes draw is not in the text: Step3 can read it from the page image (FR-150).
            if (blocks.Count > 0 && IsDrawing(boxes))
            {
                blocks[^1].Block.HasDrawing = true;
            }

            // Each group of drawings that is cut out is one picture, in a line of its own after the paragraph (FR-136).
            var cut = EndCrops(crops, context, inCell: false, markdown =>
            {
                var block = New(BlockKind.Paragraph, markdown, string.Empty) with { Floating = true };
                blocks.Add(block);
                return block.Block;
            });
            // The same picture twice has the same Markdown: each occurrence is in its own place, in order, among the last places of it.
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            var images = context.PictureOccurrences.Select(p =>
            {
                var d = p.Drawing;
                seen[p.Markdown] = seen.GetValueOrDefault(p.Markdown) + 1;
                var places = blocks.SelectMany(b => Enumerable.Repeat(b.Block, Occurrences(b.Block.Markdown, p.Markdown))).ToList();
                var total = context.PictureOccurrences.Count(o => o.Markdown == p.Markdown);
                var index = places.Count - total + seen[p.Markdown] - 1;
                var block = index >= 0 && index < places.Count ? places[index] : places.LastOrDefault();

                // The PDF has the picture without its effects (a shadow is a picture of its own there): it is found by that size.
                var (l, t, r, b) = EffectsOf(d);
                return new DocxCrop(string.Empty, block, null, (d.Left + l) / d.Page.Width,
                    (d.Width - l - r) / d.Page.Width, (d.Height - t - b) / d.Page.Height, (d.Top + t) / d.Page.Height,
                    d.FollowsParagraph, OriginalMarkdown: p.Markdown, IsInlinePicture: !d.Anchored);
            }).ToList();
            shapes.Add(new DocxShapes(host, boxes, cut, text.Length > 0, text.Length > 0 ? text : null,
                CropsCoverAll: drawn.Count == boxes.Count && CoversAll(crops, drawn), Pictures: images,
                RightToLeft: context.IsRightToLeft(paragraph)));
        }

        context.CroppedDrawings.Clear();
        context.CropFallback.Clear();
        context.PictureDrawings.Clear();
        context.PictureOccurrences.Clear();

        // Text boxes anchored in this paragraph follow it as paragraphs of their own.
        foreach (var box in InReadingOrder(TextBoxes(paragraph)))
        {
            foreach (var inner in box.Elements<Paragraph>())
            {
                var innerText = ParagraphText(inner).Trim();
                if (innerText.Length > 0)
                {
                    blocks.Add(New(BlockKind.Paragraph, MarkdownText.Escape(innerText).Replace("\n", "  \n", StringComparison.Ordinal),
                        innerText) with { Floating = true });
                }
            }
        }
    }

    private static int Occurrences(string text, string part)
    {
        var count = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    // A chart (its picture, then its values) or a SmartArt diagram, as blocks of their own.
    private static void AddFigure(DocxFigure figure, DocxShapes host, Context context, List<DocxBlock> blocks)
    {
        var values = New(BlockKind.Paragraph, figure.Markdown, figure.SearchText) with { Floating = true, TableRow = host.Row };
        if (figure.Chart is { } chart && context.Pictures is { CutShapes: true, ChartPictures: true } collector
            && figure.Drawing.ChildElements.FirstOrDefault(e => e.LocalName is "inline" or "anchor") is { } placement
            && ExtentPoints(placement) is { } size
            && Math.Min(size.Width, size.Height) >= PictureCollector.MinShapeSidePoints)
        {
            var mark = collector.AddShape(null);
            var picture = New(BlockKind.Paragraph, PictureCollector.Markdown(null, mark), string.Empty) with
            {
                Floating = true,
                TableRow = host.Row,
            };
            picture.Block.IsChartPicture = chart.Series.Any(s => s.Values.Any(v => v.Length > 0));
            blocks.Add(picture);
            context.Charts.Add(new DocxChart(mark, picture.Block, values.Block, host, size.Width, size.Height,
                placement.LocalName == "inline"
                    && !(figure.Drawing.Ancestors<Paragraph>().FirstOrDefault() is { } own && context.IsRightToLeft(own))));
        }

        blocks.Add(values);
    }

    private static (double Width, double Height)? ExtentPoints(OpenXmlElement placement)
    {
        var extent = placement.ChildElements.FirstOrDefault(e => e.LocalName == "extent");
        double? Points(string name) => double.TryParse(
            extent?.GetAttributes().FirstOrDefault(a => a.LocalName == name).Value, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var emu) ? emu / 12700 : null;
        return Points("cx") is { } width && Points("cy") is { } height ? (width, height) : null;
    }

    /// <summary>The smallest side, as a part of the page, of a drawn shape that is a drawing: a short line or a small mark is
    /// not.</summary>
    internal const double MinDrawingFraction = 0.06;

    /// <summary>Shapes without text of at least this side, as a part of the page, are a drawing when there are
    /// <see cref="MinSmallShapes"/> of them in a paragraph.</summary>
    internal const double MinSmallShapeFraction = 0.03;

    internal const int MinSmallShapes = 3;

    /// <summary>
    /// The shapes of a paragraph draw something that the text does not have (FR-150): a shape without text that is not small, or several
    /// shapes
    /// (a diagram, also of boxes with words in them; a row of small ones without words). One text box alone is only its text, which Step1 writes.
    /// </summary>
    internal static bool IsDrawing(IReadOnlyList<ShapeBox> boxes) =>
        boxes.Any(b => !b.HasText && Math.Max(b.WidthFraction, b.HeightFraction) >= MinDrawingFraction)
        || boxes.Count(b => Math.Max(b.WidthFraction, b.HeightFraction) >= MinDrawingFraction) >= 2
        || boxes.Count(b => !b.HasText && Math.Max(b.WidthFraction, b.HeightFraction) >= MinSmallShapeFraction) >= MinSmallShapes;

    /// <summary>The room around a drawing that is cut out of the page image, in EMU (6 points): a thick line or a shadow is not cut
    /// off.</summary>
    private const double CropRoomEmu = 6 * 12700;

    /// <summary>
    /// Before the text of a paragraph is read: the groups of its drawings that are cut out of the page image (FR-136). Their pictures are
    /// kept out of
    /// the text (<see cref="Context.CroppedDrawings"/>), to be written in the place of the cut-out picture if it cannot be made.
    /// </summary>
    private static IReadOnlyList<IReadOnlyList<WordDrawing>> BeginCrops(Paragraph paragraph, Context context, IReadOnlyList<ShapeBox> boxes)
    {
        context.CroppedDrawings.Clear();
        context.CropFallback.Clear();
        context.PictureDrawings.Clear();
        context.PictureOccurrences.Clear();
        context.CropsOnInlinePicture = false;
        context.CoveredCopies.Clear();
        var all = paragraph.Descendants<Drawing>().Skip(1).Any() || context.Pictures is { CutShapes: true }
            ? ShapeExtractor.Drawings(paragraph) : [];
        context.CoveredCopies.UnionWith(ShapeExtractor.CoveredCopies(all));
        if (context.Pictures is not { CutShapes: true } collector)
        {
            return [];
        }

        var drawings = all.Where(d => !context.CoveredCopies.Contains(d.Element)).ToList();
        var crops = boxes.Count > 0 ? CropGroups(drawings, collector.GroupShapes) : [];
        if (crops.Count == 0 && collector.GroupShapes && context.CellDepth == 0 && MarksOnInlinePicture(drawings) is { Count: > 0 } marks)
        {
            crops = marks;
            context.CropsOnInlinePicture = true;
        }

        foreach (var drawing in crops.SelectMany(group => group))
        {
            context.CroppedDrawings.Add(drawing.Element);
        }

        if (collector.GroupShapes && (context.CellDepth == 0 || crops.Count > 0))
        {
            foreach (var drawing in drawings.Where(d => d.HasPicture && d.Boxes.Count == 0
                && !context.CroppedDrawings.Contains(d.Element)))
            {
                context.PictureDrawings[drawing.Element] = drawing;
            }
        }

        return crops;
    }

    /// <summary>
    /// After the text of a paragraph is read: a mark for each group of <see cref="BeginCrops"/>, put by <paramref name="put"/> (which gives
    /// the block of its
    /// own that it is in, if any), with the pictures of the group, to be written in its place when it is not cut out. In a table cell
    /// (<paramref name="inCell"/>)
    /// they are in the line of the cell, with the text of the text boxes of the group (also of the tables in them; a cell does not write it
    /// otherwise),
    /// escaped as a cell is.
    /// </summary>
    private static List<DocxCrop> EndCrops(IReadOnlyList<IReadOnlyList<WordDrawing>> crops, Context context,
        bool inCell, Func<string, Block?> put)
    {
        var cut = new List<DocxCrop>();
        foreach (var group in crops)
        {
            var place = CropPlace(group);
            var mark = context.Pictures!.AddShape(place.Area);
            var pictures = group.SelectMany(d => context.CropFallback.GetValueOrDefault(d.Element) ?? []);
            var fallback = inCell
                ? string.Join(" ", pictures.Select(p
                    => p.Replace("|", "\\|", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal))
                    .Concat(group.SelectMany(d => d.Element.Descendants<TextBoxContent>()).SelectMany(b
                        => b.Descendants<Paragraph>().Where(p => p.Ancestors<TextBoxContent>().First() == b
                            && !p.Ancestors<AlternateContentFallback>().Any(f => f.Ancestors<TextBoxContent>().FirstOrDefault() == b)))
                            // the copy for old readers is left out
                        .Select(p => MarkdownText.EscapeCell(ParagraphText(p).Trim()))
                        .Where(t => t.Length > 0)))
                : string.Join("\n\n", pictures);
            context.Pictures.SetFallback(mark, fallback);
            var block = put(PictureCollector.Markdown(null, mark));
            var page = group[0].Page;
            cut.Add(new DocxCrop(mark, block, place.Area, place.Left, place.Width, place.Height, place.Top,
                group[0].FollowsParagraph, page.Left / page.Width, 1 - page.Right / page.Width, Members: CropMembers(group),
                OnInlinePicture: context.CropsOnInlinePicture, Parts: place.Area is null ? null : CropParts(group)));
        }

        context.CroppedDrawings.Clear();
        context.CropFallback.Clear();
        return cut;
    }

    // Every drawn shape of the paragraph is in a group that is cut out.
    private static bool CoversAll(IReadOnlyList<IReadOnlyList<WordDrawing>> crops, IReadOnlyList<ShapeBox> boxes) =>
        crops.Count > 0 && crops.Sum(group => group.Sum(d => d.Boxes.Count)) >= boxes.Count;

    /// <summary>
    /// The drawings of a paragraph that are cut out of the page image, each list as one picture (FR-136). Grouped: the drawings and the
    /// anchored
    /// pictures of the paragraph together, when they draw something (<see cref="IsDrawing"/>, or pictures with boxes of words on them);
    /// those placed
    /// on the page and those that follow the paragraph are two pictures, as their places are found apart. Not grouped: each drawing that
    /// draws something
    /// alone, and the pictures stay pictures. A list of pictures only is not cut out: the pictures are saved as they are.
    /// </summary>
    internal static IReadOnlyList<IReadOnlyList<WordDrawing>> CropGroups(IReadOnlyList<WordDrawing> drawings, bool group)
    {
        if (!group)
        {
            return [.. drawings.Where(d => IsDrawing(d.Boxes)).Select(d => (IReadOnlyList<WordDrawing>)[d])];
        }

        var all = drawings.SelectMany(d => d.Boxes).ToList();
        var anchoredPicture = drawings.Any(d => d.Anchored && d.HasPicture);
        if (!IsDrawing(all) && !(anchoredPicture && all.Any(box => box.HasText)))
        {
            return [];
        }

        var members = drawings.Where(d => d.Boxes.Count > 0 || d.Anchored && d.HasPicture).ToList();
        return [.. new[] { members.Where(d => !d.FollowsParagraph).ToList(), members.Where(d => d.FollowsParagraph).ToList() }
            .Where(list => list.Any(d => d.Boxes.Count > 0))
            .Select(list => (IReadOnlyList<WordDrawing>)list)];
    }

    /// <summary>
    /// The boxes with words of a paragraph that has an inline picture and nothing else that is cut out (<see cref="CropGroups"/>): numbers
    /// in circles or a callout on a screenshot. They are cut out only where the PDF shows them over the picture
    /// (<see cref="DocxCrop.OnInlinePicture"/>).
    /// </summary>
    internal static IReadOnlyList<IReadOnlyList<WordDrawing>> MarksOnInlinePicture(IReadOnlyList<WordDrawing> drawings)
    {
        if (!drawings.Any(d => !d.Anchored && d.HasPicture && d.Boxes.Count == 0))
        {
            return [];
        }

        var marks = drawings.Where(d => d.Anchored && d.Boxes.Any(b => b.HasText) && !IsBareText(d)).ToList();
        return [.. new[] { marks.Where(d => !d.FollowsParagraph).ToList(), marks.Where(d => d.FollowsParagraph).ToList() }
            .Where(list => list.Count > 0)
            .Select(list => (IReadOnlyList<WordDrawing>)list)];
    }

    /// <summary>
    /// Where a group of drawings (<see cref="CropGroups"/>) is on its page, in parts of the page: its area when the document places it on
    /// the page,
    /// else its size, how far down it is (<c>Top</c>: from the top of the paragraph when it follows the paragraph), and its place across
    /// when that is known.
    /// An area that is not on the page at all is null with no size: it is not cut out.
    /// </summary>
    internal static (ShapeArea? Area, double? Left, double Width, double Height, double Top) CropPlace(IReadOnlyList<WordDrawing> group)
    {
        var page = group[0].Page;
        var top = group.Min(d => d.Top);
        var bottom = group.Max(d => d.Top + d.Height);
        if (group.All(d => d.Left is not null))
        {
            var left = group.Min(d => d.Left!.Value);
            var right = group.Max(d => d.Left!.Value + d.Width);
            if (!group[0].FollowsParagraph)
            {
                return (ShapeAreas.Of(left, top, right - left, bottom - top, 0, CropRoomEmu, page.Width, page.Height), null, 0, 0, 0);
            }

            return (null, (left - CropRoomEmu) / page.Width, (right - left + 2 * CropRoomEmu) / page.Width,
                (bottom - top) / page.Height, top / page.Height);
        }

        return (null, null, group.Max(d => d.Width) / page.Width, (bottom - top) / page.Height, top / page.Height);
    }

    /// <summary>
    /// The drawings of a group that follows its paragraph, each where the document places it from the others; null when the document does
    /// not say it
    /// for all of them (a drawing in the line, one placed from a line of the text or from a character, a turned one).
    /// </summary>
    internal static IReadOnlyList<DocxCropMember>? CropMembers(IReadOnlyList<WordDrawing> group)
    {
        if (group.Any(d => !d.Anchored || !d.FollowsParagraph || d.Left is null
            || d.Element.Descendants().FirstOrDefault(e => e.LocalName == "positionV")?.GetAttributes()
                .FirstOrDefault(a => a.LocalName == "relativeFrom").Value != "paragraph"
            || d.Element.Descendants().Any(IsTurned)))
        {
            return null;
        }

        var page = group[0].Page;
        var left = group.Min(d => d.Left!.Value);
        var top = group.Min(d => d.Top);
        return [.. group.Select(d =>
        {
            (double, double, double, double)? picture = null;
            if (d.HasPicture && d.Boxes.Count == 0 && d.Element.Descendants().Count(e => e.LocalName == "pic") == 1)
            {
                // A WordDrawing is with its effects; the picture in the PDF is not.
                var (l, t, r, b) = EffectsOf(d);
                picture = ((d.Left!.Value - left + l) / page.Width, (d.Top - top + t) / page.Height,
                    (d.Width - l - r) / page.Width, (d.Height - t - b) / page.Height);
            }

            return new DocxCropMember((d.Left!.Value - left) / page.Width, (d.Top - top) / page.Height,
                d.Width / page.Width, d.Height / page.Height, picture, !IsBareText(d));
        })];
    }

    // What the effects of a drawing (a shadow, a glow, a thick line) add around it, in EMU: left, top, right, bottom.
    private static (double Left, double Top, double Right, double Bottom) EffectsOf(WordDrawing drawing)
    {
        var effect = drawing.Element.Descendants<DocumentFormat.OpenXml.Drawing.Wordprocessing.EffectExtent>().FirstOrDefault();
        return (Math.Max(0, effect?.LeftEdge?.Value ?? 0), Math.Max(0, effect?.TopEdge?.Value ?? 0),
            Math.Max(0, effect?.RightEdge?.Value ?? 0), Math.Max(0, effect?.BottomEdge?.Value ?? 0));
    }

    // The drawings of a group that is placed on the page, each with its effects; null when one of them is turned (it is not in its box).
    private static IReadOnlyList<DocxCropPart>? CropParts(IReadOnlyList<WordDrawing> group)
    {
        var page = group[0].Page;
        return group.Any(d => d.Left is null || d.Element.Descendants().Any(IsTurned)) ? null
            : [.. group.Select(d => new DocxCropPart(d.Left!.Value / page.Width, d.Top / page.Height,
                d.Width / page.Width, d.Height / page.Height))];
    }

    private static bool IsTurned(DocumentFormat.OpenXml.OpenXmlElement e) => e.LocalName == "xfrm"
        && e.GetAttributes().Any(a => a.LocalName == "rot" && a.Value is not (null or "" or "0"));

    // A text box without a line and a fill: only its words are drawn.
    private static bool IsBareText(WordDrawing drawing)
    {
        static bool NoFill(DocumentFormat.OpenXml.OpenXmlElement e) => e.ChildElements.Any(c => c.LocalName == "noFill");
        return drawing.Boxes.Count > 0 && drawing.Boxes.All(b => b.HasText)
            && drawing.Element.Descendants().Where(e => e.LocalName == "spPr").ToList() is { Count: > 0 } properties
            && properties.All(p => NoFill(p) && p.ChildElements.Where(c => c.LocalName == "ln").All(NoFill));
    }

    // The notes that the last paragraph or table referred to, as blocks of their own: [^1]: text. Their page is the page before them.
    private static void AddNotes(Context context, List<DocxBlock> blocks)
    {
        foreach (var (label, text) in context.PendingNotes)
        {
            if (text.Length > 0)
            {
                blocks.Add(New(BlockKind.Paragraph, "[^" + label + "]: " + MarkdownText.Escape(text).Replace("\n",
                    " ", StringComparison.Ordinal), string.Empty));
            }
        }

        context.PendingNotes.Clear();

        foreach (var comment in context.PendingComments)
        {
            blocks.Add(New(BlockKind.Paragraph, "> **Comment**: " + MarkdownText.Escape(comment).Replace("\n",
                " ", StringComparison.Ordinal), string.Empty));
        }

        context.PendingComments.Clear();
    }

    // The text of a table cell: its paragraphs, and a table inside it written as lines of cells (FR-071).
    // The plain text of its paragraphs (with the numbers that Word gives them) is added to plainLines, to find the page of the row.
    private static string CellText(TableCell cell, Context context, List<string>? plainLines = null)
    {
        context.CellDepth++;
        try
        {
            return CellTextInside(cell, context, plainLines);
        }
        finally
        {
            context.CellDepth--;
        }
    }

    /// <summary>A true/false value of an attribute (on, off, true, false, 1, 0); a missing value is on.</summary>
    private static bool IsOn(string? value) => value is null || !(value is "0" or "off" or "false" or "Off" or "False");

    private static string CellTextInside(TableCell cell, Context context, List<string>? plainLines)
    {
        var parts = new List<string>();
        foreach (var child in Flatten(cell.ChildElements))
        {
            switch (child)
            {
                case Paragraph paragraph:
                    // A cell numbered by Word (1. 2. 3.) has its number only in the list, not in its text; the count goes on through the
                    // cells.
                    var number = context.Numbering.Label(paragraph);

                    // A drawing in a cell that is cut out of the page image is a picture in the line of the cell (FR-136), on the page of
                    // the row.
                    var cellDrawn = ShapeExtractor.Extract(paragraph, context.PageWidth, context.PageHeight);
                    var cellBoxes = context.Pictures is { CutShapes: true } ? cellDrawn : [];
                    var cellCrops = BeginCrops(paragraph, context, cellBoxes);

                    // A "×" over the page anchored in a cell (FR-012): its shapes over 3/5 of the page, new and old (VML), on the page of
                    // the row.
                    List<ShapeBox> crossBoxes = [.. cellDrawn.Concat(ShapeExtractor.ExtractVmlLines(paragraph,
                        context.PageWidth, context.PageHeight))
                        .Where(b => b.WidthFraction >= CrossShapeDetector.WordCoverageThreshold
                            && b.HeightFraction >= CrossShapeDetector.WordCoverageThreshold)];
                    context.PendingCellFigures.AddRange(context.Figures(paragraph).Select(figure => (context.TableRow, figure)));
                    var cellText = ParagraphText(paragraph, context).Trim();
                    if (cellCrops.Count > 0)
                    {
                        var cellPictures = MarkCellPictures(context, ref cellText);
                        var marks = new List<string>();
                        var cut = EndCrops(cellCrops, context, inCell: true, markdown =>
                        {
                            marks.Add(markdown);
                            return null;
                        });
                        cellText = string.Join(" ", new[] { cellText }.Concat(marks).Where(t => t.Length > 0));
                        var anchor = ParagraphText(paragraph).Trim();
                        context.PendingCellCrops.Add(new DocxShapes(-1, crossBoxes, cut, anchor.Length > 0,
                            anchor.Length > 0 ? anchor : null, context.TableRow, Pictures: cellPictures));
                    }
                    else if (crossBoxes.Count > 0)
                    {
                        var anchor = ParagraphText(paragraph).Trim();
                        context.PendingCellCrops.Add(new DocxShapes(-1, crossBoxes, null, anchor.Length > 0,
                            anchor.Length > 0 ? anchor : null, context.TableRow));
                    }

                    context.CroppedDrawings.Clear();
                    context.CropFallback.Clear();
                    context.PictureDrawings.Clear();
                    context.PictureOccurrences.Clear();

                    // An item of a bullet list in a cell begins with a bullet, so it is seen as an item in the line of the cell (FR-144).
                    var bulleted = number is null && cellText.Length > 0 && context.NumberingOf(paragraph.ParagraphProperties) is { } listed
                        && context.IsBullet(listed);
                    parts.Add(number is null ? (bulleted ? "・" + cellText : cellText) : (number + " " + cellText).TrimEnd());
                    var plain = ParagraphText(paragraph).Trim();
                    plainLines?.Add(number is null ? plain : (number + " " + plain).TrimEnd());
                    break;
                case Table inner:
                    parts.AddRange(RowsOf(inner).Select(row =>
                        string.Join(" ｜ ", CellsOf(row).Select(c
                            => CellText(c, context).Replace("\n", " ", StringComparison.Ordinal)))));
                    break;
            }
        }

        return string.Join('\n', parts.Where(t => t.Length > 0));
    }

    // The inline pictures of a paragraph of a cell that has drawings that are cut out: each is a mark of its own in the text of the cell,
    // with the picture as it is when it is not cut out, so that it can be cut out together with a drawing laid over it.
    private static List<DocxCrop> MarkCellPictures(Context context, ref string cellText)
    {
        var pictures = new List<DocxCrop>();
        var from = 0;
        foreach (var (drawing, markdown) in context.PictureOccurrences.Where(p => !p.Drawing.Anchored))
        {
            var at = markdown.Length == 0 ? -1 : cellText.IndexOf(markdown, from, StringComparison.Ordinal);
            if (at < 0)
            {
                continue;
            }

            var mark = context.Pictures!.AddShape(null);
            context.Pictures.SetFallback(mark, markdown.Replace("|", "\\|", StringComparison.Ordinal)
                .Replace("\n", " ", StringComparison.Ordinal));
            var marked = PictureCollector.Markdown(null, mark);
            cellText = cellText[..at] + marked + cellText[(at + markdown.Length)..];
            from = at + marked.Length;
            var (l, t, r, b) = EffectsOf(drawing); // the PDF has the picture without its effects
            pictures.Add(new DocxCrop(mark, null, null, null, (drawing.Width - l - r) / drawing.Page.Width,
                (drawing.Height - t - b) / drawing.Page.Height, IsInlinePicture: true));
        }

        return pictures;
    }

    /// <summary>The rows of a table, also those in a content control (w:sdt) or in custom XML (w:customXml).</summary>
    private static IEnumerable<TableRow> RowsOf(Table table) => Unwrapped<TableRow>(table.ChildElements);

    /// <summary>The cells of a row, also those in a content control (w:sdt) or in custom XML (w:customXml).</summary>
    private static IEnumerable<TableCell> CellsOf(TableRow row) => Unwrapped<TableCell>(row.ChildElements);

    private static IEnumerable<T> Unwrapped<T>(IEnumerable<OpenXmlElement> elements)
        where T : OpenXmlElement
    {
        foreach (var element in elements)
        {
            if (element is T found)
            {
                yield return found;
            }
            else if (element is SdtRow or SdtCell or SdtContentRow or SdtContentCell or CustomXmlRow or CustomXmlCell)
            {
                foreach (var inner in Unwrapped<T>(element.ChildElements))
                {
                    yield return inner;
                }
            }
        }
    }

    private static void AddTable(Table table, Context context, List<DocxBlock> blocks, List<DocxShapes>? shapes = null)
    {
        var rows = new List<IReadOnlyList<string>>();
        var plainRows = new List<IReadOnlyList<string>>();
        string? firstCell = null;
        context.PendingCellCrops.Clear();
        context.PendingCellFigures.Clear();
        foreach (var row in RowsOf(table))
        {
            context.TableRow = rows.Count;
            var cells = new List<string>();
            var plainCells = new List<string>();

            // A row that starts or ends later than the grid of the table (gridBefore, gridAfter) has empty columns there, so that its
            // cells stay under the columns they are in.
            var rowProperties = row.TableRowProperties;
            var before = Math.Clamp(rowProperties?.GetFirstChild<GridBefore>()?.Val?.Value ?? 0, 0, 1000);
            var after = Math.Clamp(rowProperties?.GetFirstChild<GridAfter>()?.Val?.Value ?? 0, 0, 1000);
            cells.AddRange(Enumerable.Repeat(string.Empty, before));
            foreach (var cell in CellsOf(row))
            {
                var plainLines = new List<string>();
                var text = CellText(cell, context, plainLines);
                plainCells.Add(string.Concat(plainLines));
                if (firstCell is null && text.Length > 0)
                {
                    // The page of the table is found by plain text, not by the Markdown (links, note marks).
                    firstCell = string.Join('\n', plainLines.Where(t => t.Length > 0));
                    if (firstCell.Length == 0)
                    {
                        firstCell = null;
                    }
                }

                // The rest of a vertical merge has no text of its own; a cell that spans columns is followed by the columns it covers
                // (FR-059).
                var properties = cell.TableCellProperties;
                var continues = properties?.VerticalMerge is { } vertical
                    && (vertical.Val is null || vertical.Val.Value == MergedCellValues.Continue);
                // The rest of a vertical merge is in the second row or below of its range (^); the columns that a cell spans are "<" in the
                // first row.
                cells.Add(continues ? MarkdownText.MergedUp : text);
                var span = Math.Clamp(properties?.GridSpan?.Val?.Value ?? 1, 1, 1000);
                for (var i = 1; i < span; i++)
                {
                    cells.Add(continues ? MarkdownText.MergedUp : MarkdownText.MergedLeft);
                }
            }

            cells.AddRange(Enumerable.Repeat(string.Empty, after));
            rows.Add(cells);
            plainRows.Add(plainCells);
        }

        var hasHeader = HasHeaderRow(table);
        var markdown = MarkdownText.Table(rows, hasHeader);
        if (markdown.Length > 0)
        {
            // The page where a table starts is the page of its first cell: the order in which a PDF lists the other cells varies.
            // The pages of the other rows are looked for one by one (DocxPageAssigner), so that a long table is cut at the page breaks.
            var repeats = RowsOf(table).FirstOrDefault()?.TableRowProperties?.Elements<TableHeader>(
                ).FirstOrDefault() is { } header
                && IsOn(header.GetAttributes().FirstOrDefault(a => a.LocalName == "val").Value);
            // A table that is placed on the page (a floating table) is listed by a PDF where it stands on the page, not where it is in the
            // document, like a text box.
            blocks.Add(new DocxBlock(new Block { Kind = BlockKind.Table, Markdown = markdown }, firstCell
                ?? string.Empty, new DocxTable(rows, plainRows, hasHeader, repeats))
            {
                Floating = table.GetFirstChild<TableProperties>()?.TablePositionProperties is not null,
            });

            // The drawings cut out of its cells are on the pages of their rows.
            shapes?.AddRange(context.PendingCellCrops.Select(cell => cell with { HostBlockIndex = blocks.Count - 1 }));
        }

        // A cell cannot have a table in it: the charts and the SmartArt of the cells follow the table.
        var tableIndex = blocks.Count - 1;
        foreach (var (row, figure) in context.PendingCellFigures)
        {
            var host = markdown.Length > 0 ? new DocxShapes(tableIndex, [], Row: row)
                : new DocxShapes(tableIndex, [], HostHasText: false);
            AddFigure(figure, host, context, blocks);
        }

        context.PendingCellFigures.Clear();
        context.PendingCellCrops.Clear();
    }

    // FR-060: the first row is a header when the table says so (a repeated header row, or the "header row" of its style).
    private static bool HasHeaderRow(Table table)
    {
        if (RowsOf(table).FirstOrDefault()?.TableRowProperties?.Elements<TableHeader>().FirstOrDefault() is { } repeated
            && IsOn(repeated.GetAttributes().FirstOrDefault(a => a.LocalName == "val").Value))
        {
            return true;
        }

        var look = table.GetFirstChild<TableProperties>()?.TableLook;
        if (look?.FirstRow is { } firstRow)
        {
            return firstRow.Value;
        }

        // The old form: a bit mask in w:val (0x0020 is the first row).
        return look?.Val?.Value is { } mask
            && int.TryParse(mask, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture,
                out var bits)
            && (bits & 0x0020) != 0;
    }

    private static DocxBlock New(BlockKind kind, string markdown, string searchText) =>
        new(new Block { Kind = kind, Markdown = markdown }, searchText);

    /// <summary>The text of a paragraph. A line break is a newline; the text of a text box is not included.</summary>
    // The lines of a paragraph of code, as they are written: the spaces at the start of a line stay, a tab is four spaces.
    private static IEnumerable<string> CodeLines(Paragraph paragraph)
    {
        var builder = new StringBuilder();
        foreach (var element in paragraph.Descendants().Where(e => !e.Ancestors<DeletedRun>().Any()
            && !e.Ancestors<TextBoxContent>().Any()))
        {
            switch (element)
            {
                case Text text:
                    builder.Append(text.Text);
                    break;
                case TabChar:
                    builder.Append("    ");
                    break;
                case Break lineBreak when !IsPageOrColumnBreak(lineBreak):
                    builder.Append('\n');
                    break;
            }
        }

        return builder.ToString().Split('\n');
    }

    // Paragraphs of code that follow each other are one block of code (its page is the page where it starts).
    private static void FlushCode(List<string> code, List<DocxBlock> blocks)
    {
        if (code.Count == 0)
        {
            return;
        }

        var markdown = CodeText.Block(code);
        var search = string.Join(' ', code.Select(l => l.Trim()).Where(l => l.Length > 0));
        var lines = code.ToList();
        code.Clear();
        if (search.Length > 0)
        {
            blocks.Add(New(BlockKind.Paragraph, markdown, search) with { CodeLines = lines });
        }
    }

    private static string ParagraphText(OpenXmlElement paragraph, Context? markdown = null)
    {
        var builder = new StringBuilder();
        if (markdown is { Marking: true } && paragraph is Paragraph whole)
        {
            markdown.BeginParagraph(whole);
        }

        Append(paragraph, builder, markdown);
        markdown?.EndParagraph();
        return markdown is null ? builder.ToString() : CodeText.Merge(TextEmphasis.Merge(Strikethrough.Merge(builder.ToString())));
    }

    // With a context the text is Markdown (links, note marks, the alternative text of pictures); without it, plain text.
    private static void Append(OpenXmlElement element, StringBuilder builder, Context? markdown = null, bool ignoreStrike = false)
    {
        foreach (var child in element.ChildElements)
        {
            switch (child)
            {
                case Hyperlink link when markdown is not null && link.Id?.Value is { } relationshipId
                    && markdown.LinkTarget(relationshipId) is { } address:
                    var label = new StringBuilder();
                    Append(link, label, markdown);
                    if (label.ToString().Trim().Length > 0)
                    {
                        builder.Append('[').Append(label.ToString().Trim().Replace("]", "\\]",
                            StringComparison.Ordinal)).Append("](").Append(address).Append(')');
                    }

                    break;
                case FootnoteReference note when markdown is not null:
                    builder.Append(markdown.NoteReference(note.Id?.Value, endnote: false));
                    break;
                case EndnoteReference note when markdown is not null:
                    builder.Append(markdown.NoteReference(note.Id?.Value, endnote: true));
                    break;
                case CommentReference reference when markdown is not null:
                    markdown.CommentReference(reference.Id?.Value);
                    break;
                case Drawing drawing when markdown is not null:
                    // A picture is written by its alternative text (FR-071), and with the mark of its file when the pictures are saved
                    // (FR-133).
                    // A picture in the line is written in the line; a floating one is not part of the sentence (or the heading) that it is
                    // anchored in,
                    // except in a table cell, where it stays in the cell.
                    var anchored = drawing.ChildElements.Any(e => e.LocalName == "anchor") && markdown.CellDepth == 0;
                    foreach (var picture in markdown.PicturesOf(drawing))
                    {
                        if (anchored)
                        {
                            markdown.PendingPictures.Add(picture);
                        }
                        else
                        {
                            builder.Append(picture);
                        }
                    }

                    Append(child, builder, markdown);
                    break;
                case DocumentFormat.OpenXml.Wordprocessing.Picture vml when markdown?.Pictures is not null:
                    foreach (var (picture, floating) in markdown.VmlPicturesOf(vml))
                    {
                        if (floating && markdown.CellDepth == 0)
                        {
                            markdown.PendingPictures.Add(picture);
                        }
                        else
                        {
                            builder.Append(picture);
                        }
                    }

                    Append(child, builder, markdown);
                    break;
                case Text text:
                    // A $ of the text is marked, so that it is not read as the start of an equation where the equations are LaTeX (FR-200);
                    // code is as it is.
                    builder.Append(markdown is null || (text.Parent is Run codeRun && markdown.IsCodeRun(codeRun))
                        ? text.Text : MathText.Dollar(text.Text));
                    break;
                case TabChar:
                    // A tab between texts is the gap between the columns of a table that is made of tabs: it stays visible as one wide
                    // space.
                    if (builder.Length > 0 && builder[^1] != '　' && !char.IsWhiteSpace(builder[^1]))
                    {
                        builder.Append('　');
                    }
                    else if (builder.Length == 0 || !char.IsWhiteSpace(builder[^1]))
                    {
                        builder.Append(' ');
                    }

                    break;
                case DocumentFormat.OpenXml.Math.OfficeMath math:
                    // An equation is written as a line of text: a fraction as a/b, a power as x^2 (FR-142). The plain text (to find the
                    // page in the PDF)
                    // has the text of its parts, as the PDF has it.
                    // With a context the equation has its LaTeX too (FR-200): both are written, the one that the style asks for is kept
                    // where the Markdown is written. The plain text has neither.
                    builder.Append(markdown is null ? math.InnerText
                        : MathText.Wrap(OmmlLatex.Of(math), OmmlText.Of(math), math.Parent is DocumentFormat.OpenXml.Math.Paragraph));
                    break;
                case Break lineBreak when !IsPageOrColumnBreak(lineBreak):
                    builder.Append('\n');
                    break;
                case TextBoxContent:
                    break; // written as its own blocks
                case DocumentFormat.OpenXml.AlternateContent alternate:
                    // Choice and Fallback hold the same text twice: use the first.
                    if (alternate.Elements<AlternateContentChoice>().FirstOrDefault() is { } choice)
                    {
                        Append(choice, builder, markdown);
                    }

                    break;
                case Run run when markdown is not null && (markdown.IsStruck(run) || (markdown.BoldAllowed || markdown.ItalicAllowed)
                    || markdown.IsCodeRun(run)):
                    // A run with a strikethrough is written between ~~ (FR-092); bold between ** and italic between * (FR-101).
                    var marked = new StringBuilder();
                    Append(run, marked, markdown, ignoreStrike: true);
                    var piece = marked.ToString();
                    var owner = run.Ancestors<Paragraph>().FirstOrDefault();
                    if (markdown.IsCodeRun(run))
                    {
                        // Code is code: no bold or italic in it (a code style often has them).
                        builder.Append(markdown.IsStruck(run) ? Strikethrough.Wrap(CodeText.Wrap(piece)) : CodeText.Wrap(piece));
                        break;
                    }

                    if (owner is not null && markdown.ItalicAllowed && markdown.IsItalic(run, owner))
                    {
                        piece = TextEmphasis.Italic(piece);
                    }

                    if (owner is not null && markdown.BoldAllowed && markdown.IsBold(run, owner))
                    {
                        piece = TextEmphasis.Bold(piece);
                    }

                    builder.Append(markdown.IsStruck(run) ? Strikethrough.Wrap(piece) : piece);
                    break;
                case DeletedRun:
                case DeletedText:
                    break; // text removed by a tracked change
                default:
                    Append(child, builder, markdown);
                    break;
            }
        }
    }

    private static bool IsPageOrColumnBreak(Break b) =>
        b.Type?.Value == BreakValues.Page || b.Type?.Value == BreakValues.Column;

    private static IEnumerable<TextBoxContent> TextBoxes(Paragraph paragraph)
    {
        foreach (var box in paragraph.Descendants<TextBoxContent>())
        {
            // Skip the Fallback copy of an AlternateContent: the Choice holds the same text.
            if (box.Ancestors<AlternateContentFallback>().Any())
            {
                continue;
            }

            if (box.Ancestors<TextBoxContent>().Any())
            {
                continue; // nested boxes are not unfolded
            }

            // A hidden text box (the selection pane, or an old shape with visibility:hidden) is not shown.
            if (HiddenObjects.IsHiddenOrInHidden(box))
            {
                continue;
            }

            yield return box;
        }
    }

    // The text boxes of a paragraph, from the top of the page to the bottom (the file lists them in the order they were made, which is
    // another thing). Only when every one of them says where it is, from the same place (the page, or the margin).
    private static List<TextBoxContent> InReadingOrder(IEnumerable<TextBoxContent> boxes)
    {
        var list = boxes.ToList();
        var places = list.Select(PlaceOf).ToList();
        if (list.Count < 2 || places.Any(p => p is null) || places.Select(p => p!.Value.From).Distinct().Count() != 1)
        {
            return list;
        }

        return [.. list.Select((box, index) => (box, index)).OrderBy(x => places[x.index]!.Value.Top).ThenBy(x
            => places[x.index]!.Value.Left).ThenBy(x => x.index).Select(x => x.box)];
    }

    private static (string From, long Top, long Left)? PlaceOf(TextBoxContent box)
    {
        var anchor = box.Ancestors<OpenXmlElement>().FirstOrDefault(e => e.LocalName == "anchor");
        var vertical = anchor?.ChildElements.FirstOrDefault(e => e.LocalName == "positionV");
        var horizontal = anchor?.ChildElements.FirstOrDefault(e => e.LocalName == "positionH");
        string? Offset(OpenXmlElement? position) => position?.ChildElements.FirstOrDefault(e => e.LocalName == "posOffset")?.InnerText;
        var from = vertical?.GetAttributes().FirstOrDefault(a => a.LocalName == "relativeFrom").Value;
        if (from is null || !long.TryParse(Offset(vertical), System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var top))
        {
            return null;
        }

        _ = long.TryParse(Offset(horizontal), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture,
            out var left);
        return (from, top, left);
    }

    [GeneratedRegex(@"^\s*heading\s*([1-9])\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex HeadingName();
}
