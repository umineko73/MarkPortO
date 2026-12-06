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

using System.Text;
using System.Text.RegularExpressions;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Localization;
using MarkPortO.Core.Ooxml;

namespace MarkPortO.Core.Markdown;

/// <summary>The kind of a chunk for retrieval (FR-152), as it is written in the file.</summary>
public static class ChunkKind
{
    public const string Text = "text";
    public const string Table = "table";
    public const string Code = "code";
    public const string Slide = "slide";
    public const string Page = "page";
}

/// <summary>A piece of a document for retrieval (FR-152): its text, the headings it is under, and where it is in the document.</summary>
public sealed class Chunk
{
    public string Id { get; set; } = string.Empty;

    public IReadOnlyList<string> Headings { get; init; } = [];

    public string Kind { get; init; } = ChunkKind.Text;

    /// <summary>The first and the last page (the page numbers of the Markdown); null when the pages are not known.</summary>
    public int? FirstPage { get; set; }

    public int? LastPage { get; set; }

    public string? Sheet { get; init; }

    public string Text { get; set; } = string.Empty;

    /// <summary>The text to embed (FR-192): the headings and the text, within the token budget. Null without a budget.</summary>
    public string? SearchText { get; init; }

    /// <summary>The estimate of <see cref="SearchText"/> in tokens (<see cref="TokenEstimate"/>), not a count of a model.</summary>
    public int? TokenEstimate { get; init; }

    /// <summary>(number, of how many) when the text of one piece of the document was cut to fit the budget.</summary>
    public (int Index, int Count)? Part { get; init; }
}

/// <summary>
/// Cuts a document into chunks for retrieval (FR-152, contracts/chunks-format.md), from the records of Step1 (the blocks and the pages) and
/// the
/// readings of Step3, not from the Markdown: the pages of each block and the joins of tables and code over pages are known there.
/// </summary>
public static partial class ChunkBuilder
{
    /// <summary>Paragraphs are put together up to this many characters; a table longer than this is cut between its rows.</summary>
    public const int MaxChars = 1500;

    /// <param name="pages">Only these pages (the pages of one sheet, FR-153); null for every page.</param>
    /// <param name="notes">Gets what could not keep its structure inside the token budget (FR-195).</param>
    public static IReadOnlyList<Chunk> Build(DocumentRecord document, IReadOnlySet<int>? pages = null, ISet<string>? notes = null)
    {
        var chunks = document.Extractor is null ? FromBlocks(document, pages) : FromExtractor(document);
        if (document.ChunkTokenBudget > 0)
        {
            chunks = ChunkBudget.Enforce(chunks, document.ChunkTokenBudget, notes);
        }

        var digits = Math.Max(4, chunks.Count.ToString(System.Globalization.CultureInfo.InvariantCulture).Length);
        for (var i = 0; i < chunks.Count; i++)
        {
            chunks[i].Id = "c" + (i + 1).ToString("D" + digits, System.Globalization.CultureInfo.InvariantCulture);
        }

        return chunks;
    }

