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
using System.Text;

namespace MarkPortO.Core.Markdown;

/// <summary>
/// An <b>estimate</b> of the length of a text in tokens (FR-191). It is not the count of any tokenizer: there is no number of tokens that
/// is right for every embedding model, and MarkPortO reads no model and sends nothing to count them. The estimate adds a weight for each
/// character (in tenths of a token), so that a text cut in two has the sum of the estimates of its parts, and a cut that fits the budget
/// does fit. The weights are high on purpose: English letters and digits 0.3, signs 0.5, Japanese, Chinese and Korean characters 1.0,
/// characters outside the BMP (emoji and so on) 2.0, other letters 0.6, white space 0.1 (a line break 0.2). The name of the method is
/// written in the output (<c>tokenEstimator</c>) so that nobody takes the number for a measure of a model.
/// </summary>
public static class TokenEstimate
{
    /// <summary>The name of this method; it changes when the weights change.</summary>
    public const string Name = "markporto-heuristic-v1";

    /// <summary>The estimate of the text, in tenths of a token.</summary>
    public static int Tenths(string text)
    {
        var sum = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            sum += Cost(rune);
        }

        return sum;
    }

    /// <summary>The estimate of the text in tokens, rounded up.</summary>
    public static int Of(string text) => (Tenths(text) + 9) / 10;

    /// <summary>The weight of one character, in tenths of a token.</summary>
    public static int Cost(Rune rune)
    {
        var value = rune.Value;
        if (value <= 0x7F)
        {
            if (value == '\n')
            {
                return 2;
            }

            if (char.IsWhiteSpace((char)value))
            {
                return 1;
            }

            return char.IsLetterOrDigit((char)value) ? 3 : 5;
        }

        if (value > 0xFFFF)
        {
            return 20;
        }

        if (Rune.IsWhiteSpace(rune))
        {
            return 1;
        }

        if (value is (>= 0x3000 and <= 0x30FF) or (>= 0x3400 and <= 0x4DBF) or (>= 0x4E00 and <= 0x9FFF) or (>= 0xAC00 and <= 0xD7AF)
            or (>= 0xF900 and <= 0xFAFF) or (>= 0xFF00 and <= 0xFFEF))
        {
            return 10;
        }

        return Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format
            or UnicodeCategory.SpacingCombiningMark ? 5 : 6;
    }
}
