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
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Xdr = DocumentFormat.OpenXml.Drawing.Spreadsheet;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Markdown;

namespace MarkPortO.Core.Ooxml;
/// <summary>A cell hidden by a merged range: it is in the first row of the range, and where the top-left cell of the range is (0-based in
/// <see cref="SheetContent.Rows"/>).</summary>
public readonly record struct MergeMark(bool FirstRow, int OriginRow, int OriginColumn);


/// <summary>An Excel table (<c>xl/tables</c>) of a sheet: its name, and its cells (0-based in <see cref="SheetContent.Rows"/>).</summary>
/// <summary>A shared string of a workbook: its text, and for rich text its parts, each with whether it has a strikethrough (null: as the
/// font of the cell).</summary>
internal sealed record SharedItem(string Plain, List<(string Text, bool? Struck, bool Bold, bool Italic)>? Runs)
{
    /// <summary>
    /// The text for a cell whose font has (or has not) a strikethrough; a part with a strikethrough is written between ~~ (FR-092). With
    /// <paramref name="marking"/>, a part in bold is written between ** and one in italic between * (FR-101), unless all the parts are.
    /// </summary>
    public string Text(bool cellStruck, bool marking = false)
    {
        if (Runs is null)
        {
            return cellStruck && Plain.Length > 0 ? Strikethrough.Wrap(Plain) : Plain;
        }

        var filled = Runs.Where(r => !string.IsNullOrWhiteSpace(r.Text)).ToList();
        var boldAllowed = marking && filled.Count > 0 && !filled.All(r => r.Bold);
        var italicAllowed = marking && filled.Count > 0 && !filled.All(r => r.Italic);
        var builder = new StringBuilder();
        foreach (var (text, struck, bold, italic) in Runs)
        {
            var piece = text;
            if (italicAllowed && italic)
            {
                piece = TextEmphasis.Italic(piece);
            }

            if (boldAllowed && bold)
            {
                piece = TextEmphasis.Bold(piece);
            }

            builder.Append((struck ?? cellStruck) ? Strikethrough.Wrap(piece) : piece);
        }

        return TextEmphasis.Merge(Strikethrough.Merge(builder.ToString()));
    }
}

/// <summary>A piece of the Markdown of a sheet: a table (or a part of one that runs over pages), or the comments and the charts.</summary>
/// <param name="Page">The page of the printed sheet (0-based) that the piece is on.</param>
/// <param name="HeadPage">For a table: the page where the table starts (the page of its first piece).</param>
public sealed record SheetPart(int Page, string Markdown, bool IsTable, int HeadPage);

public sealed record SheetTable(string Name, int FirstRow, int LastRow, int FirstColumn, int LastColumn, bool HasHeader);

/// <summary>A comment (note) of a cell (0-based in <see cref="SheetContent.Rows"/>).</summary>
public sealed record SheetNote(int Row, int Column, string Text);

/// <summary>
/// A picture of the sheet (FR-135): the cell that its top-left corner is fixed to (0-based in <see cref="SheetContent.Rows"/>; the row can
/// be outside
/// the used range, the column is kept inside it), and its Markdown.
/// </summary>
public sealed record SheetPicture(int Row, int Column, string Markdown);

/// <summary>
/// A drawn shape of the sheet (FR-136), to be cut out of the page image: the number of its mark, the column (0-based in
/// <see cref="SheetContent.Rows"/>,
/// inside the used range) and the row of its top-left cell, and its box in points from the top left of the used range, turned by
/// <paramref name="Degrees"/>.
/// Shapes cut out together ("Group nearby shapes") are one, with the boxes of the shapes in it (<paramref name="Parts"/>, after they are
/// turned), so
/// that it can be cut out page by page when they are printed on more than one page; and the text of the picture
/// (<paramref name="Description"/>).
/// </summary>
public sealed record SheetShape(int Mark, int Row, int Column, double X, double Y, double Width, double Height, double Degrees,
    IReadOnlyList<SheetShapePart>? Parts = null, string? Description = null);

/// <summary>One shape of a <see cref="SheetShape"/> of several: the row and column of its top-left cell, and the box that holds it after it
/// is turned.</summary>
public sealed record SheetShapePart(int Row, int Column, double X, double Y, double Width, double Height);

/// <summary>The contents of one worksheet, limited to its used range.</summary>
public sealed class SheetContent
{
    public required string Name { get; init; }

    public bool Hidden { get; init; }

    /// <summary>
    /// 1-based first and last column and row of the used range: the cells with a value or a format, and the cells that the printed
    /// pictures, shapes and charts lie on (Excel prints them too).
    /// </summary>
    public int FirstColumn { get; init; }

    public int LastColumn { get; init; }

    public int FirstRow { get; init; }

    public int LastRow { get; init; }

    /// <summary>
    /// The rows and columns (0-based, in <see cref="Rows"/>) of the cells with a value or a format, without those that only the drawing
    /// or a text spilling over the empty cells adds: the tables are written within them. Null when they are all of the used range.
    /// </summary>
    public (int FirstRow, int LastRow, int From, int To)? CellArea { get; init; }

    /// <summary>Cell texts of the used range: <c>Rows[r][c]</c> is row <c>FirstRow + r</c>, column <c>FirstColumn + c</c>.</summary>
    public required string[][] Rows { get; init; }

    /// <summary>The cells (0-based row and column in <see cref="Rows"/>) hidden by a merged cell: written as a mark in Markdown
    /// (FR-059).</summary>
    public IReadOnlyDictionary<(int Row, int Column), MergeMark> HiddenByMerge { get;
        init; } = new Dictionary<(int Row, int Column), MergeMark>();

    /// <summary>The Excel tables of the sheet (FR-070). When they are stacked and cover the content beside them, each is written as a table
    /// of its own.</summary>
    public IReadOnlyList<SheetTable> Tables { get; init; } = [];

    /// <summary>The charts of the sheet (FR-070): written after the tables, in the first part of a sheet that is cut into parts.</summary>
    public IReadOnlyList<ChartInfo> Charts { get; init; } = [];

    /// <summary>The comments of the cells (FR-070): written after the tables.</summary>
    public IReadOnlyList<SheetNote> Notes { get; init; } = [];

    /// <summary>The pictures of the sheet, when they are saved (FR-135), and the marks of its drawn shapes (FR-136): each before the first
    /// piece that starts below its row.</summary>
    /// <summary>The pictures and drawn shapes, at their cells. Set again when shapes cut out together are cut out page by page
    /// (Step1Worker).</summary>
    public IReadOnlyList<SheetPicture> Pictures { get; set; } = [];

    /// <summary>The drawn shapes of the sheet that are cut out of the page images (FR-136); their marks are in
    /// <see cref="Pictures"/>.</summary>
    public IReadOnlyList<SheetShape> Shapes { get; init; } = [];

    /// <summary>Height in points of each row of the used range (0 for a hidden row). Index 0 is <see cref="FirstRow"/>.</summary>
    public double[] RowHeightsPoints { get; init; } = [];

    /// <summary>
    /// Width in points of each column of the used range with the default font of the workbook (a Japanese font is wider than Calibri), for
    /// the
    /// places of the drawn shapes (FR-136). The same as <see cref="ColumnWidthsPoints"/> when the shapes are not cut out.
    /// </summary>
    public double[] ShapeColumnWidthsPoints { get; init; } = [];

    /// <summary>The rows (0-based in <see cref="Rows"/>) that are hidden: they are not in the image, so they are not in the Markdown either
    /// (FR-070).</summary>
    public IReadOnlySet<int> HiddenRows { get; init; } = new HashSet<int>();

    /// <summary>The columns (0-based in <see cref="Rows"/>) that are hidden (FR-070).</summary>
    public IReadOnlySet<int> HiddenColumns { get; init; } = new HashSet<int>();

    /// <summary>
    /// The cells (0-based row and column in <see cref="Rows"/>) that have a border on at least one side, with or without a value (FR-122).
    /// A bordered
    /// cell is part of a table even when it is empty, so a column that has no values yet does not cut a table in two.
    /// </summary>
    public IReadOnlySet<(int Row, int Column)> Bordered { get; init; } = new HashSet<(int Row, int Column)>();

    /// <summary>The cells (0-based row and column in <see cref="Rows"/>) whose format fills them with a colour other than white
    /// (FR-132).</summary>
    public IReadOnlySet<(int Row, int Column)> Filled { get; init; } = new HashSet<(int Row, int Column)>();

    /// <summary>The cells (0-based row and column in <see cref="Rows"/>) whose format writes them in bold (FR-132).</summary>
    public IReadOnlySet<(int Row, int Column)> Bold { get; init; } = new HashSet<(int Row, int Column)>();

    /// <summary>The indent of the cells (0-based row and column in <see cref="Rows"/>) whose format indents the text (Format Cells &gt;
    /// Alignment &gt; Indent).</summary>
    public IReadOnlyDictionary<(int Row, int Column), int> Indents { get; init; } = new Dictionary<(int Row, int Column), int>();

    /// <summary>The first row is the header row of an Excel table (FR-060). A sheet has no header otherwise.</summary>
    public bool HasHeaderRow { get; init; }

    /// <summary>Width in points of each column of the used range (0 for a hidden column). Index 0 is <see cref="FirstColumn"/>.</summary>
    public required double[] ColumnWidthsPoints { get; init; }

    public bool IsEmpty => Rows.Length == 0;

    public int ColumnCount => LastColumn - FirstColumn + 1;

    public double TotalWidthPoints => ColumnWidthsPoints.Sum();

    /// <summary>For example <c>A:P</c> (column letters of used-range columns <paramref name="fromIndex"/> to <paramref name="toIndex"/>,
    /// 0-based).</summary>
    public string ColumnRange(int fromIndex, int toIndex) =>
        $"{ExcelColumn.Name(FirstColumn + fromIndex)}:{ExcelColumn.Name(FirstColumn + toIndex)}";

    /// <summary>The cells of the given used-range columns (0-based, inclusive) as a Markdown table.</summary>
    public string ToMarkdown(int fromIndex, int toIndex) =>
        string.Join("\n\n", ToMarkdownParts(fromIndex, toIndex, null).Select(part => part.Markdown).Where(markdown => markdown.Length > 0));

