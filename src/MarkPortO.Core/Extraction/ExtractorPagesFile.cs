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

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MarkPortO.Core.Jobs.Models;

namespace MarkPortO.Core.Extraction;

/// <summary>
/// The page file of an extractor (FR-170, <c>specs/004-extractor-provenance/contracts/extractor-pages.md</c>): the pages of the parts of its
/// Markdown. It is read only when the profile of the extractor names it. All of it is used or none of it: a part that is wrong would give a
/// wrong page to a chunk.
/// </summary>
public static class ExtractorPagesFile
{
    /// <summary>The version of the page file that this program reads.</summary>
    public const int Version = 1;

    /// <summary>The largest page file that is read, in bytes.</summary>
    public const long MaximumBytes = 8L * 1024 * 1024;

    /// <summary>The most parts that a page file may have.</summary>
    public const int MaximumSpans = 100_000;

    private const int MaximumNameLength = 100;

    /// <summary>What is wrong with the name of the page file; <c>null</c> when it is a plain file name.</summary>
    public static string? NameProblem(string name)
    {
        if (name.Length > MaximumNameLength || name != name.Trim() || name is "." or ".."
            || name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|', '\0']) >= 0 || name.Any(char.IsControl)
            || name.Contains("..", StringComparison.Ordinal) || name.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            return "must be a plain file name (no folder, no '..', not .md, at most 100 characters)";
        }

        return null;
    }

    /// <summary>SHA-256 of the text in UTF-8, as lower-case hexadecimal.</summary>
    public static string Sha256(string text) => System.Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>
    /// Reads the page file for <paramref name="markdown"/> (the text of the extractor as it wrote it, without a BOM).
    /// </summary>
    /// <param name="pageCount">The pages of the document: a page is from 1 to this.</param>
    /// <returns>The pages, or why the file cannot be used (never both).</returns>
    public static (ExtractorPageMap? Map, string? Problem) Parse(string json, string markdown, int pageCount)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
        }
        catch (JsonException ex)
        {
            return (null, "it is not valid JSON (" + FirstLine(ex.Message) + ")");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, "its top level is not an object");
            }

            if (Field(root, "version", out var number) != FieldState.Ok)
            {
                return (null, "it has no integer 'version'");
            }

            if (number != Version)
            {
                return (null, string.Create(CultureInfo.InvariantCulture,
                    $"version {number} is not supported (this program reads version {Version})"));
            }

            if (!root.TryGetProperty("markdownSha256", out var hashElement) || hashElement.ValueKind != JsonValueKind.String
                || !IsHash(hashElement.GetString()!))
            {
                return (null, "it has no 'markdownSha256' (64 hexadecimal digits)");
            }

            if (!string.Equals(hashElement.GetString(), Sha256(markdown), StringComparison.OrdinalIgnoreCase))
            {
                return (null, "it is not for this Markdown (the hash differs)");
            }

            if (!root.TryGetProperty("spans", out var spans) || spans.ValueKind != JsonValueKind.Array)
            {
                return (null, "it has no 'spans' array");
            }

            if (spans.GetArrayLength() > MaximumSpans)
            {
                return (null, string.Create(CultureInfo.InvariantCulture, $"it has more than {MaximumSpans} spans"));
            }

            return Spans(spans, markdown, pageCount);
        }
    }

    private static (ExtractorPageMap? Map, string? Problem) Spans(JsonElement spans, string markdown, int pageCount)
    {
        var codePoints = CountCodePoints(markdown);
        var parsed = new List<(int Start, int End, int First, int Last)>();
        var previousEnd = 0;
        var index = 0;
        foreach (var span in spans.EnumerateArray())
        {
            string Where(string what) => string.Create(CultureInfo.InvariantCulture, $"span {index}: {what}");
            if (span.ValueKind != JsonValueKind.Object || Field(span, "start", out var start) != FieldState.Ok || Field(span, "end", out var end) != FieldState.Ok)
            {
                return (null, Where("'start' and 'end' must be integers"));
            }

            if (start < 0 || end <= start || end > codePoints)
            {
                return (null, Where(string.Create(CultureInfo.InvariantCulture,
                    $"the range {start}-{end} is outside the Markdown ({codePoints} characters)")));
            }

            if (start < previousEnd)
            {
                return (null, Where("the spans must be in order and must not overlap"));
            }

            // A field that is there but is not an integer is wrong; it is not taken for one that is not given.
            var singleState = Field(span, "page", out var page);
            var firstState = Field(span, "firstPage", out var first);
            var lastState = Field(span, "lastPage", out var last);
            var single = singleState == FieldState.Ok;
            var range = firstState == FieldState.Ok && lastState == FieldState.Ok;
            if (singleState == FieldState.Bad || firstState == FieldState.Bad || lastState == FieldState.Bad
                || single == (firstState != FieldState.Absent || lastState != FieldState.Absent) || (!single && !range))
            {
                return (null, Where("give 'page', or both 'firstPage' and 'lastPage', as integers"));
            }

            if (single)
            {
                first = last = page;
            }

            if (first < 1 || last > pageCount || first > last)
            {
                return (null, Where(string.Create(CultureInfo.InvariantCulture,
                    $"the pages {first}-{last} are not pages of the document (1 to {pageCount})")));
            }

            parsed.Add((start, end, first, last));
            previousEnd = end;
            index++;
        }

        // The positions are of code points; the text is read in UTF-16 units.
        var body = markdown.TrimEnd();
        var offsets = ToUtf16(markdown, parsed.SelectMany(p => new[] { p.Start, p.End }).ToList());
        var map = new ExtractorPageMap { BodyLength = body.Length, BodySha256 = Sha256(body) };
        for (var i = 0; i < parsed.Count; i++)
        {
            var start = offsets[2 * i];
            var end = Math.Min(offsets[(2 * i) + 1], body.Length);
            if (start < end)
            {
                map.Spans.Add(new ExtractorPageSpan(start, end, parsed[i].First, parsed[i].Last));
            }
        }

        return (map, null);
    }

    private enum FieldState { Absent, Ok, Bad }

    // A name that is not in the object is absent; one that is there must be an integer that fits (a string, null, a fraction, ... are bad).
    private static FieldState Field(JsonElement element, string name, out int value)
    {
        value = 0;
        if (!element.TryGetProperty(name, out var property))
        {
            return FieldState.Absent;
        }

        return property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out value) ? FieldState.Ok : FieldState.Bad;
    }

    private static bool IsHash(string text) => text.Length == 64 && text.All(Uri.IsHexDigit);

    private static string FirstLine(string text)
    {
        var line = text.Split('\n')[0].Trim();
        return line.Length > 120 ? line[..120] : line;
    }

    private static int CountCodePoints(string text)
    {
        var count = text.Length;
        for (var i = 0; i + 1 < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && char.IsLowSurrogate(text[i + 1]))
            {
                count--;
                i++;
            }
        }

        return count;
    }

    // The UTF-16 position of each code point position of an ascending list (the positions may be equal).
    private static int[] ToUtf16(string text, IReadOnlyList<int> codePointPositions)
    {
        var result = new int[codePointPositions.Count];
        var unit = 0;
        var point = 0;
        for (var i = 0; i < result.Length; i++)
        {
            while (point < codePointPositions[i] && unit < text.Length)
            {
                unit += unit + 1 < text.Length && char.IsHighSurrogate(text[unit]) && char.IsLowSurrogate(text[unit + 1]) ? 2 : 1;
                point++;
            }

            result[i] = unit;
        }

        return result;
    }
}
