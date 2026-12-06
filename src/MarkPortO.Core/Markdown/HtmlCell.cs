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
/// The text of one cell of a table of MarkPortO (as <see cref="MarkdownText.EscapeCell"/> and the readers write it, with the marks of
/// bold, italic and code still in it) written as the content of an HTML cell (FR-160). A viewer does not read Markdown inside an HTML
/// cell, so what the Markdown had is written as HTML: <c>\|</c> and the other escapes of a character are the character, <c>&lt;</c>,
/// <c>&gt;</c> and <c>&amp;</c> of the text are written as references, the marks become <c>strong</c>, <c>em</c> and <c>code</c>, a link
/// <c>[text](url)</c> is an <c>a</c>, a picture <c>![alt](src)</c> is an <c>img</c>, and <c>&lt;br&gt;</c> and the <c>img</c> that
/// MarkPortO writes stay. A reference that the Markdown already had (<c>&amp;lt;</c>) stays as it is.
/// </summary>
internal static partial class HtmlCell
{
    // The picture of the document that PictureFiles writes (with its width): it is HTML already.
    [GeneratedRegex("""^<img src="[^"]*" alt="[^"]*"( width="\d+")?>""")]
    private static partial Regex SizedPicture();

    // ![alt](src) and [text](url) with no parenthesis or space in the address.
    [GeneratedRegex(@"^!\[([^\]]*)\]\(([^()\s]*)\)")]
    private static partial Regex MarkdownPicture();

    [GeneratedRegex(@"^\[((?:[^\[\]\\]|\\.)*)\]\(([^()\s]*)\)")]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"^&(#\d+|#x[0-9A-Fa-f]+|[A-Za-z][A-Za-z0-9]*);")]
    private static partial Regex Reference();

    private const string Punctuation = "!\"#$%&'()*+,-./:;<=>?@[\\]^_`{|}~";

    public static string FromMarkdown(string cell)
    {
        var builder = new StringBuilder(cell.Length + 16);
        var open = new List<(char Mark, string Tag)>(); // the spans that are open, the innermost last
        var marks = new[] { (Mark: TextEmphasis.BoldMark, Tag: "strong"), (Mark: TextEmphasis.ItalicMark, Tag: "em"),
            (Mark: CodeText.CodeMark, Tag: "code") };
        var withPartner = Paired(cell, marks.Select(m => m.Mark));
        var i = 0;
        while (i < cell.Length)
        {
            var ch = cell[i];
            if (marks.FirstOrDefault(m => m.Mark == ch) is { Tag: not null } span)
            {
                if (!withPartner.Contains(i))
                {
                    i++; // a mark without its partner goes
                    continue;
                }

                var at = open.FindLastIndex(o => o.Mark == ch);
                if (at < 0)
                {
                    open.Add((ch, span.Tag));
                    builder.Append('<').Append(span.Tag).Append('>');
                }
                else
                {
                    // Close it; the spans that were opened after it are closed first and opened again, so that the tags nest.
                    var inner = open.Skip(at + 1).ToList();
                    foreach (var o in Enumerable.Reverse(inner))
                    {
                        builder.Append("</").Append(o.Tag).Append('>');
                    }

                    builder.Append("</").Append(span.Tag).Append('>');
                    open.RemoveRange(at, open.Count - at);
                    foreach (var o in inner)
                    {
                        open.Add(o);
                        builder.Append('<').Append(o.Tag).Append('>');
                    }
                }

                i++;
                continue;
            }

            if (ch == MathText.LiteralOpen)
            {
                // the LaTeX of an equation, and a \$: as it is, with only what HTML needs (FR-200)
                var close = cell.IndexOf(MathText.LiteralClose, i + 1);
                var end = close < 0 ? cell.Length : close;
                foreach (var c in cell.AsSpan(i + 1, end - i - 1))
                {
                    builder.Append(Text(c));
                }

                i = close < 0 ? cell.Length : close + 1;
                continue;
            }

            var inCode = open.Exists(o => o.Mark == CodeText.CodeMark);
            if (ch == '<')
            {
                if (cell.AsSpan(i).StartsWith("<br>", StringComparison.OrdinalIgnoreCase))
                {
                    builder.Append("<br>");
                    i += 4;
                    continue;
                }

                if (SizedPicture().Match(cell[i..]) is { Success: true } img)
                {
                    builder.Append(img.Value);
                    i += img.Length;
                    continue;
                }

                builder.Append("&lt;");
                i++;
                continue;
            }

            if (!inCode && ch == '!' && MarkdownPicture().Match(cell[i..]) is { Success: true } picture)
            {
                builder.Append("<img src=\"").Append(Attribute(picture.Groups[2].Value)).Append("\" alt=\"")
                    .Append(Attribute(Unescape(picture.Groups[1].Value))).Append("\">");
                i += picture.Length;
                continue;
            }

            if (!inCode && ch == '[' && MarkdownLink().Match(cell[i..]) is { Success: true } link)
            {
                builder.Append("<a href=\"").Append(Attribute(link.Groups[2].Value)).Append("\">")
                    .Append(FromMarkdown(link.Groups[1].Value)).Append("</a>");
                i += link.Length;
                continue;
            }

            if (inCode && ch == '\\' && i + 1 < cell.Length && cell[i + 1] == '|')
            {
                builder.Append('|'); // the only escape of a code span in a table
                i += 2;
                continue;
            }

            if (!inCode && ch == '\\' && i + 1 < cell.Length && Punctuation.Contains(cell[i + 1], StringComparison.Ordinal))
            {
                builder.Append(Text(cell[i + 1]));
                i += 2;
                continue;
            }

            if (ch == '&')
            {
                if (Reference().Match(cell[i..]) is { Success: true } reference)
                {
                    builder.Append(reference.Value);
                    i += reference.Length;
                    continue;
                }

                builder.Append("&amp;");
                i++;
                continue;
            }

            builder.Append(Text(ch));
            i++;
        }

        foreach (var o in Enumerable.Reverse(open))
        {
            builder.Append("</").Append(o.Tag).Append('>');
        }

        return builder.ToString();
    }

    /// <summary>The places of the marks that have a partner: the marks of a kind come in pairs, the last of an odd number has none.</summary>
    private static HashSet<int> Paired(string text, IEnumerable<char> kinds)
    {
        var result = new HashSet<int>();
        foreach (var kind in kinds)
        {
            var places = new List<int>();
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == kind)
                {
                    places.Add(i);
                }
            }

            for (var k = 0; k + 1 < places.Count; k += 2)
            {
                result.Add(places[k]);
                result.Add(places[k + 1]);
            }
        }

        return result;
    }

    private static string Unescape(string text) => Regex.Replace(text, @"\\([!-/:-@\[-`{-~])", "$1");

    private static string Text(char c) => c switch
    {
        '<' => "&lt;",
        '>' => "&gt;",
        '&' => "&amp;",
        _ => c.ToString(),
    };

    private static string Attribute(string value) => WebUtility.HtmlEncode(WebUtility.HtmlDecode(value));
}