    /// <summary>
    /// The same Markdown as pieces: a table that runs over several pages of the printed sheet is cut at the page breaks, one table for each
    /// page
    /// (FR-090). <paramref name="rowPages"/> is the page (0-based) of each row of the sheet; null puts everything on page 0.
    /// </summary>
    public IReadOnlyList<SheetPart> ToMarkdownParts(int fromIndex, int toIndex, IReadOnlyList<int>? rowPages)
    {
        var parts = new List<SheetPart>();

        // The row where each piece starts, for the places of the pictures (FR-135); int.MinValue for the later pieces of a table, which no
        // picture comes before.
        var starts = new List<int>();

        // One table of the sheet, as one piece for each page that its rows are on.
        void AddTable(int firstRow, int lastRow, int from, int to, bool hasHeader, bool skipEmptyRows, string? heading)
        {
            // The empty rows and columns that only a picture, a shape or a text spilling over them adds are not part of a table.
            if (CellArea is { } area)
            {
                (firstRow, lastRow) = (Math.Max(firstRow, area.FirstRow), Math.Min(lastRow, area.LastRow));
                (from, to) = (Math.Max(from, area.From), Math.Min(to, area.To));
                if (firstRow > lastRow || from > to)
                {
                    return;
                }
            }

            hasHeader = hasHeader || HasFormattedHeader(firstRow, lastRow, from, to);
            var groups = new List<(int First, int Last, int Page)>();
            var previous = 0;
            for (var r = firstRow; r <= lastRow && r < Rows.Length; r++)
            {
                var page = rowPages is null ? 0 : Math.Max(previous, r < rowPages.Count ? rowPages[r] : previous);
                previous = page;
                if (groups.Count > 0 && groups[^1].Page == page)
                {
                    groups[^1] = (groups[^1].First, r, page);
                }
                else
                {
                    groups.Add((r, r, page));
                }
            }

            var started = false;
            var headPage = groups.Count > 0 ? groups[0].Page : 0;
            var folded = FoldedColumns(firstRow, lastRow, from, to, skipEmptyRows); // the same columns on every page of the table
            foreach (var (first, last, page) in groups)
            {
                var markdown = Block(first, last, from, to, hasHeader: !started && hasHeader, skipEmptyRows, folded);
                if (markdown.Length == 0)
                {
                    continue;
                }

                parts.Add(new SheetPart(page, !started && heading is not null ? heading + "\n\n" + markdown : markdown,
                    IsTable: true, headPage));
                starts.Add(started ? int.MinValue : first);
                started = true;
            }
        }

        // The paragraphs of the sheet, with the column and the format indent of their first cell (see IndentParagraphs).
        var paragraphs = new List<(int Part, int Column, int Indent)>();

        // A paragraph of the sheet, on the page that its row is on.
        void AddParagraph(int row, string text, bool indented = true)
        {
            var page = rowPages is not null && row < rowPages.Count ? rowPages[row] : 0;
            var column = Enumerable.Range(fromIndex, toIndex - fromIndex + 1)
                .FirstOrDefault(c => row < Rows.Length && c < Rows[row].Length && !HiddenColumns.Contains(c)
                    && Rows[row][c].Trim().Length > 0, fromIndex);
            if (indented)
            {
                paragraphs.Add((parts.Count, column, Indents.TryGetValue((row, column), out var indent) ? indent : 0));
            }

            parts.Add(new SheetPart(page, MarkdownText.Escape(text).Replace("\r", string.Empty, StringComparison.Ordinal).Trim(),
                IsTable: false, page));
            starts.Add(row);
        }

        // The notes beside a bordered table (FR-131): lines of text, not indented by how far right of the other lines they are.
        var sideNotes = new HashSet<(int FirstRow, int LastRow, int From, int To)>();
        if (StackedBlocks() is { } blocks)
        {
            foreach (var (first, last, table) in blocks)
            {
                if (table is null)
                {
                    // The rows between the tables, without the empty rows at their top and bottom.
                    var filled = Enumerable.Range(first, last - first + 1).Where(r
                        => !HiddenRows.Contains(r) && HasContent(r, fromIndex, toIndex)).ToList();
                    if (filled.Count == 1 && SingleTextCell(filled[0], fromIndex, toIndex) is { } title)
                    {
                        AddParagraph(filled[0], title);
                    }
                    else if (filled.Count > 0)
                    {
                        AddTable(filled[0], filled[^1], fromIndex, toIndex, hasHeader: false, skipEmptyRows: false, heading: null);
                    }

                    continue;
                }

                var from = Math.Max(fromIndex, table.FirstColumn);
                var to = Math.Min(toIndex, table.LastColumn);
                if (from <= to)
                {
                    AddTable(table.FirstRow, table.LastRow, from, to, table.HasHeader, skipEmptyRows: false,
                        heading: "### " + MarkdownText.EscapeCell(table.Name));
                }
            }
        }
        else if (!HasHeaderRow && SplitByBorders(Regions(0, Rows.Length - 1, fromIndex, toIndex), sideNotes) is { Count: > 1 } regions)
        {
            // Tables drawn on the sheet without the Excel table feature: each is written as a table of its own.
            // A block of one cell with text, such as a title or a note, is a paragraph, not a table of one cell. It also cuts the
            // thin blocks before it from those after it: they are not the rows of one table.
            var pending = new List<(int FirstRow, int LastRow, int From, int To)>();
            void Flush()
            {
                foreach (var r in JoinThinBlocks(pending))
                {
                    AddTable(r.FirstRow, r.LastRow, r.From, r.To, hasHeader: false, skipEmptyRows: r.Joined, heading: null);
                }

                pending.Clear();
            }

            foreach (var region in regions)
            {
                if (region.FirstRow == region.LastRow && (SingleTextCell(region.FirstRow, region.From, region.To)
                    ?? LooseRowText(region.FirstRow, region.From, region.To)) is { } text)
                {
                    Flush();
                    AddParagraph(region.FirstRow, text, indented: !sideNotes.Contains(region));
                }
                else if (HasText(region.FirstRow, region.LastRow, region.From, region.To))
                {
                    pending.Add(region);
                }
            }

            Flush();
        }
        else
        {
            AddTable(0, Rows.Length - 1, fromIndex, toIndex, HasHeaderRow, skipEmptyRows: false, heading: null);
        }

        IndentParagraphs(parts, paragraphs);
        PlacePictures(parts, starts, fromIndex, toIndex, rowPages);

        var notes = Notes
            .Where(n => n.Column >= fromIndex && n.Column <= toIndex && !HiddenRows.Contains(n.Row) && !HiddenColumns.Contains(n.Column))
            .Select(n => "> **" + ExcelColumn.Name(FirstColumn + n.Column) + (FirstRow + n.Row).ToString(CultureInfo.InvariantCulture)
                + "**: " + MarkdownText.EscapeCell(n.Text))
            .ToList();
        if (notes.Count > 0)
        {
            parts.Add(new SheetPart(0, string.Join("\n>\n", notes), IsTable: false, 0));
        }

        if (fromIndex == 0)
        {
            parts.AddRange(Charts.Select(chart => new SheetPart(0, chart.ToMarkdown(), IsTable: false, 0)));
        }

        return parts;
    }

    /// <summary>
    /// Puts the pictures of the columns of this part of the sheet (FR-135) among the pieces: each before the first piece that starts below
    /// its row,
    /// or after the last one. A picture is on the page where its row is printed.
    /// </summary>
    private void PlacePictures(List<SheetPart> parts, List<int> starts, int fromIndex, int toIndex, IReadOnlyList<int>? rowPages)
    {
        var pictures = Pictures.Where(p => p.Column >= fromIndex && p.Column <= toIndex).OrderBy(p => p.Row).ThenBy(p => p.Column).ToList();
        if (pictures.Count == 0)
        {
            return;
        }

        SheetPart PieceOf(SheetPicture picture)
        {
            var row = Math.Clamp(picture.Row, 0, Math.Max(0, Rows.Length - 1));
            var page = rowPages is not null && row < rowPages.Count ? rowPages[row] : 0;
            return new SheetPart(page, picture.Markdown, IsTable: false, page);
        }

        var placed = new List<SheetPart>(parts.Count + pictures.Count);
        var next = 0;
        for (var i = 0; i < parts.Count; i++)
        {
            while (next < pictures.Count && starts[i] > pictures[next].Row)
            {
                placed.Add(PieceOf(pictures[next++]));
            }

            placed.Add(parts[i]);
        }

        while (next < pictures.Count)
        {
            placed.Add(PieceOf(pictures[next++]));
        }

        parts.Clear();
        parts.AddRange(placed);
    }

    /// <summary>
    /// Indents the paragraphs that no table cuts from each other: by how many columns right of the leftmost of them their text starts (a
    /// list laid
    /// out in columns), and by the indent of the format of the cell. Each step is two wide spaces (U+3000): spaces or a tab would make a
    /// code block.
    /// </summary>
    private static void IndentParagraphs(List<SheetPart> parts, List<(int Part, int Column, int Indent)> paragraphs)
    {
        var start = 0;
        while (start < paragraphs.Count)
        {
            var end = start;
            while (end + 1 < paragraphs.Count
                && Enumerable.Range(paragraphs[end].Part + 1, paragraphs[end + 1].Part - paragraphs[end].Part - 1).All(i
                    => !parts[i].IsTable))
            {
                end++;
            }

            var group = paragraphs.GetRange(start, end - start + 1);
            var left = group.Min(p => p.Column);
            foreach (var (part, column, indent) in group)
            {
                var steps = column - left + indent;
                if (steps > 0 && parts[part].Markdown.Length > 0)
                {
                    var prefix = string.Concat(Enumerable.Repeat("　　", steps));
                    parts[part] = parts[part] with { Markdown = prefix + parts[part].Markdown.Replace("\n",
                        "\n" + prefix, StringComparison.Ordinal) };
                }
            }

            start = end + 1;
        }
    }

    /// <summary>
    /// The first row of a table drawn on the sheet is its header when the format says so (FR-132): every cell with text in it is filled
    /// with
    /// a colour, or every one is bold, and no cell with text in the next row is. Only a clear case counts: without a difference in the
    /// format, with a second row formatted the same way (a header of two rows, a filled first column), or with a cell of the first row
    /// merged
    /// into the rows below, the table has no header row, as before.
    /// </summary>
    private bool HasFormattedHeader(int firstRow, int lastRow, int from, int to)
    {
        if (Filled.Count == 0 && Bold.Count == 0)
        {
            return false;
        }

        var rows = Enumerable.Range(firstRow, Math.Min(lastRow, Rows.Length - 1) - firstRow + 1).Where(r
            => !HiddenRows.Contains(r)).ToList();
        if (rows.Count < 2 || !HasContent(rows[0], from, to))
        {
            return false;
        }

        var head = rows[0];
        var next = rows.Skip(1).FirstOrDefault(r => ContentCells(r, from, to) > 0, -1);
        if (next < 0)
        {
            return false;
        }

        var columns = Enumerable.Range(from, to - from + 1).Where(c => !HiddenColumns.Contains(c)).ToList();
        List<int> WithText(int row) => [.. columns.Where(c => c < Rows[row].Length && Rows[row][c].Trim().Length > 0)];

        // A cell of the first row that goes on in the rows below (or comes from the rows above) is not a header of one row.
        if (columns.Any(c => HiddenByMerge.TryGetValue((head, c), out var mark) && !mark.FirstRow)
            || rows.Skip(1).Any(r => columns.Any(c => HiddenByMerge.TryGetValue((r, c), out var mark) && mark.OriginRow == head)))
        {
            return false;
        }

        var headCells = WithText(head);
        var nextCells = WithText(next);
        bool Only(IReadOnlySet<(int Row, int Column)> format) =>
            headCells.Count > 0 && headCells.All(c => format.Contains((head, c))) && !nextCells.Any(c => format.Contains((next, c)));

        return Only(Filled) || Only(Bold);
    }

    /// <summary>
    /// The text of the row when it has one cell with text in the columns and that text is not a number: a title or a note, which is a
    /// sentence and
    /// not a table. <c>null</c> otherwise (no text, more than one cell, a number, a hidden row).
    /// </summary>
    private string? SingleTextCell(int row, int fromIndex, int toIndex)
    {
        if (HiddenRows.Contains(row) || row >= Rows.Length)
        {
            return null;
        }

        string? found = null;
        for (var c = fromIndex; c <= toIndex && c < Rows[row].Length; c++)
        {
            if (HiddenColumns.Contains(c) || Rows[row][c].Trim().Length == 0)
            {
                continue;
            }

            if (found is not null)
            {
                return null;
            }

            found = Rows[row][c];
        }

        return found is not null && !found.All(ch => "0123456789.,-+$%()¥ ".Contains(ch, StringComparison.Ordinal)) ? found : null;
    }

