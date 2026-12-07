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

using MarkPortO.Core.Markdown;
using MarkPortO.Core.Pdf;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace MarkPortO.Core.Tests.Convert;

/// <summary>
/// A paragraph in letters larger than those of the body is wrapped at its own line pitch (FR-108: a paragraph is not cut at every line).
/// What is not clearly such a paragraph stays as it was.
/// </summary>
public class PdfLargeTextParagraphTests
{
    private const string Words = "alpha bravo charlie delta echo foxtrot golf hotel";

    /// <summary>A line of text and where it stands: its size, how far below the line before, and how far from the left.</summary>
    private sealed record Row(string Text, double Size, double Gap, double Indent = 0);

    private static IReadOnlyList<string> Paragraphs(IEnumerable<Row> rows)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(PageSize.A4);
        var y = 800.0;
        foreach (var row in rows)
        {
            y -= row.Gap;
            page.AddText(row.Text, row.Size, new PdfPoint(40 + row.Indent, y), font);
        }

        using var document = UglyToad.PdfPig.PdfDocument.Open(builder.Build());
        return PdfParagraphExtractor.GetParagraphs(document, 0);
    }

    /// <summary>Lines that reach about the same width at any size: as many words as fit in 470 points.</summary>
    private static string Full(string head, double size)
    {
        var text = head + " " + string.Join(" ", Enumerable.Repeat(Words, 4));
        var length = (int)(470 / (size * 0.50));
        return text[..text.LastIndexOf(' ', length)];
    }

    private static List<Row> Block(string name, int lines, double size, double pitch, double firstGap) =>
        [.. Enumerable.Range(1, lines).Select(i => new Row(Full($"{name}{i}", size), size, i == 1 ? firstGap : pitch))];

    private static string Joined(IEnumerable<Row> rows) => string.Join(" ", rows.Select(r => r.Text));

    // The reproduction: an introduction in larger letters over a body whose lines set the pitch of the page.
    [Theory]
    [InlineData(12, 14.4, 16, 19.2)]
    [InlineData(10, 12, 14, 16.8)]
    [InlineData(11, 13.2, 18, 21.6)]
    public void AWrappedIntroductionInLargerLetters_IsOneParagraph(double body, double bodyPitch, double large, double largePitch)
    {
        var intro = Block("intro", 5, large, largePitch, 0);
        var first = Block("first", 5, body, bodyPitch, 30);
        var second = Block("second", 5, body, bodyPitch, 2 * bodyPitch);

        var paragraphs = Paragraphs([.. intro, .. first, .. second]);

        Assert.Equal([Joined(intro), Joined(first), Joined(second)], paragraphs);
    }

    // Letters with and without ascenders and descenders give lines of different box heights; their size is the same.
    [Fact]
    public void LinesWhoseLettersDifferInShape_AreStillOneParagraph()
    {
        var intro = new List<Row>
        {
            new("acorn mace rose crane nose camera ocean sauce momentum raccoon", 16, 0),
            new("Typography judged by jolly quick pigs jumping gladly joyful happy Quay", 16, 19.2),
            new("zero rain ozone cursor mirror sunrise season nursery summer arrows nu", 16, 19.2),
            new("Backdrop glyph query Highlight Offbeat flashlight Kingfisher bulky fd", 16, 19.2),
        };
        var body = Block("body", 8, 12, 14.4, 30);

        var paragraphs = Paragraphs([.. intro, .. body]);

        Assert.Equal([Joined(intro), Joined(body)], paragraphs);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(6)]
    public void TwoLargeParagraphs_WithASpaceBetween_StayTwo(double space)
    {
        var one = Block("one", 3, 16, 19.2, 0);
        var two = Block("two", 3, 16, 19.2, 19.2 + space);
        var body = Block("body", 8, 12, 14.4, 32);

        var paragraphs = Paragraphs([.. one, .. two, .. body]);

        Assert.Equal([Joined(one), Joined(two), Joined(body)], paragraphs);
    }

    [Fact]
    public void AnIndentedLineInLargeLetters_StillStartsAParagraph()
    {
        var one = Block("one", 3, 16, 19.2, 0);
        var two = Block("two", 3, 16, 19.2, 19.2);
        two[0] = two[0] with { Text = two[0].Text[..^8], Indent = 24 };
        var body = Block("body", 8, 12, 14.4, 32);

        var paragraphs = Paragraphs([.. one, .. two, .. body]);

        Assert.Equal([Joined(one), Joined(two), Joined(body)], paragraphs);
    }

    // Large lines each a line of its own: set apart more than the letters of the body are, so they are not wrapped text.
    [Theory]
    [InlineData(23.2)]
    [InlineData(25.2)]
    [InlineData(32)]
    public void LargeLinesSetFartherApartThanTheBody_StaySeparate(double pitch)
    {
        var items = Block("item", 4, 16, pitch, 0);
        var body = Block("body", 8, 12, 14.4, 40);

        var paragraphs = Paragraphs([.. items, .. body]);

        Assert.Equal([.. items.Select(r => r.Text), Joined(body)], paragraphs);
    }

    // Short lines under one another (a title, an address): the line above is not full, so nothing says that the text went on.
    [Fact]
    public void ShortLargeLines_StaySeparate()
    {
        var title = new List<Row>
        {
            new("Annual report", 16, 0), new("Second half", 16, 19.2), new("Planning office", 16, 19.2), new("Draft", 16, 19.2),
        };
        var body = Block("body", 8, 12, 14.4, 30);

        var paragraphs = Paragraphs([.. title, .. body]);

        Assert.Equal([.. title.Select(r => r.Text), Joined(body)], paragraphs);
    }

    // Two lines say too little about their pitch: they stay as before.
    [Fact]
    public void TwoLargeLines_StayAsBefore()
    {
        var heading = Block("head", 2, 16, 19.2, 0);
        var body = Block("body", 8, 12, 14.4, 30);

        var paragraphs = Paragraphs([.. heading, .. body]);

        Assert.Equal([heading[0].Text, heading[1].Text, Joined(body)], paragraphs);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FullWidthLargeListItems_KeepTheirExplicitBoundaries(bool numbered)
    {
        var items = Enumerable.Range(1, 4)
            .Select(i => new Row(Full(numbered ? $"{i}." : "-", 16), 16, i == 1 ? 0 : 19.2))
            .ToList();
        var body = Block("body", 8, 12, 14.4, 30);

        var paragraphs = Paragraphs([.. items, .. body]);

        Assert.Equal([.. items.Select(r => MarkdownText.Escape(r.Text)), Joined(body)], paragraphs);
    }

    [Theory]
    [InlineData("1)", "2)", "3)")]
    [InlineData("(1)", "(2)", "(3)")]
    [InlineData("a)", "b)", "c)")]
    [InlineData("*", "*", "*")]
    [InlineData("•", "•", "•")]
    [InlineData("a.", "b.", "c.")]
    [InlineData("i.", "ii.", "iii.")]
    public void OtherMarkersOfAnItem_AlsoKeepTheBoundary(string first, string second, string third)
    {
        var items = new[] { first, second, third }.Select((head, i) => new Row(Full(head, 16), 16, i == 0 ? 0 : 19.2)).ToList();
        var body = Block("body", 8, 12, 14.4, 30);

        var paragraphs = Paragraphs([.. items, .. body]);

        Assert.Equal([.. items.Select(r => MarkdownText.Escape(r.Text)), Joined(body)], paragraphs);
    }

    // A wrapped item: the line without a marker goes on, the line with the next marker does not.
    [Fact]
    public void WrappedLargeListItems_AreOneParagraphEach()
    {
        var items = Enumerable.Range(1, 3)
            .Select(i => new List<Row>
            {
                new(Full($"{i}.", 16), 16, i == 1 ? 0 : 19.2), new(Full($"more{i}", 16), 16, 19.2), new(Full($"rest{i}", 16), 16, 19.2),
            })
            .ToList();
        var body = Block("body", 8, 12, 14.4, 30);

        var paragraphs = Paragraphs([.. items.SelectMany(rows => rows), .. body]);

        Assert.Equal([.. items.Select(rows => MarkdownText.Escape(Joined(rows))), Joined(body)], paragraphs);
    }

    // A number at the start of a wrapped line is not a marker: a decimal value, a year at the end of a sentence, a count.
    [Fact]
    public void ALineThatStartsWithANumberOfASentence_GoesOn()
    {
        var rows = new List<Row>
        {
            new(Full("intro", 16), 16, 0), new(Full("3.5", 16), 16, 19.2), new(Full("2024.", 16), 16, 19.2),
            new(Full("(2024)", 16), 16, 19.2), new(Full("12", 16), 16, 19.2),
        };
        var body = Block("body", 8, 12, 14.4, 30);

        var paragraphs = Paragraphs([.. rows, .. body]);

        Assert.Equal([Joined(rows), Joined(body)], paragraphs);
    }

    // The markers that the fonts of the test cannot draw (Japanese lists), and what only looks like one.
    [Theory]
    [InlineData("・項目", true)]
    [InlineData("● 項目", true)]
    [InlineData("※注意", true)]
    [InlineData("①項目", true)]
    [InlineData("⑴項目", true)]
    [InlineData("1．項目", true)]
    [InlineData("１）項目", true)]
    [InlineData("1、項目", true)]
    [InlineData("（ア）項目", true)]
    [InlineData("\uF0B7 item", true)]
    [InlineData("– item", true)]
    [InlineData("-", true)]
    [InlineData("B. Item", true)]
    [InlineData("iv) item", true)]
    [InlineData("(iii) item", true)]
    [InlineData("3.5 percent", false)]
    [InlineData("-5 degrees", false)]
    [InlineData("2024. The year", false)]
    [InlineData("(2024) reported", false)]
    [InlineData("a.m. and later", false)]
    [InlineData("e.g. this one", false)]
    [InlineData("it. Then", false)]
    [InlineData("(see above)", false)]
    [InlineData("12 items", false)]
    [InlineData("項目の続き", false)]
    public void TheMarkerOfAnItem_IsToldFromASentence(string line, bool item) =>
        Assert.Equal(item, PdfParagraphExtractor.StartsAnItem(line));

    // Lines of nearly the same size (a heading right over a paragraph in another size) are not taken for one text.
    [Fact]
    public void LargeLinesOfDifferentSizes_AreNotJoinedByThisRule()
    {
        var rows = new List<Row>
        {
            new(Full("one", 20), 20, 0), new(Full("two", 16), 16, 21), new(Full("three", 20), 20, 24), new(Full("four", 16), 16, 21),
        };
        var body = Block("body", 8, 12, 14.4, 30);

        var paragraphs = Paragraphs([.. rows, .. body]);

        Assert.Equal([.. rows.Select(r => r.Text), Joined(body)], paragraphs);
    }
}
