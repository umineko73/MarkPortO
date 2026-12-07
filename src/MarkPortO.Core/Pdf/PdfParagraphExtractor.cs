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
using MarkPortO.Core.Markdown;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;

namespace MarkPortO.Core.Pdf;

/// <summary>
/// The text layer of a PDF page as paragraphs (FR-076). Only the lines are put together: the words on the same baseline are a line, lines
/// that
/// stand close are a paragraph (a line that starts indented starts a new one), also when they are wrapped text in letters larger than those
/// of the body. Tables and headings are not rebuilt; the columns are read one after the other (FR-108); the image of the page tells the
/// rest.
/// </summary>
public static partial class PdfParagraphExtractor
{
    /// <summary>The paragraphs of a page (0-based) in reading order from the top. Empty when the page has no text layer.</summary>
    public static IReadOnlyList<string> GetParagraphs(PdfDocument document, int pageIndex)
    {
        var page = document.GetPage(pageIndex + 1);
        var words = page.GetWords().Where(w => !string.IsNullOrWhiteSpace(w.Text)).ToList();
        if (words.Count == 0)
        {
            return [];
        }

        var paragraphs = new List<string>();
        var builder = new StringBuilder();

        // The page is cut into blocks (the columns, the title over them), and each block is read from the top, one after the other
        // (FR-108).
        foreach (var block in Blocks(page, words))
        {
            var lines = new List<Line>();
            foreach (var word in block.OrderByDescending(w => w.BoundingBox.Bottom))
            {
                var height = Math.Max(1.0, (double)word.BoundingBox.Height);
                var line = lines.Count > 0 ? lines[^1] : null;
                if (line is not null && Math.Abs(line.Baseline - (double)word.BoundingBox.Bottom) <= 0.5 * line.Height)
                {
                    line.Words.Add(word);
                    line.Height = Math.Max(line.Height, height);
                }
                else
                {
                    lines.Add(new Line { Baseline = word.BoundingBox.Bottom, Height = height, Words = [word] });
                }
            }

            // The line pitch of the block (the small gaps; the gap of a paragraph is larger) and its left edge, from the lines of the block
            // (FR-108).
            var pitches = lines.Zip(lines.Skip(1), (above, below) => above.Baseline - below.Baseline).Where(d
                => d > 0).OrderBy(d => d).ToList();
            var pitch = pitches.Count >= 3 ? pitches[(pitches.Count - 1) / 4] : 0.0; // a few lines say nothing about the pitch
            // The left edge is the middle of the lines' starts (one line at the margin, a page number, must not move it).
            var starts = lines.Select(l => (double)l.Words.Min(w => w.BoundingBox.Left)).OrderBy(x => x).ToList();
            var left = starts.Count > 0 ? starts[starts.Count / 2] : 0.0;

            var large = new LargeText(lines, left);
            Line? previous = null;
            for (var i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                var text = LineText(line);
                var gap = previous is null ? 0.0 : previous.Baseline - line.Baseline;
                var indented = previous is not null && line.Words.Min(w
                    => (double)w.BoundingBox.Left) - left >= Math.Max(0.7 * Math.Max(1.0, line.Height), 0.5 * pitch);
                // With the pitch of the block known, a gap of 1.3 times it starts a paragraph (a space of 4-6 pt after a paragraph is
                // common);
                // else (a few lines) a gap of twice the height of a line.
                var limit = pitch > 0 ? 1.3 * pitch : 2.0 * Math.Max(previous?.Height ?? 0, line.Height);
                // The pitch of the block is that of its body: wrapped text in larger letters stands farther apart and is not cut for it.
                // A line with the marker of a new item is cut as before, whatever its place says.
                if (previous is not null && (indented || (gap > limit && (StartsAnItem(text) || !large.GoesOn(i)))))
                {
                    Flush();
                }

                if (builder.Length > 0)
                {
                    builder.Append(ParagraphJoin.Separator(builder.ToString(), text));
                }

                builder.Append(text);
                previous = line;
            }

            Flush();
        }

        return paragraphs;

        void Flush()
        {
            if (builder.Length > 0)
            {
                paragraphs.Add(MarkdownText.Escape(builder.ToString().Trim()));
                builder.Clear();
            }
        }
    }

    /// <summary>
    /// The line begins with the marker of a new item: a bullet, or a number or letter that a list writes. A number of a sentence is not one
    /// (a decimal value, a year before a full stop or in parentheses). It only stops the joining of larger text; no list is rebuilt.
    /// </summary>
    internal static bool StartsAnItem(string line) => ItemMarker().IsMatch(line);

