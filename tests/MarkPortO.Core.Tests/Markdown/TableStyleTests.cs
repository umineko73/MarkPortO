// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 umineko73

using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Markdown;

namespace MarkPortO.Core.Tests.Markdown;

/// <summary>FR-160: the tables that MarkPortO reads are written as notePM tables (the default), plain pipe tables or HTML tables.</summary>
public class TableStyleTests
{
    private const string L = MarkdownText.MergedLeft;
    private const string U = MarkdownText.MergedUp;

    private static string Table(string[][] rows, bool hasHeader = true) => MarkdownText.Table(rows.Select(r => (IReadOnlyList<string>)r).ToList(), hasHeader);

    private static string Pipe(string table) => MarkdownText.ResolveMarks(table, TableStyle.Pipe);

    private static string Html(string table) => MarkdownText.ResolveMarks(table, TableStyle.Html);

    // ---- the default is what every earlier version wrote

    [Fact]
    public void NotePm_IsExactlyTheOutputOfEveryEarlierVersion()
    {
        var table = Table([["H1", "H2", "H3"], ["a", L, "c"], [U, "e", L], ["x", "y", "z"]]);

        var expected = "| H1 | H2 | H3 |\n|---|---|---|\n| a | < | c |\n| ^ | e | < |\n| x | y | z |";
        Assert.Equal(expected, MarkdownText.ResolveMarks(table));
        Assert.Equal(expected, MarkdownText.ResolveMarks(table, TableStyle.NotePm));
    }

    [Fact]
    public void ADocumentFromBeforeTheSetting_IsWrittenInTheNotePmStyle()
    {
        var old = JsonDefaults.Deserialize<DocumentRecord>("{\"docId\":\"d0001\"}")!;
        Assert.Equal(TableStyle.NotePm, old.TableStyle);
        Assert.Equal(TableStyle.NotePm, JsonDefaults.Deserialize<OptionsSnapshot>("{}")!.TableStyle);
        Assert.Equal("html", JsonDefaults.Deserialize<DocumentRecord>("{\"tableStyle\":\"html\"}")!.TableStyle.ToString().ToLowerInvariant());
        Assert.Contains("\"tableStyle\": \"pipe\"", JsonDefaults.Serialize(new DocumentRecord { TableStyle = TableStyle.Pipe }));
    }

    // ---- plain pipe tables

    [Fact]
    public void Pipe_AHorizontalMerge_RepeatsTheValueInTheCellsItCovers()
    {
        Assert.Equal("| H1 | H2 | H3 |\n|---|---|---|\n| a | a | c |", Pipe(Table([["H1", "H2", "H3"], ["a", L, "c"]])));
    }

    [Fact]
    public void Pipe_AVerticalMerge_RepeatsTheValueInTheCellsBelow()
    {
        Assert.Equal("| H1 | H2 |\n|---|---|\n| a | b |\n| a | c |\n| a | d |", Pipe(Table([["H1", "H2"], ["a", "b"], [U, "c"], [U, "d"]])));
    }

    [Fact]
    public void Pipe_ARectangularMerge_FillsEveryCellItCovers()
    {
        var table = Table([["H1", "H2", "H3"], ["v", L, "q"], [U, U, "r"], ["s", "t", "u"]]);

        Assert.Equal("| H1 | H2 | H3 |\n|---|---|---|\n| v | v | q |\n| v | v | r |\n| s | t | u |", Pipe(table));
    }

    [Fact]
    public void Pipe_AnEmptyCell_StaysEmpty_AndIsNotTakenForAMerge()
    {
        Assert.Equal("| H1 | H2 | H3 |\n|---|---|---|\n| a |  | c |", Pipe(Table([["H1", "H2", "H3"], ["a", "", "c"]])));
    }

    [Fact]
    public void Pipe_ATableWithNoMergedCell_IsTheSameAsTheNotePmStyle()
    {
        var table = Table([["H1", "H2"], ["a", "b|c"], ["<", "^"]]);

        Assert.Equal(MarkdownText.ResolveMarks(table), Pipe(table));
    }

