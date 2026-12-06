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

using System.Net;
using System.Text.RegularExpressions;
using Markdig;

namespace MarkPortO.Core.Markdown;

/// <summary>
/// Turns the Markdown of a page into a page of HTML for the preview (FR-068). The page has no script of its own, no outside address and
/// no link that can be followed: its pictures are looked up under <see cref="Host"/>, which the preview maps to the folder of the document.
/// The only script that it may load is <see cref="MermaidScript"/>, which the preview starts when the page has a Mermaid block (FR-083).
/// </summary>
public static partial class MarkdownHtml
{
    /// <summary>The name that the preview maps to the output folder of the document, so that <c>images/page-001.png</c> is found.</summary>
    public const string Host = "preview.local";

    /// <summary>The name that the preview maps to the folder of the program that holds Mermaid (FR-083).</summary>
    public const string MermaidHost = "mermaid.local";

    /// <summary>The one script that the pages may load: the diagram library, from the folder of the program.</summary>
    public const string MermaidScript = "https://" + MermaidHost + "/mermaid.min.js";

    // A line break in a table cell is written as <br>; the raw HTML of the text is not allowed, so it is put back after the conversion.
    // The words that stand for it (and for a table, below) carry a number that is new for every page and is not in the text, so that the
    // text of the user can never be taken for them.
    private const string BreakWord = "MPBR";

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .UseSoftlineBreakAsHardlineBreak() // a line break inside a paragraph is shown as a line break (the Markdown itself is not changed)
        .DisableHtml()
        .Build();