    // In turn: a dash or sign set apart; a bullet sign (those of the symbol fonts too); a circled or parenthesised digit of one character;
    // "1." "1)" "a." "A)" "ii." set apart (the numbering of a Word list); the full-width forms, which Japanese writes without a space; a
    // number, a letter or a roman number in parentheses.
    [GeneratedRegex(@"^(?:[-+*–](?=\s|$)|[•‣◦▪▫■□●○◆◇∙·・･※\uF000-\uF0FF]|[\u2460-\u249B]"
        + @"|(?:\d{1,3}|[A-Za-z]|[ivx]{2,4}|[IVX]{2,4})[.)](?=\s|$)"
        + @"|\d{1,3}[．）、]|[(（](?:\d{1,3}|[A-Za-zア-ン]|[ivx]{2,4})[)）])")]
    private static partial Regex ItemMarker();

    /// <summary>
    /// Says whether a line goes on from the line above although they stand farther apart than the lines of the body: a paragraph in larger
    /// letters, wrapped at a pitch of its own. All of these must hold, else the line is cut off as before:
    /// <list type="bullet">
    /// <item>the two lines have letters of the same size, clearly larger than those of the lines that make the pitch of the block;</item>
    /// <item>the line starts where the line above does, or at the left edge under an indented first line; and the line above reaches the
    /// end of the measure, as a wrapped line does;</item>
    /// <item>for the size of the letters, they stand no farther apart than the lines of the body do;</item>
    /// <item>another pair of lines of the same run stands as far apart (two lines say nothing about their pitch), and none clearly closer
    /// (a larger space is the space between paragraphs).</item>
    /// </list>
    /// The size and the baseline are those of the letters, not of their boxes, which the shapes of the letters move.
    /// </summary>
    private sealed class LargeText
    {
        private const double SameSize = 0.03;
        private const double Larger = 1.15;
        private const double Tolerance = 1.08;
        private const double FullLine = 0.8;

        private readonly double[] _size;
        private readonly double[] _baseline;
        private readonly double[] _start;
        private readonly double[] _end;
        private readonly double _left;
        private readonly double _right;
        private readonly double _bodySize;
        private readonly double _bodyPitch;

        public LargeText(IReadOnlyList<Line> lines, double left)
        {
            _size = [.. lines.Select(l => Median(l.Words.SelectMany(w => w.Letters).Select(x => x.PointSize)))];
            _baseline = [.. lines.Select(l => Median(l.Words.SelectMany(w => w.Letters).Select(x => (double)x.StartBaseLine.Y)))];
            _start = [.. lines.Select(l => l.Words.Min(w => (double)w.BoundingBox.Left))];
            _end = [.. lines.Select(l => l.Words.Max(w => (double)w.BoundingBox.Right))];
            _left = left;
            _right = _end.Length > 0 ? _end.Max() : left;

            var pitches = Enumerable.Range(1, Math.Max(0, lines.Count - 1)).Select(Gap).Where(d => d > 0).OrderBy(d => d).ToList();
            if (pitches.Count < 3)
            {
                return;
            }

            _bodyPitch = pitches[(pitches.Count - 1) / 4];
            var sizes = Enumerable.Range(1, lines.Count - 1)
                .Where(i => Same(i - 1, i) && Math.Abs(Gap(i) - _bodyPitch) <= (Tolerance - 1) * _bodyPitch)
                .Select(i => _size[i]).ToList();
            _bodySize = sizes.Count > 0 ? Median(sizes) : 0;
        }

        public bool GoesOn(int line)
        {
            if (_bodySize <= 0 || line < 1)
            {
                return false;
            }

            var above = line - 1;
            var size = _size[line];
            var gap = Gap(line);
            var underAnIndent = _start[above] > _start[line] && Math.Abs(_start[line] - _left) <= 0.5 * size;
            if (!Same(above, line) || Math.Min(_size[above], size) < Larger * _bodySize || gap <= 0
                || (Math.Abs(_start[line] - _start[above]) > 0.5 * size && !underAnIndent)
                || _end[above] - _left < FullLine * (_right - _left)
                || gap / size > Tolerance * _bodyPitch / _bodySize)
            {
                return false;
            }

            // The other gaps of the run of lines of this size; the gap that is judged is not its own evidence.
            var first = above;
            while (first > 0 && Same(first - 1, first))
            {
                first--;
            }

            var others = new List<double>();
            for (var i = first + 1; i < _size.Length && Same(i - 1, i); i++)
            {
                if (i != line && Gap(i) > 0)
                {
                    others.Add(Gap(i));
                }
            }

            return others.Any(d => Math.Abs(d - gap) <= (Tolerance - 1) * gap) && gap <= Tolerance * others.Min();
        }

        private double Gap(int line) => _baseline[line - 1] - _baseline[line];

        private bool Same(int one, int other) => Math.Abs(_size[one] - _size[other]) <= SameSize * Math.Max(_size[one], _size[other]);
    }