    [Fact]
    public void Pipe_ATableWithNoHeader_KeepsItsEmptyHeaderRow_AndMergesTheRows()
    {
        var table = Table([["a", L], [U, "d"]], hasHeader: false);

        Assert.Equal("|  |  |\n|---|---|\n| a | a |\n| a | d |", Pipe(table));
    }

    [Fact]
    public void Pipe_AMergeThatTouchesTheHeaderRow_IsTheRepeatedValueOfTheHeader_AsInEveryStyle()
    {
        var table = Table([["H", L, "X"], ["V", U, U], ["a", "b", "c"]]);

        Assert.Equal("| H | H | X |\n|---|---|---|\n| V | H | X |\n| a | b | c |", Pipe(table));
        Assert.Equal(Pipe(table), MarkdownText.ResolveMarks(table));
        Assert.Contains("<th>H</th><th>H</th><th>X</th>", Html(table));
    }

    [Fact]
    public void Pipe_AMarkWithNoMergedCellBeforeIt_IsEmpty_AndIsNotCopiedFromTheHeader()
    {
        // The second part of a table that is cut at a page break: the merged cell is on the page before.
        var part = "| Head | Name |\n|---|---|\n| " + U + " | next |\n| x | y |";

        Assert.Equal("| Head | Name |\n|---|---|\n|  | next |\n| x | y |", Pipe(part));
        var html = Html(part);
        Assert.DoesNotContain("rowspan", html, StringComparison.Ordinal);
        Assert.Contains("<tr><td></td><td>next</td></tr>", html);
    }

    // ---- HTML tables

    [Fact]
    public void Html_AMergedCell_IsOneCellWithColspanAndRowspan()
    {
        var table = Table([["H1", "H2", "H3"], ["v", L, "q"], [U, U, "r"], ["s", "t", "u"]]);

        var html = Html(table);

        Assert.Equal(
            "<table>\n<thead>\n<tr><th>H1</th><th>H2</th><th>H3</th></tr>\n</thead>\n<tbody>\n"
            + "<tr><td rowspan=\"2\" colspan=\"2\">v</td><td>q</td></tr>\n<tr><td>r</td></tr>\n<tr><td>s</td><td>t</td><td>u</td></tr>\n"
            + "</tbody>\n</table>",
            html);
        Assert.DoesNotContain("\n\n", html, StringComparison.Ordinal); // a blank line would end the HTML block
    }

