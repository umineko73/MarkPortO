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

namespace MarkPortO.Core.Tests.Markdown;

/// <summary>FR-068: the page of HTML that the preview shows.</summary>
public class MarkdownHtmlTests
{
    [Fact]
    public void Render_WritesHeadingsTablesAndPictures()
    {
        var html = MarkdownHtml.Render("<!-- page: 1 -->\n\n![Page 1](images/page-001.png)\n\n# Title\n\n| a | b |\n|---|---|\n| 1 | 2<br>3 |\n", showImages: true);

        Assert.Contains(">Title</h1>", html);
        Assert.Contains("<th>a</th>", html);
        Assert.Contains("<td>2<br>3</td>", html);
        Assert.Contains("<img src=\"images/page-001.png\" alt=\"Page 1\" />", html);
        Assert.Contains("<base href=\"https://preview.local/\">", html);
        Assert.DoesNotContain("page: 1", html);
    }

    // The wide spaces that indent a line (an indented line of an Excel sheet) are shown, as in other Markdown viewers.
    [Fact]
    public void Render_KeepsTheWideSpacesAtTheStartOfAParagraph()
    {
        var html = MarkdownHtml.Render("Top\n\n　　Second\n\n```\n　code\n```\n");

        Assert.Contains("<p>　　Second</p>", html);
        Assert.Contains("　code", html); // a fenced code block is left as it is
        Assert.DoesNotContain("&amp;#x3000;", html);
    }

    [Fact]
    public void Render_LeavesOutALineThatIsOnlyAPicture_UnlessAskedToShowIt()
    {
        var html = MarkdownHtml.Render("![Page 1](images/page-001.png)\n\ntext with ![inline](a.png) picture\n");

        Assert.DoesNotContain("page-001.png", html);
        Assert.Contains("<img src=\"a.png\"", html);
    }

    // FR-133: a picture of the document on a line of its own (a floating picture, a picture of a slide) is shown; only the image of the page is left out.
    [Fact]
    public void Render_ShowsAPictureOfTheDocumentOnALineOfItsOwn()
    {
        var html = MarkdownHtml.Render("![Page 1](images/page-001.png)\n\nText\n\n![Company logo](pictures/page-001-1.png)\n\n![](pictures/page-001-2.jpg)\n");

        Assert.DoesNotContain("images/page-001.png", html);
        Assert.Contains("<img src=\"pictures/page-001-1.png\" alt=\"Company logo\"", html);
        Assert.Contains("<img src=\"pictures/page-001-2.jpg\"", html);
    }

    // FR-148: the raw HTML is not allowed, but the <img> of a picture of the document (with its width) is shown as that picture.
    [Fact]
    public void Render_ShowsAnImgTagOfAPictureOfTheDocumentWithItsWidth()
    {
        var html = MarkdownHtml.Render("Text\n\n<img src=\"pictures/page-001-1.png\" alt=\"A &quot;logo&quot;\" width=\"300\">\n");

        Assert.Contains("<img src=\"pictures/page-001-1.png\" width=\"300\" alt=\"A &quot;logo&quot;\"", html);
        Assert.DoesNotContain("&lt;img", html);
    }

    [Fact]
    public void Render_DoesNotLetTheTextOfADocumentRunOrReachOut()
    {
        var html = MarkdownHtml.Render("<script>alert(1)</script>\n\n<img src=\"https://evil.example/x.png\" onerror=\"alert(1)\">\n\n[link](https://evil.example)");

        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("<img src=\"https://evil", html);
        Assert.Contains("default-src 'none'", html);
        Assert.Contains("img-src https://preview.local data:", html);
    }

    [Fact]
    public void Render_ShowsTheMarksOfMergedCellsAsText()
    {
        var html = MarkdownHtml.Render("| a | b |\n|---|---|\n| c | < |\n| ^ | d |");

        Assert.Contains("<td>&lt;</td>", html);
        Assert.Contains("<td>^</td>", html);
    }

    [Fact]
    public void Render_AllowsOnlyTheOneScriptOfTheDiagrams_AndWritesNoScriptOfItsOwn()
    {
        var html = MarkdownHtml.Render("# T\n\n```mermaid\nflowchart LR\n  A --> B\n```\n\n<script>alert(1)</script>\n");

        Assert.Contains("script-src https://mermaid.local/mermaid.min.js", html);
        Assert.DoesNotContain("script-src 'unsafe-inline'", html);
        Assert.DoesNotContain("<script", html); // the text of a page cannot bring a script
        Assert.Contains("<pre class=\"mermaid\">flowchart LR", html); // the preview draws this block with the library
    }

    [Fact]
    public void TheImages_AreAsWideAsTheTextAtFullZoom_SoTheyFollowTheTextBothWays()
    {
        var html = MarkdownHtml.Render("![Logo](pictures/page-001-1.png)", zoom: 0.7);

        Assert.Contains("--z:0.7", html);
        Assert.Contains("img{max-width:calc(100vw * var(--z) - 32px)}", html);
        Assert.Contains("--z:1}", MarkdownHtml.Render("text"));
        Assert.Contains("'--z','0.5'", MarkdownHtml.ZoomScript(0.5));
    }

    // FR-200: the LaTeX that MarkPortO writes (the Markdown of a real conversion with --math latex --table-style html) is shown as it is
    // written: no character of it is lost in a paragraph or in a cell of an HTML table. The preview does not typeset it.
    [Fact]
    public void Render_ShowsTheLatexAsWritten_InAParagraphAndInAnHtmlTable()
    {
        const string markdown = "<!-- page: 1 -->\n\n速度 $y=\\frac{a}{b}$ です。\n\n$$\\alpha x+\\left\\langle a\\right\\rangle x$$\n\n"
            + "<table>\n<tbody>\n<tr><td>行列</td><td>集合</td><td>和</td><td>文字</td></tr>\n"
            + "<tr><td>$\\begin{matrix} a &amp; b \\\\ c &amp; d \\end{matrix}$</td><td>$\\{x\\vert x\\gt 0\\}$</td>"
            + "<td>$\\sum\\limits_{i=1}^{n}{a_{i}}$</td><td>価格は\\$5と\\$10</td></tr>\n</tbody>\n</table>\n\n費用は\\$100です。\n";

        var html = MarkdownHtml.Render(markdown);

        Assert.Contains("y=\\frac{a}{b}", html, StringComparison.Ordinal);
        Assert.Contains("\\alpha x+\\left\\langle a\\right\\rangle x", html, StringComparison.Ordinal);
        Assert.Contains("\\begin{matrix} a &amp; b \\\\ c &amp; d \\end{matrix}", html, StringComparison.Ordinal);
        Assert.Contains("\\{x\\vert x\\gt 0\\}", html, StringComparison.Ordinal);
        Assert.Contains("\\sum\\limits_{i=1}^{n}{a_{i}}", html, StringComparison.Ordinal);
        Assert.Contains("価格は\\$5と\\$10", html, StringComparison.Ordinal);
        Assert.Contains("<table>", html, StringComparison.Ordinal);
        Assert.Contains("費用は$100です。", html, StringComparison.Ordinal); // the escape of Markdown is read in a paragraph
    }
}