    private static List<Chunk> FromBlocks(DocumentRecord document, IReadOnlySet<int>? only)
    {
        var language = document.MarkdownLanguage;
        var effectivePages = DocxPageAssigner.EffectivePages(document.Blocks, document.Pages.Count);
        var texts = MarkdownRenderer.JoinTableParts(document.Blocks, effectivePages, language);
        var lastPage = LastPages(document.Blocks, effectivePages, texts);
        var figures = Figures(document);
        var mathStyle = MarkdownRenderer.MathStyleOf(document);
        var latex = mathStyle == MathStyle.Latex;
        var cutter = new Cutter();
        string? sheet = null;

        foreach (var page in document.Pages.OrderBy(p => p.Index))
        {
            if (page.IsDeleted || (only is not null && !only.Contains(page.Index)))
            {
                continue;
            }

            if (page.Sheet is { } info && !string.Equals(info.Name, sheet, StringComparison.Ordinal))
            {
                // A sheet is a section of its own: its name is the heading of its chunks.
                sheet = info.Name;
                cutter.Section(1, info.Name, sheet);
            }

            var hasText = false;
            for (var i = 0; i < document.Blocks.Count; i++)
            {
                var block = document.Blocks[i];
                if (effectivePages[i] != page.Index || texts[i].Length == 0 || block.IsToc || IsJoinNote(block, texts[i]))
                {
                    continue;
                }

                hasText = true;
                var pages = (page.Index, Math.Max(page.Index, lastPage[i]));
                // A chunk is for search: a plain pipe table with the values of merged cells, never an HTML table (FR-160). The notePM style
                // stays as it was.
                var text = MarkdownText.ResolveMarks(texts[i], document.TableStyle == TableStyle.NotePm || CodeText.IsBlock(texts[i])
                    ? TableStyle.NotePm : TableStyle.Pipe, mathStyle);
                switch (block.Kind)
                {
                    case BlockKind.Heading when Heading(text, latex) is { } heading:
                        cutter.Section(heading.Level, heading.Title, sheet);
                        break;
                    case BlockKind.Table or BlockKind.SheetTable:
                        cutter.Table(text, pages, sheet);
                        break;
                    case BlockKind.SlideText:
                        cutter.Break();
                        foreach (var part in Segments(text, latex))
                        {
                            // What the VLM read in a picture of the slide goes after the text that has the picture (FR-150).
                            var withReadings = part.Kind == ChunkKind.Text
                                ? part with { Text = part.Text + Readings(part.Text, figures, language, null) } : part;
                            Add(cutter, withReadings, pages, sheet, ChunkKind.Slide);
                        }

                        cutter.Break();
                        break;
                    case BlockKind.Paragraph when CodeText.IsBlock(text):
                        cutter.Code(text, pages, sheet);
                        break;
                    default:
                        cutter.Text(text + Readings(text, figures, language, block.HasDrawing ? page.ImageFile : null),
                            pages, sheet, ChunkKind.Text);
                        break;
                }
            }

            // A page with no text of Step1 that the VLM read whole: what it read is the text of the page (Decision 011: elsewhere the text
            // of Step1 is used).
            if (!hasText && WholeReading(page) is { } reading)
            {
                cutter.Break();
                cutter.Text(reading, (page.Index, page.Index), sheet, ChunkKind.Page);
                cutter.Break();
            }
        }

        return cutter.Finish();
    }

    /// <summary>A document of an extractor (FR-112): its Markdown has no page marks, so it is cut by its headings only.</summary>
    private static List<Chunk> FromExtractor(DocumentRecord document)
    {
        var cutter = new Cutter();
        var path = Path.Combine(document.OutputFolder,
            MarkdownRenderer.MarkdownFileName(Path.GetFileNameWithoutExtension(document.SourcePath)));
        var markdown = File.Exists(path) ? File.ReadAllText(path) : string.Empty;
        var map = PageMapOf(document, markdown, out var offset);
        var deleted = document.Pages.Where(p => p.IsDeleted).Select(p => p.Index).ToHashSet();
        var first = true;
        foreach (var part in Segments(markdown))
        {
            // The quote at the top tells that an extractor wrote the Markdown.
            if (first && part.Kind == ChunkKind.Text && part.Text.StartsWith("> ", StringComparison.Ordinal))
            {
                first = false;
                continue;
            }

            first = false;
            var pages = map is null ? null : PagesOf(map, offset, markdown, part.Start, part.End);
            if (pages is { } known && Enumerable.Range(known.First, known.Last - known.First + 1).All(deleted.Contains))
            {
                continue; // the text of a deleted page is not for retrieval
            }

            Add(cutter, part, pages, null, ChunkKind.Text);
        }

        // What the VLM read of a document that the extractor gave no text for.
        foreach (var page in document.Pages.OrderBy(p => p.Index).Where(p => !p.IsDeleted))
        {
            if (WholeReading(page) is { } reading)
            {
                cutter.Break();
                cutter.Text(reading, (page.Index, page.Index), null, ChunkKind.Page);
                cutter.Break();
            }
        }

        return cutter.Finish();
    }