    [Fact]
    public void Html_HorizontalAndVerticalMerges_AreColspanAndRowspan()
    {
        var html = Html(Table([["H1", "H2", "H3"], ["a", L, L], ["b", "c", "d"], ["e", "f", "g"], [U, "h", "i"]]));

        Assert.Contains("<tr><td colspan=\"3\">a</td></tr>", html);
        Assert.Contains("<tr><td rowspan=\"2\">e</td><td>f</td><td>g</td></tr>\n<tr><td>h</td><td>i</td></tr>", html);
        Assert.DoesNotContain("<td>e</td>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Html_ATableWithNoHeader_HasNoHead()
    {
        var html = Html(Table([["a", L], [U, U]], hasHeader: false));

        Assert.DoesNotContain("<thead>", html, StringComparison.Ordinal);
        Assert.Equal("<table>\n<tbody>\n<tr><td rowspan=\"2\" colspan=\"2\">a</td></tr>\n<tr></tr>\n</tbody>\n</table>", html);
    }

    [Fact]
    public void Html_AnEmptyCell_IsAnEmptyCell()
    {
        Assert.Contains("<tr><td>a</td><td></td><td>c</td></tr>", Html(Table([["H1", "H2", "H3"], ["a", "", "c"]])));
    }

    [Fact]
    public void Html_MarksThatDoNotMakeRectangles_AreNotMerged_AndNoCellTakesAnotherValue()
    {
        // The mark at the second column of the second row would join the merged cell of the first column and the cell of its own.
        var rows = Table([["H1", "H2", "H3"], ["a", "b", "c"], [U, L, "d"]]);
        var html = Html(rows);

        // The left mark of the last row has no merged cell that makes a rectangle with the cell above it: nothing is merged, and the
        // cells that the marks stand for are empty (the structure is not guessed).
        Assert.DoesNotContain("span", html, StringComparison.Ordinal);
        Assert.Contains("<tr><td>a</td><td>b</td><td>c</td></tr>\n<tr><td></td><td></td><td>d</td></tr>", html);
    }

    // ---- the text of the cells is not changed

    [Fact]
    public void ACellThatReallyIsALessThanOrACaret_IsNotAMergeMark_InAnyStyle()
    {
        var table = Table([["H1", "H2"], ["<", "^"], ["a", L]]);

        // A cell that is only "<" or "^" is written with a backslash by Table() in every style; the pipe style shows it so too.
        Assert.Contains("| \\< | \\^ |", MarkdownText.ResolveMarks(table));
        Assert.Contains("| \\< | \\^ |\n| a | a |", Pipe(table));
        var html = Html(table);
        Assert.Contains("<td>&lt;</td><td>^</td>", html);
        Assert.Contains("<td colspan=\"2\">a</td>", html);
    }

    [Fact]
    public void PipesAndBackslashes_StayAsTheyAre()
    {
        var table = Table([["H1", "H2"], ["a|b", "C:\\dir\\file"], ["x", L]]);

        Assert.Contains("| a\\|b | C:\\dir\\file |", Pipe(table));
        var html = Html(table);
        Assert.Contains("<td>a|b</td><td>C:\\dir\\file</td>", html);
    }

    [Fact]
    public void CodeBoldItalicAndLineBreaks_AreWrittenForTheStyle()
    {
        var code = CodeText.Wrap("x|y");
        var bold = TextEmphasis.Bold("strong") + " and " + TextEmphasis.Italic("slanted");
        var table = Table([["H1", "H2"], [code, bold + "\nnext line"], ["a", L]]);

        var pipe = Pipe(table);
        Assert.Contains("| `x\\|y` | **strong** and *slanted*<br>next line |", pipe);
        var html = Html(table);
        Assert.Contains("<td><code>x|y</code></td><td><strong>strong</strong> and <em>slanted</em><br>next line</td>", html);
        Assert.DoesNotContain(TextEmphasis.BoldMark, html);
        Assert.DoesNotContain(CodeText.CodeMark, html);
    }

    [Fact]
    public void Html_BoldInsideItalic_NestsProperly()
    {
        var cell = TextEmphasis.Italic("one " + TextEmphasis.Bold("two") + " three") + TextEmphasis.Bold(" four");
        var html = Html(Table([["H"], [cell]]));

        Assert.Contains("<td><em>one <strong>two</strong> three</em> <strong>four</strong></td>", html);
    }

    [Fact]
    public void LinksAndPictures_ArePartOfTheCell()
    {
        var table = Table([["H1", "H2"],
            ["[the *site*](https://example.com/a?b=1&c=2)", "![a picture](pictures/page-001-1.png)"],
            ["<img src=\"pictures/page-001-2.jpg\" alt=\"logo\" width=\"217\">", L]]);

        var html = Html(table);

        Assert.Contains("<a href=\"https://example.com/a?b=1&amp;c=2\">the *site*</a>", html);
        Assert.Contains("<img src=\"pictures/page-001-1.png\" alt=\"a picture\">", html);
        Assert.Contains("<img src=\"pictures/page-001-2.jpg\" alt=\"logo\" width=\"217\">", html);
        Assert.Contains("[the *site*](https://example.com/a?b=1&c=2)", Pipe(table));
    }

    [Fact]
    public void SpecialCharacters_AreReferencesInAnHtmlCell()
    {
        var html = Html(Table([["H"], ["a < b && c > d &lt;!-- \"q\""]]));

        Assert.Contains("<td>a &lt; b &amp;&amp; c &gt; d &lt;!-- \"q\"</td>", html);
    }

    [Fact]
    public void AnEscapedCharacterOfTheMarkdown_IsTheCharacterInAnHtmlCell()
    {
        var html = Html(Table([["H"], ["# not a heading"], ["1. not a list"], ["> not a quote"]]));

        Assert.Contains("<td># not a heading</td>", html);
        Assert.Contains("<td>1. not a list</td>", html);
        Assert.Contains("<td>&gt; not a quote</td>", html);
    }

    // ---- what is not a table of MarkPortO is not changed

    [Fact]
    public void TextAroundATable_AndTablesThatAreNotOfMarkPortO_AreNotChanged()
    {
        var own = Table([["H1", "H2"], ["a", L]]);
        var text = "# Title\n\nA line with < and ^ and a | pipe.\n\n" + own + "\n\n| x | y |\n| - | - |\n| 1 | 2 |\n\nThe end <b>bold</b>.";

        var html = Html(text);
        var pipe = Pipe(text);

        foreach (var result in new[] { html, pipe })
        {
            Assert.StartsWith("# Title\n\nA line with < and ^ and a | pipe.\n\n", result, StringComparison.Ordinal);
            Assert.EndsWith("\n\n| x | y |\n| - | - |\n| 1 | 2 |\n\nThe end <b>bold</b>.", result, StringComparison.Ordinal);
        }

        Assert.Contains("<table>", html);
        Assert.Contains("| a | a |", pipe);
    }

    [Fact]
    public void ATableAtTheStartAndEndOfTheText_KeepsTheLinesAroundIt()
    {
        var text = "\n" + Table([["H"], ["a"]]) + "\n";

        Assert.StartsWith("\n<table>", Html(text), StringComparison.Ordinal);
        Assert.EndsWith("</table>\n", Html(text), StringComparison.Ordinal);
    }

    // ---- the whole document

    private static DocumentRecord Document(TableStyle style, params Block[] blocks) => new()
    {
        DocId = "d0001",
        SourcePath = "D:\\in\\book.docx",
        OutputFolder = "D:\\out\\book",
        Kind = DocumentKind.Docx,
        MarkdownLanguage = "en",
        Step1 = StepStatus.Done,
        Step2 = StepStatus.NotApplicable,
        Step3 = StepStatus.NotApplicable,
        TableStyle = style,
        Pages = [new PageRecord { Index = 1, SourceLabel = "page 1" }, new PageRecord { Index = 2, SourceLabel = "page 2" }],
        Blocks = [.. blocks],
    };

    private static Block TableBlock(string markdown, int page, int? joinedTo = null) =>
        new() { Kind = BlockKind.Table, Markdown = markdown, PageIndex = page, JoinedToPage = joinedTo };

    [Fact]
    public void Render_TheDefaultStyle_IsTheSameWhetherOrNotItIsNamed()
    {
        var blocks = new[] { new Block { Kind = BlockKind.Paragraph, Markdown = "Intro", PageIndex = 1 },
            TableBlock(Table([["H1", "H2"], ["a", L], [U, "d"]]), 1) };
        var unnamed = new DocumentRecord { TableStyle = default };

        var markdown = MarkdownRenderer.Render(Document(TableStyle.NotePm, blocks));

        Assert.Contains("| a | < |\n| ^ | d |", markdown);
        Assert.Contains("(the notePM style)", markdown);
        Assert.Equal(TableStyle.NotePm, unnamed.TableStyle);
        Assert.Equal(markdown, MarkdownRenderer.Render(Document(default, blocks)));
    }

    [Fact]
    public void Render_ThePipeStyle_HasNoMarkAndANoteThatSaysSo()
    {
        var markdown = MarkdownRenderer.Render(Document(TableStyle.Pipe, TableBlock(Table([["H1", "H2"], ["a", L], [U, "d"]]), 1)));

        Assert.Contains("| a | a |\n| a | d |", markdown);
        Assert.DoesNotContain("(the notePM style)", markdown, StringComparison.Ordinal);
        Assert.Contains("each cell that a merged cell covers has the value of the merged cell", markdown);
        Assert.DoesNotContain(L + U, markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_TheHtmlStyle_WritesATableForEachTable_AndTheNoteSaysSo()
    {
        var ja = Document(TableStyle.Html, TableBlock(Table([["H1", "H2"], ["a", L], [U, U]]), 1));
        var markdown = MarkdownRenderer.Render(ja);

        Assert.Contains("<table>\n<thead>", markdown);
        Assert.Contains("<td rowspan=\"2\" colspan=\"2\">a</td>", markdown);
        Assert.Contains("a merged cell is one cell with `rowspan` and `colspan`", markdown);
        ja.MarkdownLanguage = "ja";
        Assert.Contains("結合セルは `rowspan` と `colspan` のある1つのセルにする", MarkdownRenderer.Render(ja));
    }

    [Fact]
    public void Render_ATableOverTwoPages_IsOneTable_AndTheMergedCellContinuesAcrossThePageBreak()
    {
        // A merge cannot go over the page break (Table() repeats the value of the header where a part starts with a mark: that is the
        // same in every style); the merges inside each part, and the join of the parts, are kept.
        var partA = TableBlock(Table([["Head", "Name"], ["a", "one"], [U, "two"]]), 1);
        var partB = TableBlock(Table([["Head", "Name"], ["x", L], ["y", "four"]]), 2, joinedTo: 1);

        var notePm = MarkdownRenderer.Render(Document(TableStyle.NotePm, partA, partB));
        Assert.Contains("| a | one |\n| ^ | two |\n| x | < |\n| y | four |", notePm);
        var pipe = MarkdownRenderer.Render(Document(TableStyle.Pipe, partA, partB));
        Assert.Contains("| a | one |\n| a | two |\n| x | x |\n| y | four |", pipe);
        var html = MarkdownRenderer.Render(Document(TableStyle.Html, partA, partB));
        Assert.Equal(1, html.Split("<table>").Length - 1);
        Assert.Contains("<tr><td rowspan=\"2\">a</td><td>one</td></tr>\n<tr><td>two</td></tr>\n<tr><td colspan=\"2\">x</td></tr>\n<tr><td>y</td><td>four</td></tr>", html);
        Assert.Contains("The rows of this table are joined to the table on page 1.", html);
    }

    [Fact]
    public void Render_ABlockOfCode_IsNotATable_WhateverItsLinesLookLike()
    {
        var code = CodeText.Wrap("x");
        var fenced = "```\n| a | b |\n|---|---|\n| 1 | " + L + " |\n```";
        var block = new Block { Kind = BlockKind.Paragraph, Markdown = fenced, PageIndex = 1 };
        Assert.True(CodeText.IsBlock(fenced));

        var html = MarkdownRenderer.Render(Document(TableStyle.Html, block));

        Assert.DoesNotContain("<table>", html, StringComparison.Ordinal);
        Assert.Contains("| 1 | < |", html);
        Assert.NotNull(code);
    }

    [Fact]
    public void Render_TheTextOfTheVlmIsNotChanged_ButTheTablesOfStep1ThatReplaceItFollowTheStyle()
    {
        var document = Document(TableStyle.Html, TableBlock(Table([["H1", "H2"], ["a", L]]), 1));
        document.Step3 = StepStatus.Done;
        document.Step1Tables = Step1TablesMode.Replace;
        document.Pages[0].Step3 = PageStep3Status.Done;
        document.Pages[0].VlmText = "Intro with < and ^\n\n| x | y |\n|---|---|\n| 1 | 2 |\n\nTail | with a pipe";

        var markdown = MarkdownRenderer.RenderVlm(document);

        Assert.Contains("Intro with < and ^", markdown);
        Assert.Contains("Tail | with a pipe", markdown);
        // The VLM text is worked on line by line: an HTML table is a plain pipe table there.
        Assert.Contains("| a | a |", markdown);
        Assert.DoesNotContain("<table", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("| x | y |", markdown, StringComparison.Ordinal);

        document.TableStyle = TableStyle.Pipe;
        Assert.Contains("| a | a |", MarkdownRenderer.RenderVlm(document));
        document.TableStyle = TableStyle.NotePm;
        Assert.Contains("| a | < |", MarkdownRenderer.RenderVlm(document));
    }

    [Fact]
    public void Chunks_NeverHaveAnHtmlTable_AndTheNotePmChunksAreAsBefore()
    {
        var blocks = new[] { new Block { Kind = BlockKind.Heading, Markdown = "# Title", PageIndex = 1 },
            TableBlock(Table([["H1", "H2"], ["a", L], [U, "d"]]), 1) };

        var notePm = ChunkBuilder.Build(Document(TableStyle.NotePm, blocks));
        var pipe = ChunkBuilder.Build(Document(TableStyle.Pipe, blocks));
        var html = ChunkBuilder.Build(Document(TableStyle.Html, blocks));

        Assert.Contains("| a | < |\n| ^ | d |", Assert.Single(notePm, c => c.Text.Contains("H1", StringComparison.Ordinal)).Text);
        Assert.Contains("| a | a |\n| a | d |", Assert.Single(pipe, c => c.Text.Contains("H1", StringComparison.Ordinal)).Text);
        Assert.Equal(pipe.Select(c => c.Text), html.Select(c => c.Text));
        Assert.DoesNotContain(html, c => c.Text.Contains("<table", StringComparison.Ordinal));
    }

    [Fact]
    public void TheTextSentToTheVlm_IsAlwaysTheNotePmText()
    {
        var table = Table([["H1", "H2"], ["a", L]]);

        // The callers of the VLM text use the plain call: the style of the document does not reach them.
        Assert.Equal("| H1 | H2 |\n|---|---|\n| a | < |", MarkdownText.ResolveMarks(table));
        Assert.Equal(table, Html("x\n" + table).Split('\n', 2)[0] == "x" ? table : string.Empty);
    }

    // ---- the page of the preview

    [Fact]
    public void Preview_ShowsATableOfMarkPortO_AndStillShowsOtherHtmlAsText()
    {
        var table = Html(Table([["H1", "H2"], ["a", L], [U, U], ["<b>x</b>", "[t](https://example.com/)"]]));

        var page = MarkdownHtml.Render("# Title\n\n" + table + "\n\nAfter");

        Assert.Contains("<table>", page);
        Assert.Contains("<td rowspan=\"2\" colspan=\"2\">a</td>", page);
        Assert.Contains("<td>&lt;b&gt;x&lt;/b&gt;</td>", page);
        Assert.Contains("<a href=\"https://example.com/\">t</a>", page);
        Assert.DoesNotContain("MPTABLE", page, StringComparison.Ordinal);
        Assert.Contains(">After</p>", page);
    }

    [Theory]
    [InlineData("<table>\n<tr><td onclick=\"x()\">a</td></tr>\n</table>")]
    [InlineData("<table>\n<tr><td><script>alert(1)</script></td></tr>\n</table>")]
    [InlineData("<table>\n<tr><td><a href=\"javascript:alert(1)\">a</a></td></tr>\n</table>")]
    [InlineData("<table>\n<tr><td><img src=\"https://example.com/a.png\" alt=\"\"></td></tr>\n</table>")]
    [InlineData("<table>\n<tr><td><img src=\"pictures/../../x.png\" alt=\"\"></td></tr>\n</table>")]
    [InlineData("<table>\n<tr><td><iframe src=\"https://example.com/\"></iframe></td></tr>\n</table>")]
    [InlineData("<table>\n<tr><td>unclosed</tr>\n</table>")]
    [InlineData("<table style=\"x\">\n<tr><td>a</td></tr>\n</table>")]
    public void Preview_APageThatIsNotATableOfMarkPortO_IsShownAsText(string html)
    {
        var page = MarkdownHtml.Render(html + "\n");

        Assert.DoesNotContain("<td", page, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", page, StringComparison.Ordinal);
        Assert.DoesNotContain("<iframe", page, StringComparison.Ordinal);
        Assert.Contains("&lt;", page);
    }

    [Fact]
    public void Preview_APipeTableOfTheExpandedStyle_IsAnOrdinaryTable()
    {
        var page = MarkdownHtml.Render(Pipe(Table([["H1", "H2"], ["a", L]])));

        Assert.Contains("<td>a</td>", page);
        Assert.DoesNotContain("<td>&lt;</td>", page, StringComparison.Ordinal);
    }
}