    /// <summary>
    /// The cells of a row that has text and no border, on a sheet that draws its tables with borders (a legend, a note), as one line of
    /// text.
    /// <c>null</c> when the row has a border, one cell only (see <see cref="SingleTextCell"/>) or nothing but numbers.
    /// </summary>
    private string? LooseRowText(int row, int fromIndex, int toIndex)
    {
        if (Bordered.Count == 0 || HiddenRows.Contains(row) || row >= Rows.Length
            || Enumerable.Range(fromIndex, toIndex - fromIndex + 1).Any(c => Bordered.Contains((row, c))))
        {
            return null;
        }

        var cells = Enumerable.Range(fromIndex, toIndex - fromIndex + 1)
            .Where(c => c < Rows[row].Length && !HiddenColumns.Contains(c) && Rows[row][c].Trim().Length > 0)
            .Select(c => Rows[row][c].Trim())
            .ToList();
        return cells.Count > 1 && cells.Any(t => !t.All(ch => "0123456789.,-+$%()¥ ".Contains(ch, StringComparison.Ordinal)))
            ? string.Join("　", cells) : null;
    }

    // A block with no text and no border (what is left of cells that the sheet does not show) is not a table.
    private bool HasText(int firstRow, int lastRow, int fromIndex, int toIndex) =>
        Enumerable.Range(firstRow, lastRow - firstRow + 1).Any(r => HasContent(r, fromIndex, toIndex)
            || Enumerable.Range(fromIndex, toIndex - fromIndex + 1).Any(c => Bordered.Contains((r, c))));

    private int ContentCells(int row, int fromIndex, int toIndex) =>
        Enumerable.Range(fromIndex, toIndex - fromIndex + 1).Count(c => c < Rows[row].Length && !HiddenColumns.Contains(c)
            && Rows[row][c].Trim().Length > 0);

    private bool HasContent(int row, int fromIndex, int toIndex) =>
        !HiddenRows.Contains(row)
        && Enumerable.Range(fromIndex, toIndex - fromIndex + 1).Any(c => c < Rows[row].Length
            && !HiddenColumns.Contains(c)
            && (Rows[row][c].Length > 0 || HiddenByMerge.ContainsKey((row, c))));

    private bool IsFilled(int row, int column) =>
        !HiddenRows.Contains(row) && !HiddenColumns.Contains(column)
        && column < Rows[row].Length
        && (Rows[row][column].Length > 0 || HiddenByMerge.ContainsKey((row, column)) || Overflow.Contains((row, column))
            || Bordered.Contains((row, column)));

    private HashSet<(int Row, int Column)>? overflow;

    // The empty cells that the text of the cell on their left runs over: on the sheet the text is drawn across them, so they do not cut a
    // block.
    private HashSet<(int Row, int Column)> Overflow => overflow ??= BuildOverflow();

    private HashSet<(int Row, int Column)> BuildOverflow()
    {
        var covered = new HashSet<(int, int)>();
        for (var r = 0; r < Rows.Length; r++)
        {
            for (var c = 0; c < Rows[r].Length && c < ColumnWidthsPoints.Length; c++)
            {
                var text = Rows[r][c];
                if (text.Length == 0 || text.Contains('\n', StringComparison.Ordinal) || text.All(ch
                    => "0123456789.,-+$%()¥ ".Contains(ch, StringComparison.Ordinal)))
                {
                    continue; // a number does not run over the cells beside it
                }

                var need = text.Sum(ch => ch < 256 ? 5.5 : 11.0);
                var have = ColumnWidthsPoints[c];
                for (var k = c + 1; have < need && k < Rows[r].Length && k < ColumnWidthsPoints.Length
                    && Rows[r][k].Length == 0 && !HiddenByMerge.ContainsKey((r, k)); k++)
                {
                    covered.Add((r, k));
                    have += ColumnWidthsPoints[k];
                }
            }
        }

        return covered;
    }

    // The blocks of content, cut at the rows and then the columns that are empty all across (and again inside each block),
    // from the top and the left. A block is the smallest rectangle around its cells.
    private List<(int FirstRow, int LastRow, int From, int To)> Regions(int firstRow, int lastRow, int from, int to)
    {
        var result = new List<(int, int, int, int)>();
        Cut(firstRow, lastRow, from, to, byRows: true, otherDidNotSplit: false);
        return result;

        void Cut(int r0, int r1, int c0, int c1, bool byRows, bool otherDidNotSplit)
        {
            var spans = Spans(r0, r1, c0, c1, byRows);
            if (spans.Count == 1)
            {
                var (s, e) = spans[0];
                var (nr0, nr1, nc0, nc1) = byRows ? (s, e, c0, c1) : (r0, r1, s, e);
                if (otherDidNotSplit)
                {
                    result.Add((nr0, nr1, nc0, nc1));
                }
                else
                {
                    Cut(nr0, nr1, nc0, nc1, !byRows, otherDidNotSplit: true);
                }

                return;
            }

            foreach (var (s, e) in spans)
            {
                if (byRows)
                {
                    Cut(s, e, c0, c1, byRows: false, otherDidNotSplit: false);
                }
                else
                {
                    Cut(r0, r1, s, e, byRows: true, otherDidNotSplit: false);
                }
            }
        }
    }

    // On a sheet that draws its tables with borders, a row with text and no border at all is not a row of the table beside it: it is a
    // title or
    // a note. A block is cut at such rows, and each of them is a block of one row (a paragraph when it is one cell of text).
    private List<(int FirstRow, int LastRow, int From, int To)> SplitByBorders(
        List<(int FirstRow, int LastRow, int From, int To)> regions,
        HashSet<(int FirstRow, int LastRow, int From, int To)> sideNotes)
    {
        if (Bordered.Count == 0)
        {
            return regions;
        }

        return [.. SplitRowsByBorders(regions).SelectMany(region => SplitSideNotes(region, sideNotes))];
    }

    /// <summary>
    /// The text with no border, left or right of the bordered columns of a table and right against them, is not a column of the table when
    /// it
    /// is beside fewer than half of the bordered rows: notes written beside the table (FR-131). Each of its rows is cut off as a block of
    /// one
    /// row (a line of text), the ones on the left before the table and the ones on the right after it. Text beside half of the rows or more
    /// stays in the table: the labels of a form whose fields only have a border, or a column of the table that has no border.
    /// When the bordered columns have a header row that the format shows (FR-132) and the text beside it has no part in that format, the
    /// text
    /// is notes however many rows it is beside: a column of the table would have its cell in the header row.
    /// </summary>
    private IEnumerable<(int FirstRow, int LastRow, int From, int To)> SplitSideNotes(
        (int FirstRow, int LastRow, int From, int To) region,
        HashSet<(int FirstRow, int LastRow, int From, int To)> sideNotes)
    {
        var (first, last, from, to) = region;
        var rows = Enumerable.Range(first, last - first + 1).Where(r => !HiddenRows.Contains(r)).ToList();
        var columns = Enumerable.Range(from, to - from + 1).Where(c => !HiddenColumns.Contains(c)).ToList();
        var borderedRows = rows.Count(r => columns.Any(c => Bordered.Contains((r, c))));
        var borderedColumns = columns.Where(c => rows.Any(r => Bordered.Contains((r, c)))).ToList();
        var header = borderedColumns.Count > 0 && rows.Count > 0 && HasFormattedHeader(first, last,
            borderedColumns[0], borderedColumns[^1]);
        if (borderedColumns.Count == 0 || (borderedRows < 3 && !header))
        {
            yield return region;
            yield break;
        }

        // The rows of one side that have text, when that side is notes: few rows, and no merged cell (it may reach into the table).
        List<int> Notes(int sideFrom, int sideTo)
        {
            var side = columns.Where(c => c >= sideFrom && c <= sideTo).ToList();
            if (side.Count == 0 || rows.Any(r => side.Any(c => HiddenByMerge.ContainsKey((r, c)))))
            {
                return [];
            }

            var withText = rows.Where(r => side.Any(c => c < Rows[r].Length && Rows[r][c].Trim().Length > 0)).ToList();
            if (header && !side.Any(c => Filled.Contains((rows[0], c)) || Bold.Contains((rows[0], c))))
            {
                return withText;
            }

            return borderedRows >= 3 && withText.Count * 2 < borderedRows ? withText : [];
        }

        var left = Notes(from, borderedColumns[0] - 1);
        var right = Notes(borderedColumns[^1] + 1, to);
        if (left.Count == 0 && right.Count == 0)
        {
            yield return region;
            yield break;
        }

        var tableFrom = left.Count > 0 ? borderedColumns[0] : from;
        var tableTo = right.Count > 0 ? borderedColumns[^1] : to;
        foreach (var r in left)
        {
            var note = (r, r, from, tableFrom - 1);
            sideNotes.Add(note);
            yield return note;
        }

        yield return (first, last, tableFrom, tableTo);
        foreach (var r in right)
        {
            var note = (r, r, tableTo + 1, to);
            sideNotes.Add(note);
            yield return note;
        }
    }

    private List<(int FirstRow, int LastRow, int From, int To)> SplitRowsByBorders(List<(int FirstRow,
        int LastRow, int From, int To)> regions)
    {

        var result = new List<(int FirstRow, int LastRow, int From, int To)>();
        foreach (var (first, last, from, to) in regions)
        {
            // Below the first bordered row, only a row of one cell (a note) is cut off: a row of several cells there, such as a total row
            // that has no border, goes on with the table. Above it (a title, a legend) every row with text is cut off.
            var firstBordered = Enumerable.Range(first, last - first + 1).FirstOrDefault(r
                => Enumerable.Range(from, to - from + 1).Any(c => Bordered.Contains((r, c))), -1);
            // A block with no border at all, whose rows have several cells for three rows or more, is a table that is drawn without
            // borders:
            // it is not cut into lines (only a row of one cell in it, a title or a note, is).
            var withoutBorders = firstBordered < 0 && Enumerable.Range(first, last - first + 1).Count(r
                => !HiddenRows.Contains(r) && ContentCells(r, from, to) > 1) < 3;
            var loose = Enumerable.Range(first, last - first + 1)
                .Where(r => !HiddenRows.Contains(r) && HasContent(r, from, to) && !Enumerable.Range(from, to - from + 1).Any(c
                    => Bordered.Contains((r, c)))
                    && (withoutBorders || r < firstBordered || ContentCells(r, from, to) == 1))
                .ToHashSet();
            if (loose.Count == 0)
            {
                result.Add((first, last, from, to));
                continue;
            }

            var start = first;
            for (var r = first; r <= last; r++)
            {
                if (!loose.Contains(r))
                {
                    continue;
                }

                if (r > start)
                {
                    result.Add(TrimColumns(start, r - 1, from, to));
                }

                // The cells of the row, cut where the columns are empty: a title and a legend far from it are not one table row.
                var segmentStart = -1;
                for (var c = from; c <= to + 1; c++)
                {
                    var has = c <= to && !HiddenColumns.Contains(c) && c < Rows[r].Length
                        && (Rows[r][c].Length > 0 || HiddenByMerge.ContainsKey((r, c)));
                    if (has && segmentStart < 0)
                    {
                        segmentStart = c;
                    }
                    else if (!has && segmentStart >= 0 && c <= to && !HiddenColumns.Contains(c))
                    {
                        result.Add((r, r, segmentStart, c - 1));
                        segmentStart = -1;
                    }
                }

                if (segmentStart >= 0)
                {
                    result.Add((r, r, segmentStart, to));
                }

                start = r + 1;
            }

            if (start <= last)
            {
                result.Add(TrimColumns(start, last, from, to));
            }
        }

        return result;
    }

    // The columns of a block that is left of a cut: the empty ones at its two ends (that a merged title of the cut-off row reached) go.
    private (int FirstRow, int LastRow, int From, int To) TrimColumns(int firstRow, int lastRow, int from, int to)
    {
        bool Used(int column) => Enumerable.Range(firstRow, lastRow - firstRow + 1).Any(r => IsFilled(r, column));
        while (from < to && !Used(from))
        {
            from++;
        }

        while (to > from && !Used(to))
        {
            to--;
        }

        return (firstRow, lastRow, from, to);
    }