    /// <summary>
    /// The words of the page in groups, in reading order (FR-108). A page with columns has a strip of white space between them, where
    /// (almost) no letter
    /// stands. The letters are looked at, not the words: in Japanese text without spaces, the end of a line of the left column and the
    /// start of the
    /// line of the right column are one word. Each column is read from the top, left to right. A page without such a strip is one group.
    /// </summary>
    private static List<List<Word>> Blocks(Page page, List<Word> words)
    {
        var letters = page.Letters.Where(l => !string.IsNullOrWhiteSpace(l.Value)).ToList();
        if (letters.Count < MinimumLetters)
        {
            return [words];
        }

        var cuts = Gutters(letters);
        if (cuts.Count == 0)
        {
            return [words];
        }

        var columns = new List<List<Letter>>();
        for (var i = 0; i <= cuts.Count; i++)
        {
            var left = i == 0 ? double.MinValue : cuts[i - 1];
            var right = i == cuts.Count ? double.MaxValue : cuts[i];
            columns.Add(letters.Where(l => Middle(l) >= left && Middle(l) < right).ToList());
        }

        // Every column must have lines of its own, or the strip was a gap in a table or a list, not a space between columns.
        var height = Median(letters.Select(l => (double)l.BoundingBox.Height));
        if (columns.Any(c => c.Count < MinimumShare * letters.Count || c.Select(l
            => Math.Round((double)l.StartBaseLine.Y / Math.Max(1.0, 0.8 * height))).Distinct().Count() < MinimumLines))
        {
            return [words];
        }

        return [.. columns.Select(c => NearestNeighbourWordExtractor.Instance.GetWords(c).Where(w
            => !string.IsNullOrWhiteSpace(w.Text)).ToList())];
    }

    private const int MinimumLetters = 40;
    private const int MinimumLines = 6;

    /// <summary>The share of the letters that every column has at least (a few words beside a text are not a column).</summary>
    private const double MinimumShare = 0.15;

    private static double Middle(Letter letter) => (double)(letter.BoundingBox.Left + letter.BoundingBox.Right) / 2;

    /// <summary>The x of the middle of each strip between columns: a run of positions that no more than 1% of the letters cross, in the
    /// middle of the page.</summary>
    private static List<double> Gutters(List<Letter> letters)
    {
        var minX = letters.Min(l => (double)l.BoundingBox.Left);
        var maxX = letters.Max(l => (double)l.BoundingBox.Right);
        var width = maxX - minX;
        if (width <= 0)
        {
            return [];
        }

        var size = (int)Math.Ceiling(width) + 1;
        var crossing = new int[size + 1];
        foreach (var letter in letters)
        {
            var from = Math.Clamp((int)Math.Floor((double)letter.BoundingBox.Left - minX) + 1, 0, size);
            var to = Math.Clamp((int)Math.Ceiling((double)letter.BoundingBox.Right - minX) - 1, 0, size);
            if (to >= from)
            {
                crossing[from]++;
                crossing[to + 1]--;
            }
        }

        // A strip between columns is crossed by few lines: a title over the columns, the noise of a scan (a column of a scan is crossed by
        // up to a quarter of the lines).
        // The measure is the lines, not the letters: 1% of the letters is most of the lines of a page of one column. A text of one column
        // has no such strip that is wide.
        var lineHeight = Math.Max(1.0, 0.8 * Median(letters.Select(l => (double)l.BoundingBox.Height)));
        var lineCount = letters.Select(l => Math.Round((double)l.StartBaseLine.Y / lineHeight)).Distinct().Count();
        var allowed = Math.Max(1, (int)(0.3 * lineCount));
        var minimumGap = Math.Max(8.0, 2.5 * Median(letters.Select(l => (double)l.BoundingBox.Width)));
        var cuts = new List<double>();
        var running = 0;
        var runStart = -1;
        for (var x = 0; x <= size; x++)
        {
            running += crossing[x];
            var inside = x >= 0.15 * width && x <= 0.85 * width;
            if (inside && running <= allowed)
            {
                runStart = runStart < 0 ? x : runStart;
                continue;
            }

            if (runStart >= 0 && x - runStart >= minimumGap)
            {
                cuts.Add(minX + ((runStart + x) / 2.0));
            }

            runStart = -1;
        }

        return cuts;
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Where(v => v > 0).OrderBy(v => v).ToList();
        return sorted.Count == 0 ? 1.0 : sorted[sorted.Count / 2];
    }

    private static string LineText(Line line)
    {
        var builder = new StringBuilder();
        Word? before = null;
        foreach (var word in line.Words.OrderBy(w => w.BoundingBox.Left))
        {
            if (before is not null)
            {
                // A space wider than the letters is a gap between cells of a table (or a tab), not the space of a sentence: it stays as
                // one.
                var gap = (double)(word.BoundingBox.Left - before.BoundingBox.Right);
                builder.Append(gap > Math.Max(1.0, line.Height) ? "　" : ParagraphJoin.Separator(before.Text, word.Text));
            }

            builder.Append(word.Text);
            before = word;
        }

        return builder.ToString();
    }

    private sealed class Line
    {
        public double Baseline { get; init; }

        public double Height { get; set; }

        public required List<Word> Words { get; init; }
    }
}