    [GeneratedRegex("<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex Comment();

    // An HTML table that MarkPortO writes (FR-160): <table> on a line of its own to </table> on a line of its own.
    [GeneratedRegex(@"^<table>[ \t]*\r?\n.*?\r?\n</table>[ \t]*\r?$", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex HtmlTable();

    // The spans of the code of the text (a block of code, indented or fenced, and code in a line), as Markdig reads them: an HTML table
    // that is an example in code is code, not a table.
    // Code in a line counts only where it starts before the table (the table is inside it): a pair of backticks inside the table is the
    // text of its cells.
    private static List<(int Start, int End, bool Block)> CodeSpans(string markdown)
    {
        var spans = new List<(int, int, bool)>();
        foreach (var node in Markdig.Syntax.MarkdownObjectExtensions.Descendants(Markdig.Markdown.Parse(markdown, Pipeline)))
        {
            if (node is Markdig.Syntax.CodeBlock or Markdig.Syntax.Inlines.CodeInline)
            {
                spans.Add((node.Span.Start, node.Span.End, node is Markdig.Syntax.CodeBlock));
            }
        }

        return spans;
    }

    // A word that is not in the text: the token of this page.
    private static string FreshWord(string markdown, string prefix)
    {
        while (true)
        {
            var word = prefix + Guid.NewGuid().ToString("N")[..12];
            if (!markdown.Contains(word, StringComparison.OrdinalIgnoreCase))
            {
                return word;
            }
        }
    }

    // A line that is only the image of the page (images/page-001.png). A picture of the document (pictures/, FR-133) on a line of its own
    // stays.
    [GeneratedRegex(@"^[ 	]*!?\[[^\]]*\]\(images/[^)]*\)[ 	]*$", RegexOptions.Multiline)]
    private static partial Regex ImageLine();

    // The picture of the document that PictureFiles writes with its width: <img src="pictures/page-001-1.png" alt="text" width="300">.
    [GeneratedRegex("""<img src="(pictures/[^"\s)]*)" alt="([^"]*)" width="(\d+)">""")]
    private static partial Regex SizedPicture();

    /// <summary>
    /// The wide spaces (U+3000) at the start of a line, which indent it (an indented line of an Excel sheet), are written as character
    /// references: Markdig strips the white space at the start of a paragraph, also these, but not a reference, which it reads later.
    /// The lines of a fenced code block are left as they are.
    /// </summary>
    private static string KeepLeadingWideSpaces(string text)
    {
        if (!text.Contains('　', StringComparison.Ordinal))
        {
            return text;
        }

        var lines = text.Split('\n');
        var fenced = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal)
                || line.TrimStart().StartsWith("~~~", StringComparison.Ordinal))
            {
                fenced = !fenced;
                continue;
            }

            var count = 0;
            while (!fenced && count < line.Length && line[count] == '　')
            {
                count++;
            }

            if (count > 0)
            {
                lines[i] = string.Concat(Enumerable.Repeat("&#x3000;", count)) + line[count..];
            }
        }

        return string.Join('\n', lines);
    }

    /// <summary>
    /// The page of HTML. The comments of the Markdown (page, sheet, VLM marks) are not shown. A line that is only the image of the page is
    /// left
    /// out unless <paramref name="showImages"/> is set: the preview shows the image of the page beside the text. <paramref name="zoom"/> is
    /// the zoom
    /// of the pane: an image is as wide as the text is at 100% (not as the pane is now), so it gets smaller and larger with the text, also
    /// wider than the
    /// pane when it is zoomed in (FR-147). The page keeps the zoom in <c>--z</c> (<see cref="ZoomScript"/> changes it).
    /// </summary>
    public static string Render(string markdown, bool showImages = false, double zoom = 1.0)
    {
        // The tables of MarkPortO in HTML are taken out first (the raw HTML of the text is not allowed) and put back, made safe, after the
        // conversion; a table that is not one of MarkPortO is left in the text and is shown as text.
        var tables = new List<string>();
        var tableWord = FreshWord(markdown, "MPTABLE");
        var breakToken = FreshWord(markdown, BreakWord);
        var code = HtmlTable().IsMatch(markdown) ? CodeSpans(markdown) : [];
        var withoutTables = HtmlTable().Replace(markdown, match =>
        {
            // The match is a table only where it is not (in) code.
            if (code.Any(c => c.Block ? match.Index <= c.End && match.Index + match.Length - 1 >= c.Start
                    : c.Start < match.Index && match.Index <= c.End)
                || HtmlTableSanitizer.TrySanitize(match.Value) is not { } safe)
            {
                return match.Value;
            }

            tables.Add(safe);
            return "\n\n" + tableWord + "x" + (tables.Count - 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + "x\n\n";
        });
        var text = Comment().Replace(withoutTables, string.Empty);
        if (!showImages)
        {
            text = ImageLine().Replace(text, string.Empty);
        }

        // A picture of the document with its width (FR-148): the raw HTML is not allowed, so it is read as the Markdown picture with the
        // width as an attribute.
        text = SizedPicture().Replace(text, match =>
            "![" + WebUtility.HtmlDecode(match.Groups[2].Value).Replace("]", "\\]", StringComparison.Ordinal)
                + "](" + match.Groups[1].Value + "){width=" + match.Groups[3].Value + "}");
        text = KeepLeadingWideSpaces(text.Replace("<br>", breakToken, StringComparison.OrdinalIgnoreCase));
        var body = Markdig.Markdown.ToHtml(text, Pipeline).Replace(breakToken, "<br>", StringComparison.Ordinal);
        for (var i = 0; i < tables.Count; i++)
        {
            body = body.Replace("<p>" + tableWord + "x" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "x</p>", tables[i],
                StringComparison.Ordinal);
        }
        return "<!doctype html><html><head><meta charset=\"utf-8\">"
            + "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src https://"
                + Host + " data:; style-src 'unsafe-inline'; script-src " + MermaidScript + "\">"
            + "<base href=\"https://" + Host + "/\">"
            + "<style>"
            + ":root{color-scheme:light dark;--z:" + ZoomValue(zoom)
                + "}body{font-family:'Segoe UI','Yu Gothic UI',sans-serif;font-size:14px;line-height:1.6;margin:12px 16px}"
            + "img{max-width:calc(100vw * var(--z) - 32px)}table{border-collapse:collapse;margin:8px 0}th,td{border:1px solid "
                + "#8888;padding:4px 8px;vertical-align:top}"
            + "th{background:#8882}blockquote{margin:8px 0;padding:0 12px;border-left:4px solid #8886;color:inherit;opacity:.85}"
            + "pre,code{font-family:Consolas,'Cascadia Mono',monospace}pre{background:#8881;padding:8px;overflow:auto}"
            + ".mermaid-figure{margin:8px 0;overflow:auto}.mermaid-figure svg{max-width:100%;height:auto}"
            + "</style></head><body>" + body + "</body></html>";
    }

    private static string ZoomValue(double zoom)
        => Math.Clamp(zoom, 0.1, 8.0).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The script that gives the page a new zoom (for the width of its images).</summary>
    public static string ZoomScript(double zoom) => "document.documentElement.style.setProperty('--z','" + ZoomValue(zoom) + "')";
}