    // Blocks of one row each, one below the other with their columns overlapping (the rows of a table that has an empty row between them),
    // are one table: a table of its own for every row only adds noise. Blocks of more than one row are kept as they are.
    private static List<(int FirstRow, int LastRow, int From, int To,
        bool Joined)> JoinThinBlocks(List<(int FirstRow, int LastRow, int From, int To)> regions)
    {
        var result = new List<(int FirstRow, int LastRow, int From, int To, bool Joined)>();
        foreach (var (first, last, from, to) in regions)
        {
            if (result.Count > 0 && first == last)
            {
                var previous = result[^1];
                var previousIsThin = previous.Joined || previous.FirstRow == previous.LastRow;
                if (previousIsThin && first > previous.LastRow && from <= previous.To && to >= previous.From)
                {
                    result[^1] = (previous.FirstRow, last, Math.Min(previous.From, from), Math.Max(previous.To, to), true);
                    continue;
                }
            }

            result.Add((first, last, from, to, false));
        }

        return result;
    }

    // The runs of rows (or columns) that are not empty all across, in the given block.
    private List<(int Start, int End)> Spans(int r0, int r1, int c0, int c1, bool byRows)
    {
        var spans = new List<(int, int)>();
        var start = -1;
        var (lo, hi) = byRows ? (r0, r1) : (c0, c1);
        for (var i = lo; i <= hi + 1; i++)
        {
            // A hidden row or column is not in the output: it neither joins nor cuts.
            if (i <= hi && (byRows ? HiddenRows.Contains(i) : HiddenColumns.Contains(i)))
            {
                continue;
            }

            var filled = i <= hi && (byRows
                ? Enumerable.Range(c0, c1 - c0 + 1).Any(c => r0 <= i && i < Rows.Length && IsFilled(i, c))
                : Enumerable.Range(r0, r1 - r0 + 1).Any(r => r < Rows.Length && IsFilled(r, i)));
            if (filled && start < 0)
            {
                start = i;
            }
            else if (!filled && start >= 0)
            {
                spans.Add((start, i - 1));
                start = -1;
            }
        }

        return spans;
    }

    // The tables and the rows between them, from the top, when the tables are one above the other and nothing is beside them; otherwise
    // null.
    private List<(int First, int Last, SheetTable? Table)>? StackedBlocks()
    {
        if (Tables.Count == 0)
        {
            return null;
        }

        var ordered = Tables.OrderBy(t => t.FirstRow).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            var table = ordered[i];
            if (i > 0 && table.FirstRow <= ordered[i - 1].LastRow)
            {
                return null; // two tables share a row
            }

            for (var r = table.FirstRow; r <= table.LastRow; r++)
            {
                for (var c = 0; c < Rows[r].Length; c++)
                {
                    if ((c < table.FirstColumn || c > table.LastColumn) && (Rows[r][c].Length > 0 || HiddenByMerge.ContainsKey((r, c))))
                    {
                        return null; // content beside the table
                    }
                }
            }
        }

        var blocks = new List<(int, int, SheetTable?)>();
        var cursor = 0;
        foreach (var table in ordered)
        {
            if (table.FirstRow > cursor)
            {
                blocks.Add((cursor, table.FirstRow - 1, null));
            }

            blocks.Add((table.FirstRow, table.LastRow, table));
            cursor = table.LastRow + 1;
        }

        if (cursor < Rows.Length)
        {
            blocks.Add((cursor, Rows.Length - 1, null));
        }

        // One table that is all of the sheet needs no heading: it is the sheet's table.
        return blocks.Count == 1 ? null : blocks;
    }

    // The cells of rows firstRow..lastRow and columns fromIndex..toIndex as a Markdown table (hidden rows and columns left out).
    private string Block(int firstRow, int lastRow, int fromIndex, int toIndex, bool hasHeader, bool skipEmptyRows = false,
        IReadOnlySet<int>? foldedColumns = null)
    {
        var rows = new List<IReadOnlyList<string>>();
        for (var r = firstRow; r <= lastRow && r < Rows.Length; r++)
        {
            if (HiddenRows.Contains(r) || (skipEmptyRows && !HasContent(r, fromIndex, toIndex)))
            {
                continue;
            }

            var row = Rows[r];
            var cells = Enumerable.Range(fromIndex, toIndex - fromIndex + 1)
                .Where(c => c < row.Length && !HiddenColumns.Contains(c) && foldedColumns?.Contains(c) != true)
                .Select(c => CellOrMark(r, c, row[c], fromIndex))
                .ToList();

            // A row that only goes on with the merged cells above it has nothing of its own (FR-106); the header row stays.
            if (foldedColumns is not null && (rows.Count > 0 || !hasHeader) && IsOnlyMerged(cells))
            {
                continue;
            }

            rows.Add(cells);
        }

        return MarkdownText.Table(rows, hasHeader);
    }

    // The cells are all hidden by merged cells ("<" or "^") or empty, and at least one is hidden by a merged cell.
    private static bool IsOnlyMerged(IEnumerable<string> cells)
    {
        var merged = false;
        foreach (var cell in cells)
        {
            if (cell is MarkdownText.MergedLeft or MarkdownText.MergedUp)
            {
                merged = true;
            }
            else if (cell.Trim().Length > 0)
            {
                return false;
            }
        }

        return merged;
    }

    /// <summary>
    /// The columns of a table that no cell starts in (FR-106): in every row the cell is hidden by a merged cell or empty, and in some row
    /// it is
    /// hidden by a merged cell. A sheet laid out on a grid (Excel 方眼紙) merges narrow columns to make one wide cell; the columns that are
    /// only a
    /// part of a wide cell have nothing to write. An empty column, with no merged cell in it, stays.
    /// </summary>
    private HashSet<int> FoldedColumns(int firstRow, int lastRow, int fromIndex, int toIndex, bool skipEmptyRows)
    {
        var folded = new HashSet<int>();
        for (var c = fromIndex; c <= toIndex; c++)
        {
            if (HiddenColumns.Contains(c))
            {
                continue;
            }

            var cells = new List<string>();
            for (var r = firstRow; r <= lastRow && r < Rows.Length; r++)
            {
                if (HiddenRows.Contains(r) || (skipEmptyRows && !HasContent(r, fromIndex, toIndex)))
                {
                    continue;
                }

                cells.Add(c < Rows[r].Length ? CellOrMark(r, c, Rows[r][c], fromIndex) : string.Empty);
            }

            if (IsOnlyMerged(cells))
            {
                folded.Add(c);
            }
        }

        // Every column folded is no table: the sheet is left as it is.
        var shown = Enumerable.Range(fromIndex, toIndex - fromIndex + 1).Count(c => !HiddenColumns.Contains(c));
        return folded.Count < shown ? folded : [];
    }

    public string ToMarkdown() => ToMarkdown(0, Math.Max(0, ColumnCount - 1));

    // A cell hidden by a merged cell is "<" (first row of the range) or "^" (below). When a merged range begins left of
    // the columns that are shown (a sheet cut into parts), its first shown cell gets the value of the top-left cell.
    private string CellOrMark(int row, int column, string text, int firstShownColumn)
    {
        if (!HiddenByMerge.TryGetValue((row, column), out var mark))
        {
            return text;
        }

        if (mark.FirstRow && column == firstShownColumn && mark.OriginColumn < firstShownColumn)
        {
            return Rows[mark.OriginRow][mark.OriginColumn];
        }

        return mark.FirstRow ? MarkdownText.MergedLeft : MarkdownText.MergedUp;
    }
}

/// <summary>Reads the worksheets of an .xlsx file (research R2, R4).</summary>
public static partial class XlsxReader
{
    /// <summary>Default column width of Excel (8.43 characters = 64 pixels = 48 points).</summary>
    private const double DefaultColumnWidthPoints = 48;

    private const double MaxDigitWidthPixels = 7;

    /// <param name="path">The workbook.</param>
    /// <param name="includeHidden">Include hidden sheets (FR-010a).</param>
    // Whether the cells that are being read are written with the marks of bold and italic (set by Read; the reading of a file is on one
    // thread).
    [ThreadStatic]
    private static bool _marking;

    /// <param name="emphasis">Mark the parts of a text in bold or italic (FR-101); a cell all in bold (italic) is not marked.</param>
    /// <param name="pictures">Collects the pictures, which are then written with the mark of their file (FR-135); null: the pictures are
    /// not written.</param>
    public static IReadOnlyList<SheetContent> Read(string path, bool includeHidden, bool emphasis = false,
        PictureCollector? pictures = null)
    {
        _marking = emphasis;
        OoxmlPackage.EnsureOpens(path, DocumentKind.Xlsx);
        try
        {
            using var document = SpreadsheetDocument.Open(path, isEditable: false);
            var workbookPart = document.WorkbookPart ?? throw new InvalidDocumentException(Loc.T("The workbook has no main part."));
            var sheets = workbookPart.Workbook?.Sheets ?? throw new InvalidDocumentException(Loc.T("The workbook has no sheets."));

            var sharedStrings = ReadSharedStrings(workbookPart);
            var struckStyles = ReadStruckStyles(workbookPart);
            var borderedStyles = ReadBorderedStyles(workbookPart);
            var (filledStyles, boldStyles) = ReadHeaderStyles(workbookPart);
            var indentedStyles = ReadIndentedStyles(workbookPart);
            var spillingStyles = ReadSpillingStyles(workbookPart);
            var textDigitWidth = DigitWidthOf(workbookPart);
            var dateStyles = ReadDateStyles(workbookPart);
            var numberFormats = ReadNumberFormats(workbookPart, dateStyles);

            var digitWidth = pictures is { CutShapes: true } ? DigitWidthOf(workbookPart) : MaxDigitWidthPixels;
            var result = new List<SheetContent>();
            foreach (var sheet in sheets.Elements<Sheet>())
            {
                var hidden = sheet.State?.Value is { } state && state != SheetStateValues.Visible;
                if (hidden && !includeHidden)
                {
                    continue;
                }

                if (workbookPart.GetPartById(sheet.Id!.Value!) is not WorksheetPart worksheetPart)
                {
                    continue; // a chart sheet
                }

                result.Add(ReadSheet(sheet.Name?.Value ?? "Sheet", hidden, worksheetPart, sharedStrings,
                    dateStyles, numberFormats, struckStyles, borderedStyles, indentedStyles, filledStyles,
                    boldStyles, pictures, digitWidth, spillingStyles, textDigitWidth));
            }

            return result;
        }
        catch (Exception ex) when (ex is DocumentFormat.OpenXml.Packaging.OpenXmlPackageException
            or InvalidDataException or System.Xml.XmlException)
        {
            throw new InvalidDocumentException(Loc.T("The workbook could not be read."), ex);
        }
    }

    /// <summary>The names of the worksheets and whether each is hidden, in workbook order (chart sheets are skipped).</summary>
    public static IReadOnlyList<(string Name, bool Hidden)> ReadSheetNames(string path)
    {
        OoxmlPackage.EnsureOpens(path, DocumentKind.Xlsx);
        using var document = SpreadsheetDocument.Open(path, isEditable: false);
        var workbookPart = document.WorkbookPart ?? throw new InvalidDocumentException(Loc.T("The workbook has no main part."));
        return
        [
            .. (workbookPart.Workbook?.Sheets?.Elements<Sheet>() ?? [])
                .Where(s => workbookPart.GetPartById(s.Id!.Value!) is WorksheetPart)
                .Select(s => (s.Name?.Value ?? "Sheet", s.State?.Value is { } st && st != SheetStateValues.Visible)),
        ];
    }

