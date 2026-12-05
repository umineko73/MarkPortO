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
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using MarkPortO.Core.Ooxml;

namespace MarkPortO.Core.Tests.Ooxml;

/// <summary>
/// FR-077: the automatic numbers are counted as Word counts them. The expected numbers are the ones Word 16 shows for the same
/// documents (Range.ListFormat.ListString).
/// </summary>
public class DocxNumberingTests
{
    private const string W = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";

    private static string Level(int index, string format, string text, int start = 1, int? restart = null, bool legal = false) =>
        $"<w:lvl w:ilvl=\"{index}\"><w:start w:val=\"{start}\"/><w:numFmt w:val=\"{format}\"/>"
        + (restart is { } r ? $"<w:lvlRestart w:val=\"{r}\"/>" : string.Empty) + (legal ? "<w:isLgl/>" : string.Empty)
        + $"<w:lvlText w:val=\"{text}\"/></w:lvl>";

    private static string Abstract(int id, string levels, string extra = "") =>
        $"<w:abstractNum w:abstractNumId=\"{id}\">{extra}{levels}</w:abstractNum>";

    private static string Num(int id, int abstractId, string overrides = "") =>
        $"<w:num w:numId=\"{id}\"><w:abstractNumId w:val=\"{abstractId}\"/>{overrides}</w:num>";

    private static string Paragraph(int numId, int level, bool hidden = false) =>
        $"<w:p><w:pPr><w:numPr><w:ilvl w:val=\"{level}\"/><w:numId w:val=\"{numId}\"/></w:numPr>"
        + (hidden ? "<w:rPr><w:vanish/></w:rPr>" : string.Empty) + "</w:pPr><w:r><w:t>text</w:t></w:r></w:p>";

    private static string Heading(int level) =>
        $"<w:p><w:pPr><w:pStyle w:val=\"Heading{level}\"/></w:pPr><w:r><w:t>heading</w:t></w:r></w:p>";

    // Heading 1 to Heading n, each linked to its level of list 1.
    private static string HeadingStyles(int levels, int numId = 1) => string.Concat(Enumerable.Range(0, levels).Select(i =>
        $"<w:style w:type=\"paragraph\" w:styleId=\"Heading{i + 1}\"><w:name w:val=\"heading {i + 1}\"/>"
        + $"<w:pPr><w:numPr><w:ilvl w:val=\"{i}\"/><w:numId w:val=\"{numId}\"/></w:numPr></w:pPr></w:style>"));

    // A .docx of the body, the numbering and the styles.
    private static void Write(Stream stream, string numbering, string body, string styles)
    {
        using var document = WordprocessingDocument.Create(stream, DocumentFormat.OpenXml.WordprocessingDocumentType.Document);
        var main = document.AddMainDocumentPart();
        Feed(main, $"<w:document {W}><w:body>{body}</w:body></w:document>");
        Feed(main.AddNewPart<NumberingDefinitionsPart>(), $"<w:numbering {W}>{numbering}</w:numbering>");
        Feed(main.AddNewPart<StyleDefinitionsPart>(), $"<w:styles {W}>{styles}</w:styles>");

        static void Feed(OpenXmlPart part, string xml)
        {
            using var data = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            part.FeedData(data);
        }
    }

    /// <summary>The number of each paragraph of the body, as <see cref="DocxNumbering"/> counts them in order.</summary>
    private static List<string?> Labels(string numbering, string body, string styles = "")
    {
        using var stream = new MemoryStream();
        Write(stream, numbering, body, styles);
        stream.Position = 0;
        using var read = WordprocessingDocument.Open(stream, false);
        var counter = new DocxNumbering(read.MainDocumentPart!);
        return [.. read.MainDocumentPart!.Document!.Body!.Elements<Paragraph>().Select(counter.Label)];
    }

