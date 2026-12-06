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

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MarkPortO.Core.Markdown;

/// <summary>
/// The budget of a chunk (FR-190..196): the text that is embedded (<c>searchText</c>: the headings and the text) is at most the budget in
/// estimated tokens (<see cref="TokenEstimate"/>). A chunk that is longer is cut, as far as it can be in this order: at a line, at a
/// sentence, at a character (never inside a text element: a letter with its accent, an emoji with its modifiers). What is cut is not lost:
/// the parts, joined, are the text. A table is cut between its rows and each part has its header row; a code block is cut between its
/// lines and each part is a block of its own.
/// </summary>
internal static partial class ChunkBudget
{
    public const int Minimum = 64;

    public const int Maximum = 8192;

    /// <summary>The warning of a document whose chunks could not keep their structure inside the budget.</summary>
    public const string CompromisedWarning = "ChunksBudgetCompromised";

    public const string NoteHeading = "heading";
    public const string NoteRow = "row";
    public const string NoteLine = "line";
    public const string NoteTableHeader = "tableHeader";

    /// <summary>One text element (a letter with very many combining marks, say) is longer than the budget alone: it is kept whole.</summary>
    public const string NoteElement = "element";

    /// <summary>The fence of a block of code is too long to be repeated in each part: the block is cut as plain text.</summary>
    public const string NoteFence = "fence";

    /// <summary>0 (no budget), or a number of tokens from <see cref="Minimum"/> to <see cref="Maximum"/>.</summary>
    public static bool IsValid(int budget) => budget == 0 || budget is >= Minimum and <= Maximum;

    /// <summary>The headings as they go in front of the text that is embedded. When they are longer than half of the budget, the nearest
    /// ones that fit are used (the <c>headings</c> of the chunk keep all of them).</summary>
    public static string PathText(IReadOnlyList<string> headings, int limitTenths, ISet<string>? notes)
    {
        var path = string.Join(" > ", headings);
        var half = limitTenths / 2;
        if (TokenEstimate.Tenths(path) <= half)
        {
            return path;
        }

        notes?.Add(NoteHeading);
        var kept = new List<string>();
        var sum = 0;
        for (var i = headings.Count - 1; i >= 0; i--)
        {
            var cost = TokenEstimate.Tenths(headings[i]) + (kept.Count > 0 ? TokenEstimate.Tenths(" > ") : 0);
            if (sum + cost > half)
            {
                break;
            }

            kept.Insert(0, headings[i]);
            sum += cost;
        }

        if (kept.Count > 0)
        {
            return string.Join(" > ", kept);
        }

        // Even the nearest heading alone is too long: its beginning.
        var cut = new StringBuilder();
        var used = 0;
        var elements = StringInfo.GetTextElementEnumerator(headings[^1]);
        while (elements.MoveNext())
        {
            var element = (string)elements.Current;
            if (used + TokenEstimate.Tenths(element) > half)
            {
                break;
            }

            cut.Append(element);
            used += TokenEstimate.Tenths(element);
        }

        return cut.ToString();
    }

    /// <summary>What is in front of the text in the text that is embedded, in tenths of a token (the headings and the line break).</summary>
    public static int Overhead(string path) => path.Length == 0 ? 0 : TokenEstimate.Tenths(path) + 2;

    /// <summary>The text that is embedded: the headings, a line break, and the text.</summary>
    public static string SearchText(string path, string text) => path.Length == 0 ? text : path + "\n" + text;

    /// <summary>Makes every chunk fit the budget, and gives it its text to embed.</summary>
    public static List<Chunk> Enforce(IReadOnlyList<Chunk> chunks, int budget, ISet<string>? notes)
    {
        var limit = budget * 10;
        var result = new List<Chunk>(chunks.Count);
        foreach (var chunk in chunks)
        {
            var path = PathText(chunk.Headings, limit, notes);
            var available = limit - Overhead(path);
            IReadOnlyList<string> parts = TokenEstimate.Tenths(chunk.Text) <= available ? [chunk.Text] : Split(chunk, available, notes);
            for (var i = 0; i < parts.Count; i++)
            {
                var search = SearchText(path, parts[i]);
                result.Add(new Chunk
                {
                    Headings = chunk.Headings,
                    Kind = chunk.Kind,
                    FirstPage = chunk.FirstPage,
                    LastPage = chunk.LastPage,
                    Sheet = chunk.Sheet,
                    Text = parts[i],
                    SearchText = search,
                    TokenEstimate = TokenEstimate.Of(search),
                    Part = parts.Count > 1 ? (i + 1, parts.Count) : null,
                });
            }
        }

        return result;
    }

    private static IReadOnlyList<string> Split(Chunk chunk, int available, ISet<string>? notes) => chunk.Kind switch
    {
        ChunkKind.Table => SplitTable(chunk.Text, available, notes),
        ChunkKind.Code => SplitCode(chunk.Text, available, notes),
        _ => SplitText(chunk.Text, available, notes),
    };

    // ---- text ---------------------------------------------------------------------------------------------------------------------

    /// <summary>The text cut at lines, then sentences, then characters, so that each part is at most <paramref name="available"/> tenths.
    /// The parts, joined, are exactly the text: a part of white space only is a part too. A text element that is longer than the budget
    /// alone is a part of its own over the budget, and <see cref="NoteElement"/> says so.</summary>
    internal static List<string> SplitText(string text, int available, ISet<string>? notes)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        var currentCost = 0;

        void Flush()
        {
            if (current.Length > 0)
            {
                parts.Add(current.ToString());
            }

            current.Clear();
            currentCost = 0;
        }