    /// <summary>The Markdown file of an extractor as it was written, and the pages that go with it: <c>null</c> when the extractor gave none
    /// or the text is not the one that they are for. <paramref name="offset"/> is where the text of the extractor starts in the file (the
    /// note that MarkPortO writes comes before it).</summary>
    private static ExtractorPageMap? PageMapOf(DocumentRecord document, string fileText, out int offset)
    {
        offset = 0;
        if (document.ExtractorPagesState != ExtractorPagesState.Used || document.ExtractorPages is not { } map)
        {
            return null;
        }

        // The file is the note, a blank line, the text of the extractor without the white space at its end, and one line end.
        offset = fileText.Length - 1 - map.BodyLength;
        return offset >= 0 && fileText.EndsWith('\n')
            && string.Equals(Extraction.ExtractorPagesFile.Sha256(fileText.Substring(offset, map.BodyLength)), map.BodySha256,
                StringComparison.Ordinal)
            ? map : null;
    }

    /// <summary>Whether the pages that an extractor gave still go with the Markdown that it wrote (FR-170).</summary>
    internal static bool ExtractorPagesFit(DocumentRecord document)
    {
        var path = Path.Combine(document.OutputFolder,
            MarkdownRenderer.MarkdownFileName(Path.GetFileNameWithoutExtension(document.SourcePath)));
        return File.Exists(path) && PageMapOf(document, File.ReadAllText(path), out _) is not null;
    }

    /// <summary>
    /// The pages of the piece [<paramref name="start"/>, <paramref name="end"/>) of the file: from the first to the last page of the parts
    /// it is in. <c>null</c> when some of it is in no part (only white space between parts does not count), so the page is not guessed.
    /// </summary>
    private static (int First, int Last)? PagesOf(ExtractorPageMap map, int offset, string text, int start, int end)
    {
        if (start < 0 || end <= start)
        {
            return null;
        }

        var cursor = start;
        int? first = null;
        var last = 0;
        foreach (var span in map.Spans)
        {
            var from = span.Start + offset;
            var to = span.End + offset;
            if (to <= start)
            {
                continue;
            }

            if (from >= end)
            {
                break;
            }

            if (from > cursor && !IsBlank(text, cursor, from))
            {
                return null;
            }

            first = first is { } f ? Math.Min(f, span.FirstPage) : span.FirstPage;
            last = Math.Max(last, span.LastPage);
            cursor = Math.Max(cursor, to);
        }

        return first is { } known && (cursor >= end || IsBlank(text, cursor, end)) ? (known, last) : null;
    }