    /// <summary>The Markdown of the blocks that <see cref="DocxReader"/> reads from the body.</summary>
    private static List<string> Read(string numbering, string body, string styles = "")
    {
        var path = Path.Combine(Path.GetTempPath(), "markporto-numbering-" + Guid.NewGuid().ToString("N") + ".docx");
        try
        {
            using (var file = File.Create(path))
            {
                Write(file, numbering, body, styles);
            }

            return [.. DocxReader.Read(path).Select(b => b.Block.Markdown)];
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AListItemWithANumberThatMarkdownCannotShow_KeepsItsNumberAsText()
    {
        // 1-1. and 1-1-① are written after the list marker, so that they are not lost; a plain "2." is the marker itself.
        var numbering = Abstract(1, Level(0, "decimal", "%1.") + Level(1, "decimal", "%1-%2.")
            + Level(2, "decimalEnclosedCircle", "%1-%2-%3") + Level(3, "decimal", "%4)")) + Num(1, 1);

        var markdown = Read(numbering, Paragraph(1, 0) + Paragraph(1, 1) + Paragraph(1, 2) + Paragraph(1, 3) + Paragraph(1, 0));

        Assert.Equal(["1. text", "   1. 1-1. text", "      1. 1-1-① text", "         1. 1\\) text", "2. text"], markdown);
    }

    [Fact]
    public void HiddenText_IsNotWritten()
    {
        const string Hidden = "<w:rPr><w:vanish/></w:rPr>";
        var styles = "<w:style w:type=\"paragraph\" w:styleId=\"Secret\"><w:name w:val=\"Secret\"/>" + $"{Hidden}</w:style>";
        var body = $"<w:p><w:r><w:t xml:space=\"preserve\">Shown </w:t></w:r><w:r>{Hidden}<w:t>secret</w:t></w:r>"
            + "<w:r><w:t xml:space=\"preserve\"> text</w:t></w:r></w:p>"
            + $"<w:p><w:pPr>{Hidden}</w:pPr><w:r>{Hidden}<w:t>A hidden paragraph</w:t></w:r></w:p>"
            + "<w:p><w:pPr><w:pStyle w:val=\"Secret\"/></w:pPr><w:r><w:t>Hidden by its style</w:t></w:r></w:p>"
            + "<w:p><w:r><w:t>The last paragraph</w:t></w:r></w:p>";

        var markdown = Read(string.Empty, body, styles);

        Assert.Equal(["Shown  text", "The last paragraph"], markdown);
    }

    [Fact]
    public void Headings_OfDashesAndCircles_GoOnAfterALevelIsSkipped()
    {
        // The pattern 1. / 1-1. / 1-1-①. A "3-1-①" written before any "3-1." uses level 2: the next one is "3-2.".
        var numbering = Abstract(1, Level(0, "decimal", "%1.") + Level(1, "decimal", "%1-%2.")
            + Level(2, "decimalEnclosedCircle", "%1-%2-%3") + Level(3, "lowerLetter", "(%4)") + Level(4, "aiueoFullWidth", "%5"))
            + Num(1, 1);
        int[] levels = [1, 2, 3, 3, 2, 3, 1, 2, 3, 4, 4, 5, 5, 3, 1, 3, 3, 2];

        var labels = Labels(numbering, string.Concat(levels.Select(Heading)), HeadingStyles(5));

        Assert.Equal(["1.", "1-1.", "1-1-①", "1-1-②", "1-2.", "1-2-①", "2.", "2-1.", "2-1-①", "(a)", "(b)", "ア", "イ",
            "2-1-②", "3.", "3-1-①", "3-1-②", "3-2."], labels);
    }

    [Fact]
    public void ASectionBeforeAnyChapter_CountsTheChapterAsUsed()
    {
        // Word shows 第1節 (and 一.1.1) before any chapter, and the first chapter after them is then 第二章.
        var numbering = Abstract(1, Level(0, "japaneseCounting", "第%1章") + Level(1, "decimal", "第%2節")
            + Level(2, "decimal", "%1.%2.%3")) + Num(1, 1);
        int[] levels = [2, 3, 1, 3, 2, 3, 1];

        var labels = Labels(numbering, string.Concat(levels.Select(Heading)), HeadingStyles(3));

        Assert.Equal(["第1節", "一.1.1", "第二章", "二.1.1", "第2節", "二.2.1", "第三章"], labels);
    }

    [Fact]
    public void ALevelUsedBeforeTheLevelAboveIt_CountsTheLevelAboveFromItsStart()
    {
        var numbering = Abstract(1, Level(0, "decimal", "%1.", start: 3) + Level(1, "decimal", "%1.%2")) + Num(1, 1);

        var labels = Labels(numbering, Paragraph(1, 1) + Paragraph(1, 1) + Paragraph(1, 0) + Paragraph(1, 1));

        Assert.Equal(["3.1", "3.2", "4.", "4.1"], labels);
    }

    [Fact]
    public void LevelRestart_KeepsCountingWhereTheListSaysSo()
    {
        // Level 2 never starts again (0); level 3 starts again only after level 1.
        var numbering = Abstract(1, Level(0, "decimal", "%1.") + Level(1, "decimal", "%1.%2", restart: 0)
            + Level(2, "lowerRoman", "%3)", restart: 1)) + Num(1, 1);
        int[] levels = [1, 2, 3, 2, 3, 1, 2, 3, 3, 2, 3];

        var labels = Labels(numbering, string.Concat(levels.Select(Heading)), HeadingStyles(3));

        Assert.Equal(["1.", "1.1", "i)", "1.2", "ii)", "2.", "2.3", "i)", "ii)", "2.4", "iii)"], labels);
    }

    [Fact]
    public void ARestartedList_SharesTheCountOfItsDefinition()
    {
        // List 2 starts again at 1 (a "restart numbering" of Word); list 1 then goes on from the count they share.
        var numbering = Abstract(1, Level(0, "decimal", "%1.") + Level(1, "decimal", "%1-%2."))
            + Num(1, 1) + Num(2, 1, "<w:lvlOverride w:ilvl=\"0\"><w:startOverride w:val=\"1\"/></w:lvlOverride>");

        var labels = Labels(numbering, Paragraph(1, 0) + Paragraph(1, 1) + Paragraph(1, 0) + Paragraph(2, 0) + Paragraph(2, 1)
            + Paragraph(1, 0) + Paragraph(1, 1));

        Assert.Equal(["1.", "1-1.", "2.", "1.", "1-1.", "2.", "2-1."], labels);
    }

    [Fact]
    public void AListThatStartsADeeperLevelAgain_KeepsTheCountOfTheLevelsAbove()
    {
        var numbering = Abstract(1, Level(0, "decimal", "%1.") + Level(1, "lowerLetter", "%1.%2)"))
            + Num(1, 1) + Num(2, 1) + Num(3, 1, "<w:lvlOverride w:ilvl=\"1\"><w:startOverride w:val=\"5\"/></w:lvlOverride>");

        var labels = Labels(numbering, Paragraph(1, 0) + Paragraph(1, 1) + Paragraph(2, 0) + Paragraph(2, 1) + Paragraph(3, 1)
            + Paragraph(3, 1) + Paragraph(1, 0) + Paragraph(1, 1));

        Assert.Equal(["1.", "1.a)", "2.", "2.a)", "2.e)", "2.f)", "3.", "3.a)"], labels);
    }

    [Fact]
    public void AListOfAListStyle_HasTheLevelsOfTheStyle()
    {
        // The headings use list 2, whose definition only names the list style ListHead (numStyleLink); its levels are in list 1.
        var numbering = Abstract(1, Level(0, "decimal", "%1.") + Level(1, "decimal", "%1.%2.") + Level(2, "decimal", "%1.%2.%3."),
                "<w:styleLink w:val=\"ListHead\"/>")
            + Abstract(2, string.Empty, "<w:numStyleLink w:val=\"ListHead\"/>") + Num(1, 1) + Num(2, 2);
        var styles = HeadingStyles(3, numId: 2) + "<w:style w:type=\"numbering\" w:styleId=\"ListHead\"><w:name w:val=\"ListHead\"/>"
            + "<w:pPr><w:numPr><w:numId w:val=\"1\"/></w:numPr></w:pPr></w:style>";
        int[] levels = [1, 2, 2, 3, 1, 2];

        var labels = Labels(numbering, string.Concat(levels.Select(Heading)), styles);

        Assert.Equal(["1.", "1.1.", "1.2.", "1.2.1.", "2.", "2.1."], labels);
    }

    [Fact]
    public void AParagraphWhoseMarkIsHidden_IsNotCounted()
    {
        var numbering = Abstract(1, Level(0, "decimal", "%1.")) + Num(1, 1);

        var labels = Labels(numbering, Paragraph(1, 0) + Paragraph(1, 0, hidden: true) + Paragraph(1, 0));

        Assert.Equal(["1.", null, "2."], labels);
    }

    [Theory]
    [InlineData("decimalEnclosedParen", 1, "⑴")]
    [InlineData("decimalEnclosedParen", 20, "⒇")]
    [InlineData("decimalEnclosedParen", 21, "21")]
    [InlineData("decimalEnclosedFullstop", 1, "⒈")]
    [InlineData("decimalEnclosedFullstop", 20, "⒛")]
    [InlineData("decimalEnclosedCircle", 20, "⑳")]
    [InlineData("decimalEnclosedCircle", 21, "21")]
    [InlineData("decimalEnclosedCircleChinese", 10, "⑩")]
    [InlineData("decimalEnclosedCircleChinese", 11, "11")]
    [InlineData("ideographEnclosedCircle", 1, "㈠")]
    [InlineData("ideographEnclosedCircle", 11, "11")]
    [InlineData("aiueoFullWidth", 1, "ア")]
    [InlineData("aiueoFullWidth", 46, "ン")]
    [InlineData("aiueoFullWidth", 47, "ア")]
    [InlineData("aiueo", 21, "ﾅ")]
    [InlineData("irohaFullWidth", 20, "ネ")]
    [InlineData("irohaFullWidth", 43, "ヱ")]
    [InlineData("irohaFullWidth", 48, "ン")]
    [InlineData("iroha", 2, "ﾛ")]
    [InlineData("iroha", 43, "ヱ")]
    [InlineData("ideographTraditional", 1, "甲")]
    [InlineData("ideographTraditional", 10, "癸")]
    [InlineData("ideographTraditional", 11, "11")]
    [InlineData("ideographZodiac", 11, "戍")]
    [InlineData("ideographZodiac", 13, "13")]
    [InlineData("japaneseCounting", 10, "十")]
    [InlineData("japaneseCounting", 21, "二十一")]
    [InlineData("japaneseCounting", 100, "百")]
    [InlineData("japaneseCounting", 999, "九百九十九")]
    [InlineData("japaneseCounting", 1001, "千一")]
    [InlineData("japaneseCounting", 10000, "一万")]
    [InlineData("japaneseCounting", 100001, "十万一")]
    [InlineData("japaneseLegal", 10, "壱拾")]
    [InlineData("japaneseLegal", 95, "九拾伍")]
    [InlineData("japaneseLegal", 104, "壱百四")]
    [InlineData("japaneseLegal", 1001, "壱阡壱")]
    [InlineData("japaneseLegal", 10000, "壱萬")]
    [InlineData("japaneseDigitalTenThousand", 10, "一〇")]
    [InlineData("ideographDigital", 100, "一〇〇")]
    [InlineData("decimalFullWidth", 12, "１２")]
    [InlineData("lowerRoman", 4000, "mmmm")]
    [InlineData("upperLetter", 53, "AAA")]
    [InlineData("ordinal", 111, "111th")]
    [InlineData("ordinal", 21, "21st")]
    [InlineData("cardinalText", 21, "Twenty-one")]
    [InlineData("cardinalText", 101, "One hundred one")]
    [InlineData("ordinalText", 2, "Second")]
    [InlineData("ganada", 15, "가")]
    [InlineData("chosung", 3, "ㄷ")]
    [InlineData("hex", 20, "14")]
    [InlineData("numberInDash", 3, "- 3 -")]
    public void Format_WritesANumberAsWordDoes(string format, int value, string expected)
    {
        var numbering = Abstract(1, Level(0, format, "%1", start: value)) + Num(1, 1);

        Assert.Equal([expected], Labels(numbering, Paragraph(1, 0)));
    }
}