    private static SheetContent ReadSheet(
        string name,
        bool hidden,
        WorksheetPart part,
        IReadOnlyList<SharedItem> sharedStrings,
        IReadOnlySet<uint> dateStyles,
        IReadOnlyDictionary<uint, string> numberFormats,
        IReadOnlySet<uint> struckStyles,
        IReadOnlySet<uint> borderedStyles,
        IReadOnlyDictionary<uint, int> indentedStyles,
        IReadOnlySet<uint> filledStyles,
        IReadOnlySet<uint> boldStyles,
        PictureCollector? pictures,
        double digitWidth,
        IReadOnlyDictionary<uint, double>? spillingStyles = null,
        double textDigitWidth = MaxDigitWidthPixels)
    {
        var worksheet = part.Worksheet ?? throw new InvalidDocumentException(Loc.T("The sheet '{0}' has no content.", name));
        var cells = new Dictionary<(int Row, int Column), string>();
        var spilling = new List<(int Row, int Column, string Text, double FontSize)>();
        var bordered = new HashSet<(int Row, int Column)>();
        var filled = new HashSet<(int Row, int Column)>();
        var bold = new HashSet<(int Row, int Column)>();
        var indents = new Dictionary<(int Row, int Column), int>();
        int minRow = int.MaxValue, maxRow = 0, minColumn = int.MaxValue, maxColumn = 0;

        void Extend(int row, int column)
        {
            minRow = Math.Min(minRow, row);
            maxRow = Math.Max(maxRow, row);
            minColumn = Math.Min(minColumn, column);
            maxColumn = Math.Max(maxColumn, column);
        }

        foreach (var cell in worksheet.Descendants<Cell>())
        {
            if (cell.CellReference?.Value is not { } reference)
            {
                continue;
            }

            var (column, row) = ExcelColumn.ParseReference(reference);
            var text = CellText(cell, sharedStrings, dateStyles, numberFormats, struckStyles);
            var hasFormat = cell.StyleIndex?.Value is > 0;
            if (text.Length == 0 && !hasFormat)
            {
                continue; // an empty cell without a format is not part of the used range
            }

            Extend(row, column);
            if (text.Length > 0)
            {
                cells[(row, column)] = text;
                if (cell.DataType?.Value is { } kind && (kind == CellValues.SharedString || kind == CellValues.InlineString
                    || kind == CellValues.String)
                    && spillingStyles is not null && spillingStyles.TryGetValue(cell.StyleIndex?.Value ?? 0, out var fontSize))
                {
                    spilling.Add((row, column, text, fontSize));
                }
            }

            if (cell.StyleIndex?.Value is { } styleIndex && borderedStyles.Contains(styleIndex))
            {
                bordered.Add((row, column));
            }

            if (cell.StyleIndex?.Value is { } formatIndex)
            {
                if (filledStyles.Contains(formatIndex))
                {
                    filled.Add((row, column));
                }

                if (boldStyles.Contains(formatIndex))
                {
                    bold.Add((row, column));
                }
            }

            if (text.Length > 0 && cell.StyleIndex?.Value is { } indentStyle && indentedStyles.TryGetValue(indentStyle, out var indent))
            {
                indents[(row, column)] = indent;
            }
        }

        // A cell with an outside link is written as a Markdown link (FR-070). A link inside the workbook has no address to write.
        foreach (var link in worksheet.Descendants<Hyperlink>())
        {
            if (link.Id?.Value is { } relationshipId && link.Reference?.Value is { } linkRange
                && part.HyperlinkRelationships.FirstOrDefault(h => h.Id == relationshipId)?.Uri is { } uri)
            {
                var ends = linkRange.Split(':');
                var (lc1, lr1) = ExcelColumn.ParseReference(ends[0]);
                var (lc2, lr2) = ends.Length == 2 ? ExcelColumn.ParseReference(ends[1]) : (lc1, lr1);
                var address = uri.OriginalString.Replace(" ", "%20", StringComparison.Ordinal).Replace(")",
                    "%29", StringComparison.Ordinal);
                for (var lr = lr1; lr <= lr2; lr++)
                {
                    for (var lc = lc1; lc <= lc2; lc++)
                    {
                        if (cells.TryGetValue((lr, lc), out var linkText) && linkText.Length > 0)
                        {
                            cells[(lr, lc)] = "[" + linkText.Replace("]", "\\]", StringComparison.Ordinal) + "](" + address + ")";
                        }
                    }
                }
            }
        }

        // A merged range extends the used range even if only its top-left cell holds a value.
        foreach (var merge in worksheet.Descendants<MergeCell>())
        {
            if (merge.Reference?.Value is { } range && range.Split(':') is { Length: 2 } ends)
            {
                var (c1, r1) = ExcelColumn.ParseReference(ends[0]);
                var (c2, r2) = ExcelColumn.ParseReference(ends[1]);
                if (cells.Keys.Any(k => k.Row >= r1 && k.Row <= r2 && k.Column >= c1 && k.Column <= c2))
                {
                    Extend(r1, c1);
                    Extend(r2, c2);
                }
            }
        }

        // A picture, a shape or a chart outside the cells is printed by Excel too: it extends the used range, so that the page image shows
        // it (a sheet whose cells are all empty stays empty).
        var (cellMinRow, cellMaxRow, cellMinColumn, cellMaxColumn) = (minRow, maxRow, minColumn, maxColumn);
        if (maxRow > 0)
        {
            foreach (var (row, column) in SpilledCells(worksheet, spilling, cells, textDigitWidth))
            {
                Extend(row, column);
            }

            foreach (var (fromRow, fromColumn, toRow, toColumn) in DrawingCells(part))
            {
                Extend(fromRow, fromColumn);
                Extend(toRow, toColumn);
            }
        }

        if (maxRow == 0)
        {
            return new SheetContent
            {
                Name = name,
                Hidden = hidden,
                Rows = [],
                ColumnWidthsPoints = [],
                Charts = VisibleCharts(part),
            };
        }

        // The cells under a merged range, except its top-left cell, inside the used range.
        var coveredByMerge = new Dictionary<(int Row, int Column), MergeMark>();
        foreach (var merge in worksheet.Descendants<MergeCell>())
        {
            if (merge.Reference?.Value is { } range && range.Split(':') is { Length: 2 } ends)
            {
                var (c1, r1) = ExcelColumn.ParseReference(ends[0]);
                var (c2, r2) = ExcelColumn.ParseReference(ends[1]);
                for (var r = Math.Max(r1, minRow); r <= Math.Min(r2, maxRow); r++)
                {
                    for (var c = Math.Max(c1, minColumn); c <= Math.Min(c2, maxColumn); c++)
                    {
                        if (r != r1 || c != c1)
                        {
                            coveredByMerge[(r - minRow, c - minColumn)] = new MergeMark(r == r1, r1 - minRow, c1 - minColumn);
                        }
                    }
                }
            }
        }

        // The first row is a header when an Excel table starts there with a header row.
        var hasHeaderRow = part.TableDefinitionParts.Any(tablePart =>
            tablePart.Table is { } definition
            && definition.HeaderRowCount?.Value != 0
            && definition.Reference?.Value?.Split(':') is { Length: 2 } corners
            && ExcelColumn.ParseReference(corners[0]).Row == cellMinRow);

        var columnWidths = ColumnWidths(worksheet, minColumn, maxColumn);
        var rowHeights = RowHeights(worksheet, minRow, maxRow);

        // The shapes are placed with the widths that the default font of the workbook gives (FR-136); the other uses keep the widths of
        // Calibri.
        var shapeColumnWidths = digitWidth == MaxDigitWidthPixels ? columnWidths
            : ColumnWidths(worksheet, minColumn, maxColumn, digitWidth);
        var (shapes, shapeMarks) = pictures is { CutShapes: true }
            ? ReadShapes(part, minRow, minColumn, shapeColumnWidths, rowHeights, pictures, digitWidth)
            : ([], []);

        var rows = new string[maxRow - minRow + 1][];
        for (var r = minRow; r <= maxRow; r++)
        {
            var row = new string[maxColumn - minColumn + 1];
            for (var c = minColumn; c <= maxColumn; c++)
            {
                row[c - minColumn] = cells.TryGetValue((r, c), out var value) ? value : string.Empty;
            }

            rows[r - minRow] = row;
        }

        return new SheetContent
        {
            Name = name,
            Hidden = hidden,
            FirstColumn = minColumn,
            LastColumn = maxColumn,
            FirstRow = minRow,
            LastRow = maxRow,
            Rows = rows,
            HiddenByMerge = coveredByMerge,
            Bordered = bordered.Select(b => (b.Row - minRow, b.Column - minColumn)).ToHashSet(),
            Filled = filled.Select(b => (b.Row - minRow, b.Column - minColumn)).ToHashSet(),
            Bold = bold.Select(b => (b.Row - minRow, b.Column - minColumn)).ToHashSet(),
            Indents = indents.ToDictionary(i => (i.Key.Row - minRow, i.Key.Column - minColumn), i => i.Value),
            Tables = ReadTables(part, minRow, maxRow, minColumn, maxColumn),
            Notes = ReadNotes(part, minRow, maxRow, minColumn, maxColumn),
            Pictures = [.. (pictures is { SavePictures: true } ? ReadPictures(part, minRow, maxRow, minColumn, maxColumn, pictures) : []),
                .. shapeMarks],
            Shapes = shapes,
            RowHeightsPoints = rowHeights,
            ShapeColumnWidthsPoints = shapeColumnWidths,
            Charts = VisibleCharts(part),
            HiddenRows = HiddenRowSet(worksheet, minRow, maxRow),
            HiddenColumns = HiddenColumnSet(worksheet, minColumn, maxColumn),
            HasHeaderRow = hasHeaderRow,
            CellArea = (minRow, maxRow, minColumn, maxColumn) == (cellMinRow, cellMaxRow, cellMinColumn, cellMaxColumn) ? null
                : (cellMinRow - minRow, cellMaxRow - minRow, cellMinColumn - minColumn, cellMaxColumn - minColumn),
            ColumnWidthsPoints = columnWidths,
        };
    }

    private const double EmuPerPoint = 12700;

    /// <summary>The height of a row that says nothing of its own, when the sheet does not say either (Calibri 11).</summary>
    private const double DefaultRowHeightPoints = 15;

    private static double[] RowHeights(Worksheet worksheet, int firstRow, int lastRow)
    {
        var defaultHeight = worksheet.SheetFormatProperties?.DefaultRowHeight?.Value is { } d and > 0 ? d : DefaultRowHeightPoints;
        var heights = Enumerable.Repeat(defaultHeight, lastRow - firstRow + 1).ToArray();
        foreach (var row in worksheet.Descendants<Row>())
        {
            if (row.RowIndex?.Value is not { } index || index < firstRow || index > lastRow)
            {
                continue;
            }

            heights[index - firstRow] = row.Hidden?.Value == true ? 0 : row.Height?.Value is { } height ? height : defaultHeight;
        }

        return heights;
    }

