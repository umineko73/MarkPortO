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

namespace MarkPortO.Core.Markdown;

/// <summary>
/// The tables that MarkPortO built (<see cref="MarkdownText.Table"/>) written as plain pipe tables or as HTML tables (FR-160). It works on
/// the saved text of a block, where a cell hidden by a merged cell is the mark <see cref="MarkdownText.MergedLeft"/> or
/// <see cref="MarkdownText.MergedUp"/>: the text is never searched for the characters <c>&lt;</c> and <c>^</c>, so a cell that really is
/// "&lt;" (written <c>\&lt;</c>) is not taken for a mark. Only a run of lines that has the form of a table of MarkPortO is changed: a header
/// row, the separator row <c>|---|</c>, and rows of the same width.
/// </summary>
internal static partial class TableText
{
    // The separator row that MarkdownText.Table writes.
    [GeneratedRegex(@"^\|(---\|)+$")]
    private static partial Regex SeparatorRow();

    // A pipe that is not escaped. A cell is written as " text |": a pipe of the text is \|, and the pipe after a cell has a space before it.
    [GeneratedRegex(@"(?<!\\)\|")]
    private static partial Regex Pipe();

    /// <summary>
    /// <paramref name="markdown"/> with its tables written in <paramref name="style"/> and its other marks (bold, italic, code) written
    /// as Markdown. <see cref="TableStyle.NotePm"/> is not handled here: it is the plain <see cref="MarkdownText.ResolveMarks(string)"/>.
    /// </summary>
    public static string Resolve(string markdown, TableStyle style)
    {
        var lines = markdown.Split('\n');
        var output = new StringBuilder(markdown.Length + 64);
        var pending = new List<string>(); // lines that are not in a table: written as Markdown together
        var written = false;
        var i = 0;

        void Flush()
        {
            if (pending.Count > 0)
            {
                if (written)
                {
                    output.Append('\n');
                }

                written = true;
                output.Append(MarkdownText.ResolveMarks(string.Join('\n', pending)));
                pending.Clear();
            }
        }

        while (i < lines.Length)
        {
            var end = RunEnd(lines, i);
            if (end > i)
            {
                Flush();
                var table = lines[i..end];
                if (written)
                {
                    output.Append('\n');
                }

                written = true;
                output.Append(style == TableStyle.Html ? ToHtml(table) : ToPipe(table));
                i = end;
                continue;
            }

            pending.Add(lines[i]);
            i++;
        }

        Flush();
        return output.ToString();
    }

    /// <summary>The index after the last line of the table that starts at <paramref name="start"/>; <paramref name="start"/> when there is
    /// none.</summary>
    private static int RunEnd(string[] lines, int start)
    {
        if (start + 1 >= lines.Length || !IsRow(lines[start]) || !SeparatorRow().IsMatch(lines[start + 1].TrimEnd('\r')))
        {
            return start;
        }

        var end = start + 2;
        while (end < lines.Length && IsRow(lines[end]))
        {
            end++;
        }

        return end;
    }

    private static bool IsRow(string line)
    {
        var text = line.TrimEnd('\r');
        return text.Length >= 2 && text[0] == '|' && text[^1] == '|';
    }

    private static string[] Cells(string line)
    {
        var text = line.TrimEnd('\r');
        var inner = text[1..^1];
        return [.. Pipe().Split(inner).Select(c => c.Trim())];
    }

    private static bool IsMark(string cell) => cell is MarkdownText.MergedLeft or MarkdownText.MergedUp;

    /// <summary>
    /// A plain pipe table: a cell that a merged cell hides has the value of the merged cell. A mark that has no merged cell before it in
    /// the table (the first row of a part of a table that is cut at a page break) is an empty cell: the merged cell is not on this page,
    /// and it is not guessed from the header row.
    /// </summary>
    private static string ToPipe(string[] table)
    {
        if (!table.Any(l => l.Contains(MarkdownText.MergedLeft, StringComparison.Ordinal)
            || l.Contains(MarkdownText.MergedUp, StringComparison.Ordinal)))
        {
            return MarkdownText.ResolveMarks(string.Join('\n', table));
        }

        var grid = Expand(table);
        var builder = new StringBuilder();
        for (var r = 0; r < table.Length; r++)
        {
            if (r > 0)
            {
                builder.Append('\n');
            }

            if (r == 1 || grid[r] is null)
            {
                builder.Append(table[r].TrimEnd('\r')); // the separator row
                continue;
            }

            builder.Append('|');
            foreach (var cell in grid[r]!)
            {
                builder.Append(' ').Append(cell).Append(" |");
            }
        }

        return MarkdownText.ResolveMarks(builder.ToString());
    }

