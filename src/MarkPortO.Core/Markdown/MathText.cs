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
using MarkPortO.Core.Jobs.Models;

namespace MarkPortO.Core.Markdown;

/// <summary>
/// An equation in the text of a block (FR-200..). The readers write both forms of it into the text, between private characters: the line
/// of text that every earlier version wrote, and the LaTeX (empty when the structure cannot be kept). The form that is written in the
/// Markdown is chosen where the Markdown is written (<see cref="MarkdownText.ResolveMarks(string, TableStyle, MathStyle)"/>), like the
/// style of the tables, so that a resume can change it without reading the document again. A <c>$</c> in the text of the document is
/// marked too (<see cref="Dollar"/>): it stays <c>$</c> in the text style, and becomes <c>\$</c> in the LaTeX style, so that it is not read
/// as the start of an equation.
/// </summary>
public static partial class MathText
{
    /// <summary>The start of an equation in a line of text: <c>latex</c>, <see cref="Separator"/>, the text, <see cref="Close"/>.</summary>
    public const char InlineOpen = (char)0xE010;

    /// <summary>The start of an equation that was alone in its paragraph (Word's display equation).</summary>
    public const char DisplayOpen = (char)0xE011;

    public const char Separator = (char)0xE012;

    public const char Close = (char)0xE013;

    /// <summary>A <c>$</c> of the text of the document.</summary>
    public const char DollarMark = (char)0xE014;

    /// <summary>The backslash that keeps a line from being read as Markdown (<see cref="MarkdownText.Escape"/>) when the line starts with an
    /// equation: it is a backslash in the text style, and nothing in the LaTeX style (the line starts with <c>$</c> there).</summary>
    public const char Guard = (char)0xE015;

    /// <summary>The start and the end of text that is written as it is (<see cref="Resolve(string, MathStyle, bool)"/> with
    /// <c>protect</c>): the LaTeX of an equation and a <c>\$</c>. A table that is written as HTML does not read it as Markdown, where a
    /// backslash before a punctuation mark is only an escape (<c>\{</c> is <c>{</c>); <see cref="Unprotect"/> takes the two marks away.</summary>
    public const char LiteralOpen = (char)0xE016;

    public const char LiteralClose = (char)0xE017;

    /// <summary>The text without <see cref="LiteralOpen"/> and <see cref="LiteralClose"/>.</summary>
    public static string Unprotect(string text) =>
        text.AsSpan().IndexOfAnyInRange(LiteralOpen, LiteralClose) < 0 ? text
            : text.Replace(LiteralOpen.ToString(), string.Empty, StringComparison.Ordinal)
                .Replace(LiteralClose.ToString(), string.Empty, StringComparison.Ordinal);

    public static bool HasMarks(string text) => text.AsSpan().IndexOfAnyInRange(InlineOpen, Guard) >= 0;

    /// <summary>The equation of the text, with its LaTeX when there is one (null: it cannot be written as LaTeX without losing its
    /// structure), as a mark. The text may not hold a mark.</summary>
    public static string Wrap(string? latex, string text, bool display)
    {
        var linear = Clean(text);
        var tex = latex is null ? string.Empty : Clean(latex).Trim();
        if (linear.Length == 0 && tex.Length == 0)
        {
            return string.Empty;
        }

        return (display ? DisplayOpen : InlineOpen) + tex + Separator + linear + Close;
    }

    /// <summary>A text of the document, in which a <c>$</c> is marked.</summary>
    public static string Dollar(string text) => text.Contains('$', StringComparison.Ordinal)
        ? text.Replace('$', DollarMark) : text;

    /// <summary>Whether the text has an equation that could not be written as LaTeX (the text style is kept for it).</summary>
    public static bool HasFallback(string text) => FallbackMark().IsMatch(text);

    /// <summary>How many equations of the text have no LaTeX.</summary>
    public static int FallbackCount(string text) => HasMarks(text) ? FallbackMark().Count(text) : 0;

    /// <summary>Whether the text has an equation with LaTeX.</summary>
    public static bool HasLatex(string text) => LatexMark().IsMatch(text);

    /// <summary>The text with the equations in the form of the style; the marks are gone.</summary>
    public static string Resolve(string text, MathStyle style) => Resolve(text, style, protect: false);

    /// <summary>
    /// <see cref="Resolve(string, MathStyle)"/>; with <paramref name="protect"/> the LaTeX and the <c>\$</c> that it writes are between
    /// <see cref="LiteralOpen"/> and <see cref="LiteralClose"/>, so that what reads the text as Markdown afterwards (the cells of an
    /// HTML table) keeps them as they are. The marks are for <see cref="Unprotect"/> to take away.
    /// </summary>
    public static string Resolve(string text, MathStyle style, bool protect)
    {
        if (!HasMarks(text))
        {
            return text;
        }

        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            lines[i] = ResolveLine(lines[i], style, protect);
        }

        return string.Join('\n', lines);
    }

    private static string ResolveLine(string line, MathStyle style, bool protect)
    {
        if (!HasMarks(line))
        {
            return line;
        }

        var latex = style == MathStyle.Latex;
        // An equation is a line of its own when nothing but equations (of its kind) and white space is on the line.
        var matches = Mark().Matches(line);
        var alone = latex && matches.Count > 0
            && Mark().Replace(line, string.Empty).Replace(Guard.ToString(), string.Empty, StringComparison.Ordinal).Trim().Length == 0
            && matches.All(m => m.Groups[1].Value[0] == DisplayOpen);

        var written = Mark().Replace(line, m =>
        {
            var tex = m.Groups[2].Value;
            var linear = m.Groups[3].Value.Replace(Guard.ToString(), "\\", StringComparison.Ordinal); // a guard in the text: its backslash
            if (!latex)
            {
                return linear;
            }

            if (tex.Length == 0)
            {
                // no LaTeX for it: the text, as before, with its $ escaped
                return linear.Replace("$", protect ? LiteralOpen + "\\$" + LiteralClose : "\\$", StringComparison.Ordinal);
            }

            var span = alone ? "$$" + tex + "$$" : "$" + tex + "$";
            return protect ? LiteralOpen + span + LiteralClose : span;
        });

        written = written.Replace(DollarMark.ToString(), !latex ? "$" : protect ? LiteralOpen + "\\$" + LiteralClose : "\\$",
                StringComparison.Ordinal)
            .Replace(Guard.ToString(), latex ? string.Empty : "\\", StringComparison.Ordinal);

        // A mark that has no partner (a cut line) goes.
        return StrayMark().Replace(written, string.Empty);
    }

    private static string Clean(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is >= InlineOpen and <= Guard || c == '\n' || c == '\r')
            {
                builder.Append(c is '\n' or '\r' ? ' ' : '\0');
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.ToString().Replace("\0", string.Empty, StringComparison.Ordinal);
    }

    [GeneratedRegex("([\uE010\uE011])([^\uE010-\uE015]*)\uE012([^\uE010-\uE014]*)\uE013")]
    private static partial Regex Mark();

    [GeneratedRegex("[][^-]*")]
    private static partial Regex FallbackMark();

    [GeneratedRegex("[][^-]+[^-]*")]
    private static partial Regex LatexMark();

    [GeneratedRegex("[-]")]
    private static partial Regex StrayMark();
}