    /// <summary>
    /// The drawn shapes of the drawing of a sheet (FR-136): a group as one, a shape that is not a text box, a connector; half an inch or
    /// more on each
    /// side, with its top-left cell in the used range. A shape that has an absolute place (not fixed to a cell) is not read.
    /// </summary>
    private static (List<SheetShape> Shapes, List<SheetPicture> Marks) ReadShapes(
        WorksheetPart part, int minRow, int minColumn, double[] widths, double[] heights, PictureCollector pictures, double digitWidth)
    {
        var shapes = new List<SheetShape>();
        var marks = new List<SheetPicture>();
        if (part.DrawingsPart?.WorksheetDrawing is not { } drawing)
        {
            return (shapes, marks);
        }

        // From the top left of the used range to the given column (row), 0-based in the used range, and the offset in it (EMU).
        static double Along(double[] sizes, int index, long offset) =>
            sizes.Take(Math.Clamp(index, 0, sizes.Length)).Sum() + offset / EmuPerPoint;

        var found = new List<(int Row, int Column, double X, double Y, double Width, double Height, double Degrees, string? Description)>();
        foreach (var anchor in drawing.ChildElements)
        {
            var (from, to, extent) = anchor switch
            {
                Xdr.TwoCellAnchor two => (two.FromMarker, (Xdr.MarkerType?)two.ToMarker, (Xdr.Extent?)null),
                Xdr.OneCellAnchor one => (one.FromMarker, null, one.Extent),
                _ => ((Xdr.MarkerType?)null, (Xdr.MarkerType?)null, (Xdr.Extent?)null),
            };
            if (from is null)
            {
                continue;
            }

            var element = anchor.ChildElements.FirstOrDefault(e => e is Xdr.Shape or Xdr.GroupShape or Xdr.ConnectionShape);
            var (description, rotation) = element switch
            {
                Xdr.Shape shape => (shape.NonVisualShapeProperties?.NonVisualDrawingProperties?.Description?.Value,
                    shape.ShapeProperties?.Transform2D?.Rotation?.Value),
                Xdr.GroupShape group => (group.NonVisualGroupShapeProperties?.NonVisualDrawingProperties?.Description?.Value,
                    group.GroupShapeProperties?.TransformGroup?.Rotation?.Value),
                Xdr.ConnectionShape connector => (
                    connector.NonVisualConnectionShapeProperties?.NonVisualDrawingProperties?.Description?.Value,
                    connector.ShapeProperties?.Transform2D?.Rotation?.Value),
                _ => ((string?)null, (int?)null),
            };
            // A text box is text, not a drawing.
            if (element is null || HiddenObjects.IsHidden(element) || (element is Xdr.Shape textBox
                && textBox.NonVisualShapeProperties?.NonVisualShapeDrawingProperties?.TextBox?.Value == true))
            {
                continue;
            }

            var column = (int.TryParse(from.ColumnId?.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var c) ? c : 0)
                + 1 - minColumn;
            var row = (int.TryParse(from.RowId?.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var r) ? r : 0) + 1 - minRow;
            if (column < 0 || row < 0 || column >= widths.Length || row >= heights.Length)
            {
                continue; // outside the used range, which is what is printed
            }

            static long Offset(string? text) => long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? value : 0;
            var x = Along(widths, column, Offset(from.ColumnOffset?.Text));
            var y = Along(heights, row, Offset(from.RowOffset?.Text));
            double width, height;
            if (to is not null)
            {
                var toColumn = (int.TryParse(to.ColumnId?.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tc) ? tc : 0)
                    + 1 - minColumn;
                var toRow = (int.TryParse(to.RowId?.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tr) ? tr : 0)
                    + 1 - minRow;
                // A drawing can extend beyond the cells with values or formats. Include those cells' actual dimensions too.
                var endWidths = toColumn > widths.Length && toColumn + minColumn <= 16385
                    ? ColumnWidths(part.Worksheet!, minColumn, minColumn + toColumn - 1, digitWidth) : widths;
                var endHeights = toRow > heights.Length && toRow + minRow <= 1048577
                    ? RowHeights(part.Worksheet!, minRow, minRow + toRow - 1) : heights;
                width = Along(endWidths, toColumn, Offset(to.ColumnOffset?.Text)) - x;
                height = Along(endHeights, toRow, Offset(to.RowOffset?.Text)) - y;
            }
            else
            {
                width = (extent?.Cx?.Value ?? 0) / EmuPerPoint;
                height = (extent?.Cy?.Value ?? 0) / EmuPerPoint;
            }

            found.Add((row, column, x, y, width, height, (rotation ?? 0) / 60000.0, description));
        }

        // The box that holds a shape after it is turned (as on a slide): shapes are near one another, and are cut out together, by what is
        // drawn.
        var turned = found.Select(f =>
        {
            var radians = f.Degrees * Math.PI / 180;
            var w = Math.Abs(f.Width * Math.Cos(radians)) + Math.Abs(f.Height * Math.Sin(radians));
            var h = Math.Abs(f.Width * Math.Sin(radians)) + Math.Abs(f.Height * Math.Cos(radians));
            return new SheetShapePart(f.Row, f.Column, f.X + (f.Width - w) / 2, f.Y + (f.Height - h) / 2, w, h);
        }).ToList();

        // "Group nearby shapes": the shapes that are together (ShapeGrouping, as on a slide) are one picture, with a small arrow or line
        // between them.
        // Alone, a shape is cut out when it is half an inch or more on each side.
        var groups = pictures.GroupShapes
            ? ShapeGrouping.Groups([.. turned.Select(t => (t.Y, t.Y + t.Height))], pictures.GroupGapPoints)
            : [.. Enumerable.Range(0, found.Count).Select(i => new List<int> { i })];
        foreach (var group in groups)
        {
            var description = group.Select(i => found[i].Description).FirstOrDefault(d => !string.IsNullOrWhiteSpace(d));
            if (group.Count == 1)
            {
                var alone = found[group[0]];
                if (alone.Width < PictureCollector.MinShapeSidePoints || alone.Height < PictureCollector.MinShapeSidePoints)
                {
                    continue; // a small arrow or line
                }

                var one = pictures.AddShape(null);
                shapes.Add(new SheetShape(PictureCollector.NumberOf(one), alone.Row, alone.Column,
                    alone.X, alone.Y, alone.Width, alone.Height, alone.Degrees, Description: description));
                marks.Add(new SheetPicture(alone.Row, alone.Column, PictureCollector.Markdown(description, one)));
                continue;
            }

            var parts = group.Select(i => turned[i]).ToList();
            var left = parts.Min(m => m.X);
            var top = parts.Min(m => m.Y);
            var width = parts.Max(m => m.X + m.Width) - left;
            var height = parts.Max(m => m.Y + m.Height) - top;
            if (width < PictureCollector.MinShapeSidePoints || height < PictureCollector.MinShapeSidePoints)
            {
                continue; // small arrows or lines
            }

            // Its cell is that of the top one (the page it is printed on), of the left one across.
            var row = parts.Min(m => m.Row);
            var column = parts.Min(m => m.Column);
            var mark = pictures.AddShape(null);
            shapes.Add(new SheetShape(PictureCollector.NumberOf(mark), row, column, left, top, width, height, 0, parts, description));
            marks.Add(new SheetPicture(row, column, PictureCollector.Markdown(description, mark)));
        }

        return (shapes, marks);
    }

    /// <summary>
    /// The pictures of the drawing of a sheet (FR-135), in the order of their cells: a picture of a group too, not the picture of a chart
    /// or the
    /// fill of a shape. The cell is the one that the top-left corner is fixed to (the top-left cell for an absolute place), kept inside the
    /// used range.
    /// </summary>
    /// <summary>
    /// The last cell (1-based) that the text of each cell spills into on its right: Excel shows a text that is wider than its cell over
    /// the empty cells beside it, and prints it so. The width of the text is worked out from its characters: a text about as wide as its
    /// cell is taken to fit, and one that spills is given a little more room than it seems to need, so that it is not cut.
    /// </summary>
    private static IEnumerable<(int Row, int Column)> SpilledCells(Worksheet worksheet,
        List<(int Row, int Column, string Text, double FontSize)> spilling, Dictionary<(int Row, int Column), string> cells, double digitWidth)
    {
        const int MostColumns = 256;
        if (spilling.Count == 0)
        {
            yield break;
        }

        var hiddenRows = worksheet.Descendants<Row>().Where(r => r.Hidden?.Value == true && r.RowIndex?.Value is not null)
            .Select(r => (int)r.RowIndex!.Value).ToHashSet();
        var merged = new List<(int Row1, int Column1, int Row2, int Column2)>();
        foreach (var merge in worksheet.Descendants<MergeCell>())
        {
            if (merge.Reference?.Value is { } range && range.Split(':') is { Length: 2 } ends)
            {
                var (c1, r1) = ExcelColumn.ParseReference(ends[0]);
                var (c2, r2) = ExcelColumn.ParseReference(ends[1]);
                merged.Add((r1, c1, r2, c2));
            }
        }

        bool InMerge(int row, int column) => merged.Any(m => row >= m.Row1 && row <= m.Row2 && column >= m.Column1 && column <= m.Column2);
        // The width of a character in ems: a full-width one is as wide as the size of the font, the others are about half of it.
        static double Em(char ch) => (ch >= 0x2E80 && ch < 0xFF61) || ch >= 0xFFE0 || (ch >= 0x1100 && ch < 0x1200) ? 1.0
            : ch is 'i' or 'l' or 'j' or 'I' or '.' or ',' or ':' or ';' or '\'' or '|' or '!' or ' ' ? 0.25
            : ch is 'f' or 'r' or 't' or '-' or '(' or ')' or '[' or ']' ? 0.35
            : char.IsUpper(ch) || char.IsDigit(ch) || ch is 'm' or 'w' ? 0.6 : 0.5;

        foreach (var (row, column, text, fontSize) in spilling)
        {
            if (hiddenRows.Contains(row) || InMerge(row, column))
            {
                continue;
            }

            // The marks of the struck, bold and italic parts are not shown.
            var shown = text.Replace("~~", string.Empty, StringComparison.Ordinal).Replace("**", string.Empty, StringComparison.Ordinal);
            var width = shown.Where(ch => ch is not ('\r' or '\n')).Sum(Em) * fontSize;
            var widths = ColumnWidths(worksheet, column, Math.Min(16384, column + MostColumns), digitWidth);
            if (width * 0.9 <= widths[0])
            {
                continue; // about as wide as its cell: it may well fit
            }

            var needed = width * 1.1;
            var room = widths[0];
            var last = column;
            while (room < needed && last + 1 - column < widths.Length
                && !cells.ContainsKey((row, last + 1)) && !InMerge(row, last + 1))
            {
                last++;
                room += widths[last - column];
            }

            if (last > column)
            {
                yield return (row, last);
            }
        }
    }

    /// <summary>
    /// The size of the font of the cell formats whose text spills into the empty cells on its right when it is too wide: aligned to the
    /// left (or by its kind), not wrapped, not shrunk to fit.
    /// </summary>
    private static IReadOnlyDictionary<uint, double> ReadSpillingStyles(WorkbookPart workbookPart)
    {
        var result = new Dictionary<uint, double>();
        var stylesheet = workbookPart.WorkbookStylesPart?.Stylesheet;
        var fonts = stylesheet?.Fonts?.Elements<Font>().ToList() ?? [];
        double SizeOf(uint fontId) => fontId < fonts.Count && fonts[(int)fontId].FontSize?.Val?.Value is { } size and > 0 ? size : 11;
        var formats = stylesheet?.CellFormats?.Elements<CellFormat>().ToList() ?? [];
        if (formats.Count == 0)
        {
            result[0] = SizeOf(0);
        }

        for (var i = 0; i < formats.Count; i++)
        {
            var alignment = formats[i].Alignment;
            var horizontal = alignment?.Horizontal?.Value;
            if ((horizontal is null || horizontal == HorizontalAlignmentValues.General || horizontal == HorizontalAlignmentValues.Left)
                && alignment?.WrapText?.Value != true && alignment?.ShrinkToFit?.Value != true)
            {
                result[(uint)i] = SizeOf(formats[i].FontId?.Value ?? 0);
            }
        }

        return result;
    }