    private static bool IsBlank(string text, int from, int to)
    {
        for (var i = from; i < to && i < text.Length; i++)
        {
            if (!char.IsWhiteSpace(text[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static void Add(Cutter cutter, Segment part, (int, int)? pages, string? sheet, string textKind)
    {
        switch (part.Kind)
        {
            case "heading":
                cutter.Section(part.Level, part.Title, sheet);
                break;
            case ChunkKind.Table:
                cutter.Table(part.Text, pages, sheet);
                break;
            case ChunkKind.Code:
                cutter.Code(part.Text, pages, sheet);
                break;
            default:
                cutter.Text(part.Text, pages, sheet, textKind);
                break;
        }
    }

    /// <summary>The text that the VLM read on a page that it read whole, or null.</summary>
    private static string? WholeReading(PageRecord page) =>
        page.Step3 == PageStep3Status.Done && page.ReadAs is not (PageReading.Pictures or PageReading.None)
            && page.VlmText is { } text && text.Trim().Length > 0
            ? MarkdownText.NeutraliseMarkers(text.Trim())
            : null;

    /// <summary>What the VLM read in each picture (FR-150), by file.</summary>
    private static Dictionary<string, string> Figures(DocumentRecord document)
    {
        var figures = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var page in document.Pages.Where(p => p.Step3 != PageStep3Status.Skipped && p.ReadAs == PageReading.Pictures
            && p.Figures is not null))
        {
            foreach (var figure in page.Figures!.Where(f => f.Text.Trim().Length > 0))
            {
                figures.TryAdd(figure.File, figure.Text.Trim());
            }
        }

        return figures;
    }

    /// <summary>The readings of the pictures of a block, as quotes, in the same words as the Markdown (without its comments). Each is used
    /// once.</summary>
    private static string Readings(string block, Dictionary<string, string> figures, string language, string? drawing)
    {
        if (figures.Count == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        var files = Pipeline.PictureFiles.References(block).Select(r => r.File);
        foreach (var file in drawing is { Length: > 0 } ? files.Append(drawing) : files)
        {
            if (!figures.Remove(file, out var text))
            {
                continue;
            }

            builder.Append("\n\n> **").Append(Loc.M("What the VLM read in the figure", language)).Append("**\n>");
            foreach (var line in MarkdownText.NeutraliseMarkers(text).Split('\n'))
            {
                builder.Append('\n').Append(line.TrimEnd('\r').Length == 0 ? ">" : "> " + line.TrimEnd('\r'));
            }
        }

        return builder.ToString();
    }

    /// <summary>The quote that took the place of a part of a table, code or paragraph that was joined to the part on an earlier
    /// page.</summary>
    private static bool IsJoinNote(Block block, string text) =>
        block.JoinedToPage is not null && !string.Equals(text, block.Markdown, StringComparison.Ordinal)
            && text.StartsWith("> ", StringComparison.Ordinal);

    /// <summary>
    /// For each block, the last page it runs to: the page of the last part that was joined to it. The parts are followed as
    /// <see cref="MarkdownRenderer.JoinTableParts"/> joins them: a table to the last table, a paragraph or code to the last paragraph.
    /// </summary>
    private static int[] LastPages(IReadOnlyList<Block> blocks, IReadOnlyList<int> effectivePages, IReadOnlyList<string> texts)
    {
        var last = effectivePages.ToArray();
        var tableHead = -1;
        var paragraphHead = -1;
        for (var i = 0; i < blocks.Count; i++)
        {
            var isTable = blocks[i].Kind is BlockKind.Table or BlockKind.SheetTable;
            var isParagraph = blocks[i].Kind == BlockKind.Paragraph;
            if (!IsJoinNote(blocks[i], texts[i]))
            {
                if (isTable && blocks[i].JoinedToPage is null)
                {
                    tableHead = i;
                }
                else if (isParagraph && blocks[i].JoinedToPage is null)
                {
                    paragraphHead = i;
                }

                continue;
            }

            var head = isTable ? tableHead : isParagraph ? paragraphHead : -1;
            if (head >= 0)
            {
                last[head] = Math.Max(last[head], effectivePages[i]);
            }
        }

        return last;
    }

    private static (int Level, string Title)? Heading(string markdown, bool latex = false)
    {
        var match = HeadingLine().Match(markdown.Trim());
        return match.Success ? (match.Groups[1].Length, Unescape(match.Groups[2].Value.Trim(), latex)) : null;
    }

    /// <summary>The text of a heading without the backslashes that escape the signs of Markdown.</summary>
    internal static string Unescape(string text) => Unescape(text, latex: false);

    /// <summary>
    /// <see cref="Unescape(string)"/>. When the equations are LaTeX (FR-200) the text between <c>$</c> is left as it is: its backslashes
    /// are LaTeX, not escapes of Markdown. A <c>$</c> of the text is written <c>\$</c> then, so what is between two unescaped <c>$</c> is
    /// an equation.
    /// </summary>
    internal static string Unescape(string text, bool latex)
    {
        if (!latex || !text.Contains('$', StringComparison.Ordinal))
        {
            return EscapedSign().Replace(text, "$1").Trim();
        }

        var builder = new StringBuilder(text.Length);
        var last = 0;
        foreach (Match equation in MathSpan().Matches(text))
        {
            builder.Append(EscapedSign().Replace(text[last..equation.Index], "$1")).Append(equation.Value);
            last = equation.Index + equation.Length;
        }

        return builder.Append(EscapedSign().Replace(text[last..], "$1")).ToString().Trim();
    }

    // $$...$$ and $...$ with no unescaped $ inside; a \$ inside is part of the LaTeX
    [GeneratedRegex(@"(?<!\\)\$\$(?:[^$\\]|\\.)+\$\$|(?<!\\)\$(?:[^$\\]|\\.)+\$")]
    private static partial Regex MathSpan();

    /// <summary><c>Start</c> and <c>End</c> are the positions of the piece in the text that was cut (<c>End</c> is not in it); -1 for
    /// none.</summary>
    private sealed record Segment(string Kind, string Text, int Level = 0, string Title = "", int Start = -1, int End = -1);

    /// <summary>A piece of Markdown cut into headings, tables, code blocks and paragraphs (comments are left out).</summary>
    private static IEnumerable<Segment> Segments(string markdown, bool latex = false)
    {
        // The lines are those of the text with its line ends (CRLF or LF) taken off; the position of each line in the text is kept.
        var raw = markdown.Split('\n');
        var lines = new string[raw.Length];
        var starts = new int[raw.Length];
        var position = 0;
        for (var n = 0; n < raw.Length; n++)
        {
            starts[n] = position;
            position += raw[n].Length + 1;
            lines[n] = n < raw.Length - 1 && raw[n].EndsWith('\r') ? raw[n][..^1] : raw[n];
        }

        int EndOf(int n) => starts[n] + lines[n].Length;
        var paragraph = new List<string>();
        var paragraphFirst = -1;
        var paragraphLast = -1;
        IEnumerable<Segment> FlushParagraph()
        {
            if (paragraph.Count > 0 && string.Join('\n', paragraph).Trim() is { Length: > 0 } text)
            {
                paragraph.Clear();
                return [new Segment(ChunkKind.Text, text, Start: starts[paragraphFirst], End: EndOf(paragraphLast))];
            }

            paragraph.Clear();
            return [];
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                foreach (var s in FlushParagraph())
                {
                    yield return s;
                }

                var fence = trimmed[..3];
                var code = new List<string> { line };
                var codeFirst = i;
                for (i++; i < lines.Length; i++)
                {
                    code.Add(lines[i]);
                    if (lines[i].TrimStart().StartsWith(fence, StringComparison.Ordinal))
                    {
                        break;
                    }
                }

                yield return new Segment(ChunkKind.Code, string.Join('\n', code), Start: starts[codeFirst], End: EndOf(Math.Min(i, lines.Length - 1)));
            }
            else if (trimmed.StartsWith('|'))
            {
                foreach (var s in FlushParagraph())
                {
                    yield return s;
                }

                var table = new List<string> { line };
                var tableFirst = i;
                while (i + 1 < lines.Length && lines[i + 1].TrimStart().StartsWith('|'))
                {
                    table.Add(lines[++i]);
                }

                yield return new Segment(ChunkKind.Table, string.Join('\n', table), Start: starts[tableFirst], End: EndOf(i));
            }
            else if (HeadingLine().Match(line) is { Success: true } heading)
            {
                foreach (var s in FlushParagraph())
                {
                    yield return s;
                }

                yield return new Segment("heading", string.Empty, heading.Groups[1].Length, Unescape(heading.Groups[2].Value, latex),
                    starts[i], EndOf(i));
            }
            else if (CommentLine().IsMatch(line))
            {
                continue;
            }
            else if (line.Trim().Length == 0)
            {
                foreach (var s in FlushParagraph())
                {
                    yield return s;
                }
            }
            else
            {
                if (paragraph.Count == 0)
                {
                    paragraphFirst = i;
                }

                paragraphLast = i;
                paragraph.Add(line);
            }
        }

        foreach (var s in FlushParagraph())
        {
            yield return s;
        }
    }

    /// <summary>Puts the pieces of a document into chunks: a new chunk at each heading, paragraphs together up to <see cref="MaxChars"/>,
    /// tables and code alone.</summary>
    private sealed class Cutter
    {
        private readonly List<Chunk> _chunks = [];
        private readonly List<(int Level, string Title)> _headings = [];
        private readonly StringBuilder _text = new();
        private string _kind = ChunkKind.Text;
        private string? _sheet;
        private int? _first;
        private int? _last;

        private IReadOnlyList<string> Path => [.. _headings.Select(h => h.Title)];

        public void Section(int level, string title, string? sheet)
        {
            Break();
            _headings.RemoveAll(h => h.Level >= level);
            if (sheet is not null && level == 1)
            {
                _headings.Clear();
            }

            // A heading is written without the spaces around it (a sheet can be named "  Sales  "); an empty one is not a heading.
            if (title.Trim() is { Length: > 0 } trimmed)
            {
                _headings.Add((level, trimmed));
            }
        }

        public void Text(string text, (int First, int Last)? pages, string? sheet, string kind)
        {
            // A piece whose pages are known is not put with one whose pages are not: the chunk would have pages that are only some of its
            // text's (FR-170).
            if (_text.Length > 0 && (_kind != kind || _sheet != sheet || _text.Length + 2 + text.Length > MaxChars
                || (pages is null) != (_first is null)))
            {
                Break();
            }

            if (_text.Length > 0)
            {
                _text.Append("\n\n");
            }

            _text.Append(text);
            _kind = kind;
            _sheet = sheet;
            Extend(pages);
        }

        public void Code(string text, (int First, int Last)? pages, string? sheet)
        {
            Break();
            Add(ChunkKind.Code, text, pages, sheet);
        }

        public void Table(string text, (int First, int Last)? pages, string? sheet)
        {
            Break();
            var lines = text.Split('\n');
            if (text.Length <= MaxChars || lines.Length <= 3)
            {
                Add(ChunkKind.Table, text, pages, sheet);
                return;
            }

            // A long table is cut between its rows; each part starts with the header row and the line under it.
            var header = lines[0] + "\n" + lines[1];
            var part = new StringBuilder(header);
            var rows = 0;
            foreach (var row in lines.Skip(2))
            {
                if (rows > 0 && part.Length + 1 + row.Length > MaxChars)
                {
                    Add(ChunkKind.Table, part.ToString(), pages, sheet);
                    part.Clear().Append(header);
                    rows = 0;
                }

                part.Append('\n').Append(row);
                rows++;
            }

            Add(ChunkKind.Table, part.ToString(), pages, sheet);
        }

        /// <summary>Ends the chunk of paragraphs that is being made.</summary>
        public void Break()
        {
            if (_text.Length > 0)
            {
                _chunks.Add(new Chunk { Headings = Path, Kind = _kind, FirstPage = _first, LastPage = _last,
                    Sheet = _sheet, Text = _text.ToString() });
            }

            _text.Clear();
            _first = null;
            _last = null;
        }

        public List<Chunk> Finish()
        {
            Break();
            return _chunks;
        }

        private void Add(string kind, string text, (int First, int Last)? pages, string? sheet) =>
            _chunks.Add(new Chunk { Headings = Path, Kind = kind, FirstPage = pages?.First, LastPage = pages?.Last,
                Sheet = sheet, Text = text });

        private void Extend((int First, int Last)? pages)
        {
            if (pages is { } p)
            {
                _first = _first is { } f ? Math.Min(f, p.First) : p.First;
                _last = _last is { } l ? Math.Max(l, p.Last) : p.Last;
            }
        }
    }

    [GeneratedRegex(@"^(#{1,6})\s+(.*\S)\s*$")]
    private static partial Regex HeadingLine();

    [GeneratedRegex(@"^\s*<!--.*-->\s*$")]
    private static partial Regex CommentLine();

    [GeneratedRegex(@"\\([\\`*_{}\[\]()#+\-.!|<>~^])")]
    private static partial Regex EscapedSign();
}
