// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 umineko73

using MarkPortO.Core.Markdown;

namespace MarkPortO.Core.Tests.Markdown;

public class HtmlTablePreviewRegressionTests
{
    private const string Table = "<table>\n<tr><td>cell</td></tr>\n</table>";

    [Fact]
    public void DuplicateAttributes_AreShownAsTextWithoutThrowing()
    {
        var html = MarkdownHtml.Render("<table>\n<tr><td colspan=\"2\" colspan=\"3\">cell</td></tr>\n</table>");
        Assert.Contains("&lt;table&gt;", html);
    }

    [Fact]
    public void LiteralTextMatchingAnInternalPlaceholder_IsPreserved()
    {
        var html = MarkdownHtml.Render("MPTABLE0MARK\n\n" + Table);
        Assert.Contains("<p>MPTABLE0MARK</p>", html);
        Assert.Contains("<table>", html);
    }

    [Fact]
    public void FencedHtmlExample_IsPreservedAsCode()
    {
        var html = MarkdownHtml.Render("```html\n" + Table + "\n```");
        Assert.Contains("&lt;table&gt;", html);
        Assert.DoesNotContain("MPTABLE0MARK", html);
    }

    [Theory]
    [InlineData("~~~\n" + Table + "\n~~~")]
    [InlineData("````\n" + Table + "\n````")]
    [InlineData("Text\n\n    <table>\n    <tr><td>cell</td></tr>\n    </table>\n")]
    [InlineData("`\n" + Table + "\n`")]
    public void AnHtmlTableInAnyKindOfCode_IsNotATable(string markdown)
    {
        var html = MarkdownHtml.Render(markdown);

        Assert.DoesNotContain("<table>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<td>cell</td>", html, StringComparison.Ordinal);
        Assert.Contains("&lt;table&gt;", html);
        Assert.Contains("cell", html);
    }

    [Fact]
    public void ARealTable_AndACodeExampleOfOne_AreEachWhatTheyAre()
    {
        var html = MarkdownHtml.Render(Table + "\n\n```html\n" + Table + "\n```\n\nMPTABLE0x0x\n\nMPBR");

        Assert.Equal(1, html.Split("<table>").Length - 1);
        Assert.Contains("&lt;table&gt;", html);
        Assert.Contains("<p>MPTABLE0x0x</p>", html);
        Assert.Contains("<p>MPBR</p>", html);
    }

    [Fact]
    public void TheTableAndTheCodeAreFoundWithWindowsLineEndings()
    {
        var html = MarkdownHtml.Render((Table + "\n\n```html\n" + Table + "\n```\n").Replace("\n", "\r\n"));

        Assert.Equal(1, html.Split("<table>").Length - 1);
        Assert.Contains("&lt;table&gt;", html);
    }

    [Fact]
    public void ALiteralWordOfTheBreakToken_IsNotTurnedIntoABreak()
    {
        var html = MarkdownHtml.Render("a MPBRMARK b <br> c");

        Assert.Contains("MPBRMARK", html);
        Assert.Contains("<br>", html);
    }

    [Fact]
    public void BackticksInTheCellsOfATable_AreItsText_AndTheTableIsStillATable()
    {
        // Two backticks in different cells look like a code span to a reader of the paragraph; they are the text of the cells.
        var html = MarkdownHtml.Render("<table>\n<tr><td>a ` b</td></tr>\n<tr><td>c ` d</td></tr>\n</table>");

        Assert.Contains("<table>", html);
        Assert.Contains("<td>a ` b</td>", html);
    }
}