    /// <summary>
    /// The cells (1-based, first and last) that the printed objects of the drawing of a sheet lie on: those anchored to two cells, and
    /// the top-left cell of those anchored to one. A hidden object and one that is not printed with the sheet are left out.
    /// </summary>
    private static IEnumerable<(int FromRow, int FromColumn, int ToRow, int ToColumn)> DrawingCells(WorksheetPart part)
    {
        if (part.DrawingsPart is not { WorksheetDrawing: { } drawing })
        {
            yield break;
        }

        static int Number(DocumentFormat.OpenXml.OpenXmlElement? element) =>
            int.TryParse(element?.InnerText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? Math.Max(0, value) : 0;

        foreach (var anchor in drawing.ChildElements)
        {
            var from = anchor switch
            {
                Xdr.TwoCellAnchor two => two.FromMarker,
                Xdr.OneCellAnchor one => one.FromMarker,
                _ => null,
            };
            var shown = anchor.ChildElements.Any(e => e.LocalName is "sp" or "pic" or "grpSp" or "graphicFrame" or "cxnSp"
                && !HiddenObjects.IsHidden(e));
            var printed = anchor.ChildElements.FirstOrDefault(e => e.LocalName == "clientData")?.GetAttributes()
                .FirstOrDefault(a => a.LocalName == "fPrintsWithSheet").Value is not ("0" or "false");
            if (from is null || !shown || !printed || HiddenObjects.IsHidden(anchor))
            {
                continue;
            }

            // The marker counts from 0; the rows and columns of the sheet from 1.
            int fromRow = Number(from.RowId) + 1, fromColumn = Number(from.ColumnId) + 1;
            int toRow = fromRow, toColumn = fromColumn;
            if (anchor is Xdr.TwoCellAnchor { ToMarker: { } to })
            {
                // The object ends in the cell of the marker, or at its left (top) edge when the offset is 0.
                toRow = Math.Max(fromRow, Number(to.RowId) + (Number(to.RowOffset) > 0 ? 1 : 0));
                toColumn = Math.Max(fromColumn, Number(to.ColumnId) + (Number(to.ColumnOffset) > 0 ? 1 : 0));
            }

            yield return (fromRow, fromColumn, Math.Min(toRow, 1048576), Math.Min(toColumn, 16384));
        }
    }

    private static List<SheetPicture> ReadPictures(WorksheetPart part, int minRow, int maxRow, int minColumn,
        int maxColumn, PictureCollector pictures)
    {
        var result = new List<SheetPicture>();
        if (part.DrawingsPart is not { WorksheetDrawing: { } drawing } drawingsPart)
        {
            return result;
        }

        foreach (var anchor in drawing.ChildElements)
        {
            var from = anchor switch
            {
                Xdr.TwoCellAnchor two => two.FromMarker,
                Xdr.OneCellAnchor one => one.FromMarker,
                _ => null,
            };
            // The marker counts from 0; the rows and columns of the sheet from 1.
            var row = (int.TryParse(from?.RowId?.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var r) ? r : 0) + 1;
            var column = (int.TryParse(from?.ColumnId?.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var c) ? c : 0) + 1;
            foreach (var picture in anchor.Descendants<Xdr.Picture>().Where(p => !HiddenObjects.IsHiddenOrInHidden(p)))
            {
                var properties = picture.NonVisualPictureProperties?.NonVisualDrawingProperties;
                var mark = pictures.Add(drawingsPart, picture.BlipFill?.Blip?.Embed?.Value, properties?.Name?.Value);
                // The width of the picture in the sheet: the extent of its shape, or of its anchor when it has none.
                var extent = picture.ShapeProperties?.Transform2D?.Extents?.Cx?.Value ?? (anchor as Xdr.OneCellAnchor)?.Extent?.Cx?.Value;
                if (PictureCollector.Markdown(properties?.Description?.Value, mark,
                    PictureCollector.PixelsOfEmu(extent)) is { Length: > 0 } markdown)
                {
                    // The row is kept as it is (a picture above the used range comes first); the column is that of a part of the sheet.
                    result.Add(new SheetPicture(row - minRow, Math.Clamp(column, minColumn, maxColumn) - minColumn, markdown));
                }
            }
        }

        return [.. result.Select((p, i) => (p, i)).OrderBy(x => x.p.Row).ThenBy(x => x.p.Column).ThenBy(x => x.i).Select(x => x.p)];
    }

    private static double[] ColumnWidths(Worksheet worksheet, int firstColumn, int lastColumn, double digitWidth = MaxDigitWidthPixels)
    {
        // The standard width is 8 digits and their padding: 64 pixels for Calibri 11, 72 for a Japanese font of 11 points.
        var defaultWidth = worksheet.SheetFormatProperties?.DefaultColumnWidth?.Value is { } d
            ? CharactersToPoints(d, digitWidth)
            : digitWidth == MaxDigitWidthPixels ? DefaultColumnWidthPoints : (8 * digitWidth + 8) * 0.75;

        var widths = Enumerable.Repeat(defaultWidth, lastColumn - firstColumn + 1).ToArray();
        foreach (var column in worksheet.Descendants<Column>())
        {
            var min = (int)(column.Min?.Value ?? 0);
            var max = (int)(column.Max?.Value ?? 0);
            if (min == 0 || max == 0)
            {
                continue;
            }

            var points = column.Hidden?.Value == true
                ? 0
                : column.Width?.Value is { } w ? CharactersToPoints(w, digitWidth) : defaultWidth;
            for (var c = Math.Max(min, firstColumn); c <= Math.Min(max, lastColumn); c++)
            {
                widths[c - firstColumn] = points;
            }
        }

        return widths;
    }

    private static List<SheetTable> ReadTables(WorksheetPart part, int minRow, int maxRow, int minColumn, int maxColumn)
    {
        var result = new List<SheetTable>();
        foreach (var tablePart in part.TableDefinitionParts)
        {
            if (tablePart.Table is not { } definition || definition.Reference?.Value?.Split(':') is not { Length: 2 } corners)
            {
                continue;
            }

            var (c1, r1) = ExcelColumn.ParseReference(corners[0]);
            var (c2, r2) = ExcelColumn.ParseReference(corners[1]);
            var firstRow = Math.Max(r1, minRow);
            var lastRow = Math.Min(r2, maxRow);
            var firstColumn = Math.Max(c1, minColumn);
            var lastColumn = Math.Min(c2, maxColumn);
            if (firstRow > lastRow || firstColumn > lastColumn)
            {
                continue;
            }

            var name = definition.DisplayName?.Value ?? definition.Name?.Value ?? "Table";
            result.Add(new SheetTable(name, firstRow - minRow, lastRow - minRow, firstColumn - minColumn,
                lastColumn - minColumn, definition.HeaderRowCount?.Value != 0 && r1 >= minRow));
        }

        return result;
    }

    private static List<SheetNote> ReadNotes(WorksheetPart part, int minRow, int maxRow, int minColumn, int maxColumn)
    {
        var result = new List<SheetNote>();
        foreach (var comment in part.WorksheetCommentsPart?.Comments?.CommentList?.Elements<Comment>() ?? [])
        {
            if (comment.Reference?.Value is not { } reference)
            {
                continue;
            }

            var (column, row) = ExcelColumn.ParseReference(reference);
            var text = string.Concat(comment.Descendants<Text>().Select(t => t.Text)).Trim();
            if (text.Length > 0 && row >= minRow && row <= maxRow && column >= minColumn && column <= maxColumn)
            {
                result.Add(new SheetNote(row - minRow, column - minColumn, text));
            }
        }

        return result.OrderBy(n => n.Row).ThenBy(n => n.Column).ToList();
    }

    /// <summary>The charts of the sheet, except the ones that are hidden (a hidden graphic frame).</summary>
    private static List<ChartInfo> VisibleCharts(WorksheetPart part)
    {
        if (part.DrawingsPart is not { } drawings)
        {
            return [];
        }

        var hidden = HiddenObjects.HiddenChartIds(drawings.WorksheetDrawing);
        return [.. drawings.ChartParts.Where(c => !hidden.Contains(drawings.GetIdOfPart(c))).Select(ChartReader.Read).OfType<ChartInfo>()];
    }

    private static HashSet<int> HiddenRowSet(Worksheet worksheet, int firstRow, int lastRow)
    {
        var result = new HashSet<int>();
        foreach (var row in worksheet.Descendants<Row>())
        {
            if (row.Hidden?.Value == true && row.RowIndex?.Value is { } index && index >= firstRow && index <= lastRow)
            {
                result.Add((int)index - firstRow);
            }
        }

        return result;
    }

    private static HashSet<int> HiddenColumnSet(Worksheet worksheet, int firstColumn, int lastColumn)
    {
        var result = new HashSet<int>();
        foreach (var column in worksheet.Descendants<Column>())
        {
            if (column.Hidden?.Value != true || column.Min is null || column.Max is null)
            {
                continue;
            }

            for (var c = Math.Max((int)column.Min.Value, firstColumn); c <= Math.Min((int)column.Max.Value, lastColumn); c++)
            {
                result.Add(c - firstColumn);
            }
        }

        return result;
    }

    /// <summary>Excel's width (in characters of the default font) to points. 7 pixels per character, 0.75 points per pixel.</summary>
    private static double CharactersToPoints(double characters, double digitWidth = MaxDigitWidthPixels)
    {
        var pixels = Math.Truncate(((256 * characters) + Math.Truncate(128 / digitWidth)) / 256 * digitWidth);
        return pixels * 0.75;
    }

    /// <summary>
    /// The width in pixels of a digit of the default font of the workbook (the first font of the styles), which the widths of the columns
    /// count in:
    /// 7 for Calibri 11, 8 for a Japanese Gothic or Mincho font of 11 points (游ゴシック, ＭＳ Ｐゴシック, メイリオ), in proportion to the size.
    /// </summary>
    internal static double DigitWidthOf(WorkbookPart workbookPart)
    {
        var font = workbookPart.WorkbookStylesPart?.Stylesheet?.Fonts?.Elements<Font>().FirstOrDefault();
        var name = font?.FontName?.Val?.Value ?? string.Empty;
        var size = font?.FontSize?.Val?.Value is { } s and > 0 ? s : 11;
        var japanese = name.Any(ch => ch > 0x2E80) || name.Contains("Gothic", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Mincho", StringComparison.OrdinalIgnoreCase) || name.Contains("Meiryo", StringComparison.OrdinalIgnoreCase);
        return Math.Max(1, Math.Round((japanese ? 8 : MaxDigitWidthPixels) * size / 11));
    }

    // The text of a cell; a cell whose font has a strikethrough is written between ~~ (FR-092).
    private static string CellText(Cell cell, IReadOnlyList<SharedItem> sharedStrings, IReadOnlySet<uint> dateStyles,
        IReadOnlyDictionary<uint, string> numberFormats, IReadOnlySet<uint> struckStyles)
    {
        var struck = cell.StyleIndex?.Value is { } style && struckStyles.Contains(style);
        if (cell.DataType?.Value == CellValues.SharedString && cell.CellValue?.Text is { } raw
            && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index)
                && index >= 0 && index < sharedStrings.Count)
        {
            // The parts of the text that have a font of their own take it (and that font has a strikethrough or not); the others have the
            // font of the cell.
            return sharedStrings[index].Text(struck, _marking);
        }

        var text = CellTextOf(cell, dateStyles, numberFormats);
        return struck && text.Length > 0 ? Strikethrough.Wrap(text) : text;
    }

    private static string CellTextOf(Cell cell, IReadOnlySet<uint> dateStyles, IReadOnlyDictionary<uint, string> numberFormats)
    {
        var raw = cell.CellValue?.Text;
        var type = cell.DataType?.Value;

        if (type == CellValues.InlineString)
        {
            // The parts of a rich text in bold or italic are marked (FR-101).
            return _marking && cell.InlineString is { } inline && inline.Elements<Run>().Any() ? ItemOf(inline).Text(false, marking: true)
                : InlineText(cell.InlineString);
        }

        if (raw is null)
        {
            return string.Empty;
        }

        if (type == CellValues.SharedString)
        {
            return string.Empty; // read by CellText
        }

        if (type == CellValues.Boolean)
        {
            return raw == "1" ? "TRUE" : "FALSE";
        }

        if (type == CellValues.String || type == CellValues.Error)
        {
            return raw;
        }

        if (cell.StyleIndex?.Value is { } style && dateStyles.Contains(style)
            && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial))
        {
            return FormatDate(serial) ?? raw;
        }

        // A number is written as the cell shows it: digits after the point, a thousands separator, a percent, a currency (FR-070).
        if (cell.StyleIndex?.Value is { } numberStyle && numberFormats.TryGetValue(numberStyle, out var code)
            && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            return XlsxNumberFormat.Format(number, code) ?? Rounded(raw);
        }

        return Rounded(raw);
    }