        void Pack(IEnumerable<string> units, int level)
        {
            foreach (var unit in units)
            {
                var cost = TokenEstimate.Tenths(unit);
                if (cost > available && level < 2)
                {
                    Flush();
                    Pack(level == 0 ? Sentences(unit) : Elements(unit), level + 1);
                    Flush();
                    continue;
                }

                if (cost > available)
                {
                    // Cannot be cut without cutting inside a text element: kept whole, and said.
                    Flush();
                    notes?.Add(NoteElement);
                    parts.Add(unit);
                    continue;
                }

                if (currentCost + cost > available)
                {
                    Flush();
                }

                current.Append(unit);
                currentCost += cost;
            }
        }

        Pack(Lines(text), 0);
        Flush();
        return parts;
    }

    private static IEnumerable<string> Lines(string text)
    {
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            yield return i < lines.Length - 1 ? lines[i] + "\n" : lines[i];
        }
    }

    private static IEnumerable<string> Sentences(string text) => SentenceEnd().Split(text).Where(s => s.Length > 0);

    private static IEnumerable<string> Elements(string text)
    {
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            yield return (string)elements.Current;
        }
    }

    [GeneratedRegex(@"(?<=[。．！？!?])|(?<=\.)(?=\s)")]
    private static partial Regex SentenceEnd();

    // ---- tables -------------------------------------------------------------------------------------------------------------------

    private static List<string> SplitTable(string text, int available, ISet<string>? notes)
    {
        var lines = text.Split('\n');
        string? header = null;
        var rows = lines.AsEnumerable();
        if (lines.Length >= 3 && SeparatorLine().IsMatch(lines[1]))
        {
            var candidate = lines[0] + "\n" + lines[1];
            if (TokenEstimate.Tenths(candidate) + 2 <= available / 2)
            {
                header = candidate;
                rows = lines.Skip(2);
            }
            else
            {
                notes?.Add(NoteTableHeader); // the header is too long to be repeated in each part
            }
        }

        var headerCost = header is null ? 0 : TokenEstimate.Tenths(header) + 2;
        var parts = new List<string>();
        var current = new StringBuilder();
        var currentCost = headerCost;
        var currentRows = 0;

        void Flush()
        {
            if (currentRows > 0)
            {
                parts.Add(current.ToString());
            }

            current.Clear();
            if (header is not null)
            {
                current.Append(header);
            }

            currentCost = headerCost;
            currentRows = 0;
        }

        if (header is not null)
        {
            current.Append(header);
        }

        foreach (var row in rows)
        {
            var cost = TokenEstimate.Tenths(row) + 2;
            if (headerCost + cost > available)
            {
                // One row that does not fit even alone: cut at characters; each piece has the header when it can.
                Flush();
                notes?.Add(NoteRow);
                var useHeader = header is not null && headerCost <= available / 4;
                var room = available - (useHeader ? headerCost : 0) - 2;
                foreach (var piece in SplitText(row, room, notes))
                {
                    parts.Add(useHeader ? header + "\n" + piece : piece);
                }

                continue;
            }

            if (currentRows > 0 && currentCost + cost > available)
            {
                Flush();
            }

            if (current.Length > 0)
            {
                current.Append('\n');
            }

            current.Append(row);
            currentCost += cost;
            currentRows++;
        }

        Flush();
        return parts;
    }

    [GeneratedRegex(@"^\s*\|?\s*:?-{1,}:?\s*(\|\s*:?-{1,}:?\s*)*\|?\s*$")]
    private static partial Regex SeparatorLine();

    // ---- code ---------------------------------------------------------------------------------------------------------------------

    private static List<string> SplitCode(string text, int available, ISet<string>? notes)
    {
        var lines = text.Split('\n');
        var first = lines[0].TrimStart();
        var fenceChar = first.Length > 0 ? first[0] : ' ';
        var fenceLength = fenceChar is '`' or '~' ? first.TakeWhile(c => c == fenceChar).Count() : 0;
        if (lines.Length < 2 || fenceLength < 3)
        {
            return SplitText(text, available, notes);
        }

        // The fence is as long as the opening one (a block of four marks can have a fence of three inside); the closing line is only marks.
        var open = lines[0];
        var last = lines[^1].Trim();
        var closed = last.Length >= fenceLength && last.All(c => c == fenceChar);
        var close = closed ? lines[^1] : new string(fenceChar, fenceLength);
        var inner = lines.Skip(1).Take(lines.Length - (closed ? 2 : 1)).ToList();
        var frame = TokenEstimate.Tenths(open) + TokenEstimate.Tenths(close) + 4;
        if (frame * 2 > available)
        {
            // A long opening line (a long info string) cannot be repeated in each part: cut as plain text, and said.
            notes?.Add(NoteFence);
            return SplitText(text, available, notes);
        }

        var room = available - frame;
        var parts = new List<string>();
        var current = new List<string>();
        var currentCost = 0;

        string Block(IEnumerable<string> body) => open + "\n" + string.Join('\n', body) + "\n" + close;

        void Flush()
        {
            if (current.Count > 0)
            {
                parts.Add(Block(current));
            }

            current.Clear();
            currentCost = 0;
        }

        foreach (var line in inner)
        {
            var cost = TokenEstimate.Tenths(line) + 2;
            if (cost > room)
            {
                // A line that does not fit alone: cut at characters, a block for each piece.
                Flush();
                notes?.Add(NoteLine);
                foreach (var piece in SplitText(line, Math.Max(room - 2, 1), notes))
                {
                    parts.Add(Block([piece]));
                }

                continue;
            }

            if (current.Count > 0 && currentCost + cost > room)
            {
                Flush();
            }

            current.Add(line);
            currentCost += cost;
        }

        Flush();
        return parts.Count == 0 ? [text] : parts;
    }
}
