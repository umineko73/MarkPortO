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
using System.Text;
using System.Text.RegularExpressions;

namespace MarkPortO.Core.Markdown;

/// <summary>
/// Lets the preview show an HTML table that MarkPortO wrote (FR-160) although the preview does not allow the raw HTML of a Markdown file
/// (the file may have come from anywhere, and a page is shown with a policy that allows no script). Only the small set of tags that
/// <see cref="TableText"/> and <see cref="HtmlCell"/> write is let through, with the few attributes they write; the text is written again
/// from its decoded form. What is not in that set (a tag, an attribute, an address that is not a web address, a picture that is not in
/// <c>pictures/</c>) makes the whole table <c>null</c>: it is then shown as the text that it is.
/// </summary>
internal static partial class HtmlTableSanitizer
{
    [GeneratedRegex(@"<(/?)([A-Za-z][A-Za-z0-9]*)((?:\s+[a-z]+=""[^""]*"")*)\s*>", RegexOptions.None)]
    private static partial Regex Tag();

    [GeneratedRegex(@"\s+([a-z]+)=""([^""]*)""")]
    private static partial Regex Attribute();

    private static readonly HashSet<string> Container = ["table", "thead", "tbody", "tr", "th", "td"];
    private static readonly HashSet<string> Inline = ["strong", "em", "code", "a"];

    /// <summary>The table as HTML that is safe to put in the page, or <c>null</c> when it is not a table that MarkPortO writes.</summary>
    public static string? TrySanitize(string html)
    {
        var output = new StringBuilder(html.Length);
        var open = new Stack<string>();
        var position = 0;
        foreach (Match tag in Tag().Matches(html))
        {
            if (!AppendText(output, html[position..tag.Index]))
            {
                return null;
            }

            position = tag.Index + tag.Length;
            var closing = tag.Groups[1].Length > 0;
            var name = tag.Groups[2].Value.ToLowerInvariant();
            var attributes = new Dictionary<string, string>();
            foreach (Match attribute in Attribute().Matches(tag.Groups[3].Value))
            {
                // An attribute twice is not a table of MarkPortO.
                if (!attributes.TryAdd(attribute.Groups[1].Value, attribute.Groups[2].Value))
                {
                    return null;
                }
            }

            if (closing)
            {
                if (attributes.Count > 0 || open.Count == 0 || open.Pop() != name)
                {
                    return null;
                }

                output.Append("</").Append(name).Append('>');
                continue;
            }

            var written = Open(name, attributes);
            if (written is null)
            {
                return null;
            }

            output.Append(written);
            if (name is not ("br" or "img"))
            {
                open.Push(name);
            }
        }

        return AppendText(output, html[position..]) && open.Count == 0 && output.ToString().StartsWith("<table>", StringComparison.Ordinal)
            ? output.ToString() : null;
    }

    private static string? Open(string name, Dictionary<string, string> attributes)
    {
        bool Only(params string[] allowed) => attributes.Keys.All(allowed.Contains);

        static bool Count(string value) => value.Length is > 0 and <= 3 && value.All(char.IsAsciiDigit) && value != "0";

        switch (name)
        {
            case "table" or "thead" or "tbody" or "tr" or "strong" or "em" or "code" or "br":
                return attributes.Count == 0 ? "<" + name + ">" : null;
            case "th" or "td":
                if (!Only("rowspan", "colspan") || attributes.Values.Any(v => !Count(v)))
                {
                    return null;
                }

                return "<" + name + string.Concat(attributes.Select(a => " " + a.Key + "=\"" + a.Value + "\"")) + ">";
            case "a":
                return Only("href") && attributes.TryGetValue("href", out var href) && SafeAddress(WebUtility.HtmlDecode(href))
                    ? "<a href=\"" + WebUtility.HtmlEncode(WebUtility.HtmlDecode(href)) + "\">" : null;
            case "img":
                return Only("src", "alt", "width") && attributes.TryGetValue("src", out var src) && SafePicture(WebUtility.HtmlDecode(src))
                    && (!attributes.TryGetValue("width", out var width) || Count(width))
                    ? "<img src=\"" + WebUtility.HtmlEncode(WebUtility.HtmlDecode(src)) + "\" alt=\""
                        + WebUtility.HtmlEncode(WebUtility.HtmlDecode(attributes.GetValueOrDefault("alt", string.Empty))) + "\""
                        + (width is null ? string.Empty : " width=\"" + width + "\"") + ">"
                    : null;
            default:
                return null;
        }
    }

    // A web address, or an address with no scheme (a file next to the Markdown). No script, no data.
    private static bool SafeAddress(string address) =>
        address.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || address.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || address.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) || (!address.Contains(':', StringComparison.Ordinal)
            && !address.StartsWith("//", StringComparison.Ordinal) && !address.StartsWith('\\'));

    private static bool SafePicture(string source) =>
        source.StartsWith("pictures/", StringComparison.Ordinal) && !source.Contains("..", StringComparison.Ordinal)
        && !source.Contains(':', StringComparison.Ordinal) && !source.Any(char.IsWhiteSpace);

    // The text between tags: no '<' is left (a tag that was not let through stays in the text and fails the table).
    private static bool AppendText(StringBuilder output, string text)
    {
        if (text.Contains('<', StringComparison.Ordinal))
        {
            return false;
        }

        output.Append(WebUtility.HtmlEncode(WebUtility.HtmlDecode(text)).Replace("&#39;", "'", StringComparison.Ordinal));
        return true;
    }
}