    /// <summary>The cells of the rows with the value of the merged cell in the cells that it hides. The row 1 (the separator) is null.</summary>
    private static string[]?[] Expand(string[] table)
    {
        var grid = new string[]?[table.Length];
        for (var r = 0; r < table.Length; r++)
        {
            if (r == 1)
            {
                continue;
            }

            var cells = Cells(table[r]);
            if (r >= 2)
            {
                for (var c = 0; c < cells.Length; c++)
                {
                    if (cells[c] == MarkdownText.MergedLeft)
                    {
                        cells[c] = c > 0 ? cells[c - 1] : string.Empty;
                    }
                    else if (cells[c] == MarkdownText.MergedUp)
                    {
                        // The row above is the first row of data (r == 2) or later; the header row (0) is not a merged cell of the data.
                        cells[c] = r > 2 && grid[r - 1] is { } above && c < above.Length ? above[c] : string.Empty;
                    }
                }
            }

            grid[r] = cells;
        }

        return grid;
    }

    private static string ToHtml(string[] table)
    {
        var rows = new List<string[]> { Cells(table[0]) };
        rows.AddRange(table.Skip(2).Select(Cells));
        var spans = Spans(rows);
        var headerEmpty = rows[0].All(c => c.Length == 0);

        var builder = new StringBuilder();
        builder.Append("<table>\n");
        if (!headerEmpty)
        {
            builder.Append("<thead>\n");
            AppendRow(builder, rows[0], 0, "th", spans);
            builder.Append("</thead>\n");
        }

        builder.Append("<tbody>\n");
        for (var r = 1; r < rows.Count; r++)
        {
            AppendRow(builder, rows[r], r, "td", spans);
        }

        builder.Append("</tbody>\n</table>");
        return builder.ToString();
    }

    private static void AppendRow(StringBuilder builder, string[] cells, int row, string tag, Dictionary<(int, int), (int Rows, int Columns)>? spans)
    {
        builder.Append("<tr>");
        for (var c = 0; c < cells.Length; c++)
        {
            (int Rows, int Columns) span = (1, 1);
            if (spans is not null && !spans.TryGetValue((row, c), out span))
            {
                continue; // covered by a merged cell: it has no cell of its own
            }

            builder.Append('<').Append(tag);
            if (span.Rows > 1)
            {
                builder.Append(" rowspan=\"").Append(span.Rows).Append('"');
            }

            if (span.Columns > 1)
            {
                builder.Append(" colspan=\"").Append(span.Columns).Append('"');
            }

            builder.Append('>').Append(IsMark(cells[c]) ? string.Empty : HtmlCell.FromMarkdown(cells[c])).Append("</").Append(tag).Append('>');
        }

        builder.Append("</tr>" + (char)10);
    }

    /// <summary>
    /// The size of each merged cell, by the place of its first cell (row, column) in <paramref name="rows"/> (row 0 is the header). The
    /// cells that a mark belongs to are found from the marks: a mark on the left belongs to the owner of the cell on its left, a mark above
    /// to the owner of the cell above. <c>null</c> when the marks do not make rectangles that cover each cell once: the table is then
    /// written without merged cells, and no cell takes the value of another.
    /// </summary>
    private static Dictionary<(int, int), (int Rows, int Columns)>? Spans(List<string[]> rows)
    {
        var owner = new (int Row, int Column)[rows.Count][];
        var spans = new Dictionary<(int, int), (int Rows, int Columns)>();
        for (var r = 0; r < rows.Count; r++)
        {
            owner[r] = new (int, int)[rows[r].Length];
            for (var c = 0; c < rows[r].Length; c++)
            {
                var self = (r, c);
                var cell = rows[r][c];
                if (cell == MarkdownText.MergedLeft && c > 0)
                {
                    owner[r][c] = owner[r][c - 1];
                }
                else if (cell == MarkdownText.MergedUp && r > 1 && c < owner[r - 1].Length)
                {
                    owner[r][c] = owner[r - 1][c]; // the row 0 is the header: a mark in the first row of data has no merged cell above
                }
                else
                {
                    // A cell of its own. A mark with no merged cell to belong to (the first row of a part of a table that is cut at a page
                    // break) is an empty cell of its own: the merged cell is not in this table, and it is not guessed.
                    owner[r][c] = self;
                    spans[self] = (1, 1);
                }
            }
        }

        for (var r = 0; r < rows.Count; r++)
        {
            for (var c = 0; c < rows[r].Length; c++)
            {
                var (or, oc) = owner[r][c];
                if ((or, oc) != (r, c))
                {
                    var current = spans[(or, oc)];
                    spans[(or, oc)] = (Math.Max(current.Rows, r - or + 1), Math.Max(current.Columns, c - oc + 1));
                }
            }
        }

        // Every cell is covered once: the rectangles do not overlap and have no hole.
        var covered = new int[rows.Count][];
        for (var r = 0; r < rows.Count; r++)
        {
            covered[r] = new int[rows[r].Length];
        }

        foreach (var ((r0, c0), (height, width)) in spans)
        {
            for (var r = r0; r < r0 + height; r++)
            {
                for (var c = c0; c < c0 + width; c++)
                {
                    if (r >= rows.Count || c >= rows[r].Length || owner[r][c] != (r0, c0) || ++covered[r][c] > 1)
                    {
                        return null;
                    }
                }
            }
        }

        return covered.All(row => row.All(n => n == 1)) ? spans : null;
    }
}