    /// <summary>
    /// A number as the file stores it has up to 17 digits, with the error of the calculation (<c>1.1068500000000001</c>); Excel keeps 15
    /// (FR-107). A number with more than 15 significant digits is written with 15; an integer, and a number that has fewer digits, stay as
    /// they are.
    /// </summary>
    internal static string Rounded(string raw)
    {
        var digits = raw.TakeWhile(c => c != 'E' && c != 'e').Count(char.IsAsciiDigit);
        if (digits <= 15 || !raw.Contains('.', StringComparison.Ordinal)
            || !double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            return raw;
        }

        var text = number.ToString("G15", CultureInfo.InvariantCulture);
        return text.Contains('E', StringComparison.Ordinal) && !raw.Contains('E', StringComparison.OrdinalIgnoreCase) ? raw : text;
    }

    private static string? FormatDate(double serial)
    {
        try
        {
            var value = DateTime.FromOADate(serial);
            if (serial < 1)
            {
                return value.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            }

            return serial % 1 == 0
                ? value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }
        catch (ArgumentException)
        {
            return null; // not a valid date serial
        }
    }

    private static string InlineText(InlineString? inline) =>
        inline is null ? string.Empty : string.Concat(inline.Descendants<Text>().Select(t => t.Text));

    /// <summary>The text of a shared string or of an inline string, with its parts when it is rich text (a part has its font:
    /// strikethrough, bold, italic).</summary>
    private static SharedItem ItemOf(DocumentFormat.OpenXml.OpenXmlElement item)
    {
        var runs = new List<(string Text, bool? Struck, bool Bold, bool Italic)>();
        var plain = new StringBuilder();
        foreach (var child in item.ChildElements)
        {
            switch (child)
            {
                case Run run:
                    var part = string.Concat(run.Elements<Text>().Select(t => t.Text));
                    plain.Append(part);

                    // A run with a font of its own has that font whole: it says by itself whether it has a strikethrough. One without has
                    // the font of the cell.
                    bool? struck = run.RunProperties is null
                        ? null
                        : run.RunProperties.Elements<Strike>().FirstOrDefault() is { } strike && (strike.Val is null || strike.Val.Value);
                    var bold = run.RunProperties?.Elements<Bold>().FirstOrDefault() is { } b && (b.Val is null || b.Val.Value);
                    var italic = run.RunProperties?.Elements<Italic>().FirstOrDefault() is { } i && (i.Val is null || i.Val.Value);
                    runs.Add((part, struck, bold, italic));
                    break;
                case Text text:
                    plain.Append(text.Text);
                    break;
            }
        }

        return new SharedItem(plain.ToString(), runs.Count > 0 ? runs : null);
    }

    private static IReadOnlyList<SharedItem> ReadSharedStrings(WorkbookPart workbookPart)
    {
        var table = workbookPart.SharedStringTablePart?.SharedStringTable;
        if (table is null)
        {
            return [];
        }

        var strings = new List<SharedItem>();
        foreach (var item in table.Elements<SharedStringItem>())
        {
            strings.Add(ItemOf(item));
        }

        return strings;
    }

    /// <summary>Style indexes (positions in cellXfs) whose font has a strikethrough.</summary>
    private static IReadOnlySet<uint> ReadStruckStyles(WorkbookPart workbookPart)
    {
        var result = new HashSet<uint>();
        var stylesheet = workbookPart.WorkbookStylesPart?.Stylesheet;
        if (stylesheet?.CellFormats is not { } formats || stylesheet.Fonts is not { } fonts)
        {
            return result;
        }

        var fontList = fonts.Elements<Font>().ToList();
        uint index = 0;
        foreach (var format in formats.Elements<CellFormat>())
        {
            var fontId = format.FontId?.Value ?? 0;
            if (fontId < fontList.Count && fontList[(int)fontId].Elements<Strike>().FirstOrDefault() is { } strike
                && (strike.Val is null || strike.Val.Value))
            {
                result.Add(index);
            }

            index++;
        }

        return result;
    }

    /// <summary>Style indexes (positions in cellXfs) whose alignment indents the text, with the indent (a number of steps).</summary>
    private static IReadOnlyDictionary<uint, int> ReadIndentedStyles(WorkbookPart workbookPart)
    {
        var result = new Dictionary<uint, int>();
        uint index = 0;
        foreach (var format in workbookPart.WorkbookStylesPart?.Stylesheet?.CellFormats?.Elements<CellFormat>() ?? [])
        {
            if (format.Alignment?.Indent?.Value is { } indent and > 0)
            {
                result[index] = (int)Math.Min(indent, 15u);
            }

            index++;
        }

        return result;
    }

    /// <summary>Style indexes (positions in cellXfs) whose border has a line on at least one of the four sides (FR-122).</summary>
    private static IReadOnlySet<uint> ReadBorderedStyles(WorkbookPart workbookPart)
    {
        var result = new HashSet<uint>();
        var stylesheet = workbookPart.WorkbookStylesPart?.Stylesheet;
        if (stylesheet?.CellFormats is not { } formats || stylesheet.Borders is not { } borders)
        {
            return result;
        }

        static bool Has(BorderPropertiesType? side) => side?.Style?.Value is { } style && style != BorderStyleValues.None;

        var hasLine = borders.Elements<Border>()
            .Select(b => Has(b.LeftBorder) || Has(b.RightBorder) || Has(b.TopBorder) || Has(b.BottomBorder))
            .ToList();
        uint index = 0;
        foreach (var format in formats.Elements<CellFormat>())
        {
            var borderId = format.BorderId?.Value ?? 0;
            if (borderId < hasLine.Count && hasLine[(int)borderId])
            {
                result.Add(index);
            }

            index++;
        }

        return result;
    }

    /// <summary>
    /// Style indexes (positions in cellXfs) that fill the cell with a colour other than white, and those that write it in bold (FR-132):
    /// the
    /// two formats that tell the header row of a table from its other rows.
    /// </summary>
    private static (IReadOnlySet<uint> Filled, IReadOnlySet<uint> Bold) ReadHeaderStyles(WorkbookPart workbookPart)
    {
        var filled = new HashSet<uint>();
        var bold = new HashSet<uint>();
        var stylesheet = workbookPart.WorkbookStylesPart?.Stylesheet;
        if (stylesheet?.CellFormats is not { } formats)
        {
            return (filled, bold);
        }

        // White (written as a colour, or the first colour of the theme without a tint) looks like no fill.
        static bool IsWhite(ColorType? color) =>
            color is null
            || color.Rgb?.Value is { } rgb && rgb.EndsWith("FFFFFF", StringComparison.OrdinalIgnoreCase)
            || (color.Theme?.Value == 0 && (color.Tint?.Value ?? 0) >= 0)
            || color.Indexed?.Value is 1 or 9 or 64 or 65;

        var hasColour = (stylesheet.Fills?.Elements<Fill>() ?? [])
            .Select(f => f.PatternFill is { } pattern
                && pattern.PatternType?.Value is { } type && type != PatternValues.None && type != PatternValues.Gray125
                && !IsWhite(pattern.ForegroundColor))
            .ToList();
        var isBold = (stylesheet.Fonts?.Elements<Font>() ?? [])
            .Select(f => f.Bold is { } b && (b.Val?.Value ?? true))
            .ToList();
        uint index = 0;
        foreach (var format in formats.Elements<CellFormat>())
        {
            var fillId = format.FillId?.Value ?? 0;
            if (fillId < hasColour.Count && hasColour[(int)fillId])
            {
                filled.Add(index);
            }

            var fontId = format.FontId?.Value ?? 0;
            if (fontId < isBold.Count && isBold[(int)fontId])
            {
                bold.Add(index);
            }

            index++;
        }

        return (filled, bold);
    }

    /// <summary>Style indexes (positions in cellXfs) whose number format shows a date or a time.</summary>
    private static IReadOnlySet<uint> ReadDateStyles(WorkbookPart workbookPart)
    {
        var result = new HashSet<uint>();
        var stylesheet = workbookPart.WorkbookStylesPart?.Stylesheet;
        var formats = stylesheet?.CellFormats;
        if (formats is null)
        {
            return result;
        }

        var custom = (stylesheet!.NumberingFormats?.Elements<NumberingFormat>() ?? [])
            .Where(f => f.NumberFormatId is not null && f.FormatCode?.Value is not null)
            .ToDictionary(f => f.NumberFormatId!.Value, f => f.FormatCode!.Value!);

        uint index = 0;
        foreach (var format in formats.Elements<CellFormat>())
        {
            var id = format.NumberFormatId?.Value ?? 0;
            var isDate = custom.TryGetValue(id, out var code) ? LooksLikeDateFormat(code) : IsBuiltInDateFormat(id);
            if (isDate)
            {
                result.Add(index);
            }

            index++;
        }

        return result;
    }

    /// <summary>Style indexes whose number format is a plain number (not General, not a date), with the format code.</summary>
    private static IReadOnlyDictionary<uint, string> ReadNumberFormats(WorkbookPart workbookPart, IReadOnlySet<uint> dateStyles)
    {
        var result = new Dictionary<uint, string>();
        var stylesheet = workbookPart.WorkbookStylesPart?.Stylesheet;
        if (stylesheet?.CellFormats is not { } formats)
        {
            return result;
        }

        var custom = (stylesheet.NumberingFormats?.Elements<NumberingFormat>() ?? [])
            .Where(f => f.NumberFormatId is not null && f.FormatCode?.Value is not null)
            .ToDictionary(f => f.NumberFormatId!.Value, f => f.FormatCode!.Value!);

        uint index = 0;
        foreach (var format in formats.Elements<CellFormat>())
        {
            var id = format.NumberFormatId?.Value ?? 0;
            var code = custom.TryGetValue(id, out var own) ? own : XlsxNumberFormat.BuiltInCode(id);
            if (code is not null && !XlsxNumberFormat.IsGeneral(code) && !dateStyles.Contains(index))
            {
                result[index] = code;
            }

            index++;
        }

        return result;
    }

    private static bool IsBuiltInDateFormat(uint id) =>
        id is (>= 14 and <= 22) or (>= 27 and <= 36) or (>= 45 and <= 47) or (>= 50 and <= 58);

    private static bool LooksLikeDateFormat(string code)
    {
        // Remove quoted text and bracketed parts such as [Red] or [$-409]; what is left decides.
        var stripped = QuotedOrBracketed().Replace(code, string.Empty);
        return stripped.IndexOfAny(['y', 'Y', 'm', 'M', 'd', 'D', 'h', 'H', 's', 'S']) >= 0;
    }

    [GeneratedRegex("\"[^\"]*\"|\\[[^\\]]*\\]|\\\\.")]
    private static partial Regex QuotedOrBracketed();
}
