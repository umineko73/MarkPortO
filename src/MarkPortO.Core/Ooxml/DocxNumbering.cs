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
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace MarkPortO.Core.Ooxml;

/// <summary>
/// The automatic numbers of a docx ("1.", "1.1", "第1章", "(a)"): the file keeps only the definition of the list, so the
/// numbers are counted here, paragraph by paragraph in document order, the way Word shows them (FR-077).
/// </summary>
/// <remarks>
/// The list of a paragraph is its own, or the one of its style (a heading style that is linked to a multilevel list), or
/// the one of the style it is based on. A paragraph that is in a list advances the count even when its text is empty.
/// </remarks>
internal sealed partial class DocxNumbering
{
    private const int Levels = 9;

    private readonly Numbering? _numbering;
    private readonly Dictionary<string, Style> _styles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int?[]> _counters = [];

    // The lists (w:num) that have been used: a list that starts a level again (startOverride) does so the first time it is used.
    private readonly HashSet<int> _used = [];

    public DocxNumbering(MainDocumentPart main)
    {
        _numbering = main.NumberingDefinitionsPart?.Numbering;
        foreach (var style in main.StyleDefinitionsPart?.Styles?.Elements<Style>() ?? [])
        {
            if (style.StyleId?.Value is { } id)
            {
                _styles[id] = style;
            }
        }
    }

    /// <summary>
    /// The number of the paragraph as it is shown ("1.2", "第3章"), or null when the paragraph has no number (or has a bullet).
    /// Every paragraph of the body is passed in order, so that the count is right.
    /// </summary>
    /// <remarks>
    /// Counted the way Word counts (checked against the numbers Word shows):
    /// the lists (w:num) of one definition (w:abstractNum) share one count, and a list that starts a level again (startOverride) starts
    /// it again where it is first used; a level that is shown in a deeper number before it is used counts as used (a "1.1" before any
    /// "1." makes the next "1." a "2."); a deeper level starts again after a higher one, unless its lvlRestart says otherwise; and a
    /// paragraph whose mark is hidden is not counted.
    /// </remarks>
    public string? Label(Paragraph paragraph)
    {
        if (_numbering is null || IsHidden(paragraph))
        {
            return null;
        }

        var (numberId, level) = Resolve(paragraph);
        if (numberId is null or 0 || Definition(numberId.Value) is not { } definition)
        {
            return null;
        }

        var (instance, abstractNum) = definition;
        level = Math.Clamp(level, 0, Levels - 1);
        var key = "a" + (abstractNum.AbstractNumberId?.Value ?? 0).ToString(CultureInfo.InvariantCulture);
        if (!_counters.TryGetValue(key, out var counters))
        {
            _counters[key] = counters = new int?[Levels];
        }

        if (_used.Add(numberId.Value))
        {
            foreach (var restarted in instance.Elements<LevelOverride>().Where(o => o.StartOverrideNumberingValue is not null))
            {
                if (restarted.LevelIndex?.Value is { } index and >= 0 and < Levels)
                {
                    counters[index] = null;
                }
            }
        }

        for (var higher = 0; higher < level; higher++)
        {
            counters[higher] ??= StartOf(instance, abstractNum, higher);
        }

        counters[level] = counters[level] is { } current ? current + 1 : StartOf(instance, abstractNum, level);
        for (var deeper = level + 1; deeper < Levels; deeper++)
        {
            // lvlRestart: the (1-based) level after which this level starts again; 0: it never does.
            var restart = LevelOf(instance, abstractNum, deeper)?.LevelRestart?.Val?.Value;
            if (restart is null || (restart > 0 && level < restart))
            {
                counters[deeper] = null;
            }
        }

        var levelDefinition = LevelOf(instance, abstractNum, level);
        var format = levelDefinition?.NumberingFormat?.Val;
        var text = levelDefinition?.LevelText?.Val?.Value;
        if (levelDefinition is null || string.IsNullOrEmpty(text) || format is null || format == NumberFormatValues.Bullet
            || format == NumberFormatValues.None)
        {
            return null;
        }

        var legal = levelDefinition.IsLegalNumberingStyle is not null;
        var label = Placeholder().Replace(text, match =>
        {
            var index = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) - 1;
            var value = counters[index] ?? StartOf(instance, abstractNum, index);
            var levelFormat = legal ? NumberFormatValues.Decimal : LevelOf(instance, abstractNum, index)?.NumberingFormat?.Val?.Value
                ?? NumberFormatValues.Decimal;
            return Format(value, levelFormat);
        });
        return label.Trim().Length == 0 ? null : label.Trim();
    }

    /// <summary>The level of the list of a paragraph has a bullet (or no definition): it is not numbered.</summary>
    public bool IsBullet(int? numberId, int level)
    {
        if (numberId is null || Definition(numberId.Value) is not { } definition)
        {
            return true;
        }

        var format = LevelOf(definition.Instance, definition.Abstract, Math.Clamp(level, 0, Levels - 1))?.NumberingFormat?.Val?.Value;
        return format is null || format == NumberFormatValues.Bullet;
    }

    // A paragraph whose mark is hidden: Word neither shows its number nor counts it.
    private static bool IsHidden(Paragraph paragraph) =>
        paragraph.ParagraphProperties?.ParagraphMarkRunProperties?.GetFirstChild<Vanish>() is { } vanish
            && (vanish.Val is null || vanish.Val.Value);

    /// <summary>
    /// The list (w:num) of a number and its definition. A definition that names a list style (numStyleLink) has its levels in the
    /// definition of that style's list.
    /// </summary>
    private (NumberingInstance Instance, AbstractNum Abstract)? Definition(int numberId)
    {
        var instance = _numbering?.Elements<NumberingInstance>().FirstOrDefault(n => n.NumberID?.Value == numberId);
        var abstractNum = AbstractOf(instance);
        for (var depth = 0; depth < 5 && abstractNum?.GetFirstChild<NumberingStyleLink>()?.Val?.Value is { } listStyle; depth++)
        {
            var linkedId = _styles.TryGetValue(listStyle, out var style)
                ? style.StyleParagraphProperties?.NumberingProperties?.NumberingId?.Val?.Value : null;
            var linked = AbstractOf(_numbering?.Elements<NumberingInstance>().FirstOrDefault(n => n.NumberID?.Value == linkedId));
            if (linked is null || ReferenceEquals(linked, abstractNum))
            {
                break;
            }

            abstractNum = linked;
        }

        return instance is null || abstractNum is null ? null : (instance, abstractNum);
    }

    private AbstractNum? AbstractOf(NumberingInstance? instance) => instance?.AbstractNumId?.Val?.Value is { } id
        ? _numbering?.Elements<AbstractNum>().FirstOrDefault(a => a.AbstractNumberId?.Value == id) : null;

    /// <summary>
    /// The left indent (twips) of a list paragraph: its own, else its style's, else the one of its level in the list. Word nests a list by
    /// a style such as
    /// "List Bullet 2", which is a list of its own at level 0 that is indented more, not a deeper level of the same list.
    /// </summary>
    public int ListIndent(Paragraph paragraph)
    {
        if (ToInt(paragraph.ParagraphProperties?.Indentation?.Left?.Value) is { } own)
        {
            return own;
        }

        var styleId = paragraph.ParagraphProperties?.ParagraphStyleId?.Val?.Value;
        foreach (var style in StyleChain(styleId))
        {
            if (ToInt(style.StyleParagraphProperties?.Indentation?.Left?.Value) is { } fromStyle)
            {
                return fromStyle;
            }
        }

        var (numberId, level) = Resolve(paragraph);
        if (numberId is null || Definition(numberId.Value) is not { } definition)
        {
            return 0;
        }

        var (instance, abstractNum) = definition;

        return ToInt(LevelOf(instance, abstractNum,
            Math.Clamp(level, 0, Levels - 1))?.PreviousParagraphProperties?.Indentation?.Left?.Value) ?? 0;
    }

    private static int? ToInt(string? twips) => int.TryParse(twips, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
        ? value : null;

    // The list and the level of a paragraph: its own, else its style's, else the style it is based on.
    private (int? NumberId, int Level) Resolve(Paragraph paragraph)
    {
        var direct = paragraph.ParagraphProperties?.NumberingProperties;
        var numberId = direct?.NumberingId?.Val?.Value;
        var level = direct?.NumberingLevelReference?.Val?.Value;
        if (numberId == 0)
        {
            return (0, 0); // "no list" on purpose
        }

        var styleId = paragraph.ParagraphProperties?.ParagraphStyleId?.Val?.Value;
        var chain = StyleChain(styleId).ToList();
        foreach (var style in chain)
        {
            var properties = style.StyleParagraphProperties?.NumberingProperties;
            if (properties is null)
            {
                continue;
            }

            if (numberId is null && properties.NumberingId?.Val?.Value is { } styleNumberId)
            {
                numberId = styleNumberId;
                level ??= properties.NumberingLevelReference?.Val?.Value;
            }

            level ??= numberId is not null ? properties.NumberingLevelReference?.Val?.Value : null;
            if (numberId is not null && level is not null)
            {
                break;
            }
        }

        if (numberId is null or 0)
        {
            return (numberId, 0);
        }

        // A heading style that is linked to a level of the list says so in the list, not in the style.
        level ??= LinkedLevel(numberId.Value, chain.Select(s => s.StyleId?.Value));
        return (numberId, level ?? 0);
    }

    private IEnumerable<Style> StyleChain(string? styleId)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (styleId is not null && seen.Add(styleId) && _styles.TryGetValue(styleId, out var style))
        {
            yield return style;
            styleId = style.BasedOn?.Val?.Value;
        }
    }

    private int? LinkedLevel(int numberId, IEnumerable<string?> styleIds)
    {
        if (Definition(numberId)?.Abstract is not { } abstractNum)
        {
            return null;
        }

        foreach (var styleId in styleIds)
        {
            var linked = abstractNum.Elements<Level>().FirstOrDefault(l
                => string.Equals(l.ParagraphStyleIdInLevel?.Val?.Value, styleId, StringComparison.OrdinalIgnoreCase));
            if (linked?.LevelIndex?.Value is { } index)
            {
                return index;
            }
        }

        return null;
    }

    private static Level? LevelOf(NumberingInstance instance, AbstractNum abstractNum, int level)
    {
        var overridden = instance.Elements<LevelOverride>().FirstOrDefault(o => o.LevelIndex?.Value == level)?.Level;
        return overridden ?? abstractNum.Elements<Level>().FirstOrDefault(l => l.LevelIndex?.Value == level);
    }

    private static int StartOf(NumberingInstance instance, AbstractNum abstractNum, int level)
    {
        var overridden = instance.Elements<LevelOverride>().FirstOrDefault(o
            => o.LevelIndex?.Value == level)?.StartOverrideNumberingValue?.Val?.Value;
        return overridden ?? LevelOf(instance, abstractNum, level)?.StartNumberingValue?.Val?.Value ?? 1;
    }

    /// <summary>A number in the format of a level, as Word writes it. A format that is not known is written as a decimal number.</summary>
    internal static string Format(int value, NumberFormatValues format)
    {
        var decimalText = value.ToString(CultureInfo.InvariantCulture);
        if (format == NumberFormatValues.DecimalZero)
        {
            return value.ToString("00", CultureInfo.InvariantCulture);
        }

        if (format == NumberFormatValues.UpperRoman || format == NumberFormatValues.LowerRoman)
        {
            var roman = Roman(value);
            return format == NumberFormatValues.UpperRoman ? roman : roman.ToLowerInvariant();
        }

        if (format == NumberFormatValues.UpperLetter || format == NumberFormatValues.LowerLetter)
        {
            var letter = (char)('A' + ((value - 1) % 26));
            var text = new string(letter, ((value - 1) / 26) + 1);
            return format == NumberFormatValues.UpperLetter ? text : text.ToLowerInvariant();
        }

        if (format == NumberFormatValues.DecimalFullWidth || format == NumberFormatValues.DecimalFullWidth2)
        {
            return new string([.. decimalText.Select(c => (char)(c + 0xFEE0))]);
        }

        // The numbers in a circle, in brackets or with a full stop: Word has them up to 20 (10 for the Chinese ones), then decimal numbers.
        if (format == NumberFormatValues.DecimalEnclosedCircle && value is >= 1 and <= 20)
        {
            return ((char)(0x2460 + value - 1)).ToString();
        }

        if (format == NumberFormatValues.DecimalEnclosedCircleChinese && value is >= 1 and <= 10)
        {
            return ((char)(0x2460 + value - 1)).ToString();
        }

        if (format == NumberFormatValues.DecimalEnclosedParen && value is >= 1 and <= 20)
        {
            return ((char)(0x2474 + value - 1)).ToString();
        }

        if (format == NumberFormatValues.DecimalEnclosedFullstop && value is >= 1 and <= 20)
        {
            return ((char)(0x2488 + value - 1)).ToString();
        }

        if (format == NumberFormatValues.IdeographEnclosedCircle && value is >= 1 and <= 10)
        {
            return ((char)(0x3220 + value - 1)).ToString();
        }

        // 甲乙丙 and 子丑寅: Word has the ten and the twelve of them, then decimal numbers. The eleventh of 子丑寅 is 戍 (U+620D), not
        // 戌 (U+620C): Word writes it so (ListString, checked on 2026-12-05).
        if (format == NumberFormatValues.IdeographTraditional)
        {
            return value is >= 1 and <= 10 ? "甲乙丙丁戊己庚辛壬癸"[value - 1].ToString() : decimalText;
        }

        if (format == NumberFormatValues.IdeographZodiac)
        {
            return value is >= 1 and <= 12 ? "子丑寅卯辰巳午未申酉戍亥"[value - 1].ToString() : decimalText;
        }

        // アイウ and イロハ go round again after the last one.
        if (format == NumberFormatValues.AiueoFullWidth || format == NumberFormatValues.Aiueo)
        {
            var kana = Cycle(Aiueo, value);
            return format == NumberFormatValues.Aiueo ? HalfWidth(kana) : kana;
        }

        if (format == NumberFormatValues.IrohaFullWidth || format == NumberFormatValues.Iroha)
        {
            var kana = Cycle(Iroha, value);
            return format == NumberFormatValues.Iroha ? HalfWidth(kana) : kana;
        }

        if (format == NumberFormatValues.Ganada)
        {
            return Cycle("가나다라마바사아자차카타파하", value);
        }

        if (format == NumberFormatValues.Chosung)
        {
            return Cycle("ㄱㄴㄷㄹㅁㅂㅅㅇㅈㅊㅋㅌㅍㅎ", value);
        }

        if (format == NumberFormatValues.JapaneseCounting || format == NumberFormatValues.ChineseCounting
            || format == NumberFormatValues.TaiwaneseCounting)
        {
            return value >= 1 ? KanjiNumber(value, legal: false) : decimalText;
        }

        if (format == NumberFormatValues.JapaneseLegal)
        {
            return value >= 1 ? KanjiNumber(value, legal: true) : decimalText;
        }

        if (format == NumberFormatValues.IdeographDigital || format == NumberFormatValues.JapaneseDigitalTenThousand)
        {
            return new string([.. decimalText.Select(c => c is >= '0' and <= '9' ? "〇一二三四五六七八九"[c - '0'] : c)]);
        }

        if (format == NumberFormatValues.Hex)
        {
            return value.ToString("X", CultureInfo.InvariantCulture);
        }

        if (format == NumberFormatValues.NumberInDash)
        {
            return "- " + decimalText + " -";
        }

        if (format == NumberFormatValues.Ordinal)
        {
            return decimalText + OrdinalSuffix(value);
        }

        if (format == NumberFormatValues.CardinalText || format == NumberFormatValues.OrdinalText)
        {
            if (value is < 1 or > 999_999)
            {
                return decimalText;
            }

            var words = EnglishNumber(value);
            if (format == NumberFormatValues.OrdinalText)
            {
                words = EnglishOrdinal(words);
            }

            return char.ToUpperInvariant(words[0]) + words[1..];
        }

        return decimalText;
    }

    private const string Aiueo = "アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワヲン";

    private const string Iroha = "イロハニホヘトチリヌルヲワカヨタレソツネナラムウヰノオクヤマケフコエテアサキユメミシヱヒモセスン";

    private static string Cycle(string letters, int value) =>
        value >= 1 ? letters[(value - 1) % letters.Length].ToString() : value.ToString(CultureInfo.InvariantCulture);

    // A katakana in its half-width form; ヰ and ヱ have none, and stay as they are.
    private static string HalfWidth(string kana)
    {
        const string full = "アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワヲン";
        const string half = "ｱｲｳｴｵｶｷｸｹｺｻｼｽｾｿﾀﾁﾂﾃﾄﾅﾆﾇﾈﾉﾊﾋﾌﾍﾎﾏﾐﾑﾒﾓﾔﾕﾖﾗﾘﾙﾚﾛﾜｦﾝ";
        var at = full.IndexOf(kana, StringComparison.Ordinal);
        return at < 0 ? kana : half[at].ToString();
    }

    private static string Roman(int value)
    {
        if (value < 1)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        // Word writes the thousands over 3999 as more M (4000 is MMMM).
        var builder = new StringBuilder(new string('M', value / 1000));
        value %= 1000;
        foreach (var (number, text) in new (int, string)[]
        {
            (900, "CM"), (500, "D"), (400, "CD"), (100, "C"),
            (90, "XC"), (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I")
        })
        {
            while (value >= number)
            {
                builder.Append(text);
                value -= number;
            }
        }

        return builder.ToString();
    }

    // A number in kanji, as Word writes it: 十一, 百, 千, 一万, 十万 (japaneseCounting); 壱拾壱, 壱百, 壱阡, 壱萬 (japaneseLegal).
    private static string KanjiNumber(int value, bool legal)
    {
        var digits = legal ? "〇壱弐参四伍六七八九" : "〇一二三四五六七八九";
        var units = legal ? "拾百阡" : "十百千";
        var myriad = legal ? "萬" : "万";

        string BelowMyriad(int part)
        {
            var text = new StringBuilder();
            for (var (unit, power) = (2, 1000); power >= 10; unit--, power /= 10)
            {
                var digit = part / power % 10;
                if (digit > 0)
                {
                    // 一 is not written before 十, 百 and 千; 壱 is written before 拾, 百 and 阡.
                    if (digit > 1 || legal)
                    {
                        text.Append(digits[digit]);
                    }

                    text.Append(units[unit]);
                }
            }

            if (part % 10 > 0)
            {
                text.Append(digits[part % 10]);
            }

            return text.ToString();
        }

        if (value >= 100_000_000)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        var upper = value / 10_000;
        var lower = value % 10_000;
        return (upper > 0 ? BelowMyriad(upper) + myriad : string.Empty) + BelowMyriad(lower);
    }

    private static string OrdinalSuffix(int value) =>
        (value % 100) is 11 or 12 or 13 ? "th" : (value % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };

    private static readonly string[] Ones = ["", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven",
        "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"];

    private static readonly string[] Tens = ["", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];

    // 1 to 999999 in English words, as Word writes them: "one hundred one", "twenty-one".
    private static string EnglishNumber(int value)
    {
        string BelowThousand(int part)
        {
            var words = new List<string>();
            if (part >= 100)
            {
                words.Add(Ones[part / 100] + " hundred");
                part %= 100;
            }

            if (part >= 20)
            {
                words.Add(Tens[part / 10] + (part % 10 > 0 ? "-" + Ones[part % 10] : string.Empty));
            }
            else if (part > 0)
            {
                words.Add(Ones[part]);
            }

            return string.Join(' ', words);
        }

        var thousands = value / 1000;
        var rest = value % 1000;
        return string.Join(' ', new[] { thousands > 0 ? BelowThousand(thousands) + " thousand" : string.Empty, BelowThousand(rest) }
            .Where(w => w.Length > 0));
    }

    // The last word of a number in words made an ordinal: "twenty-one" is "twenty-first".
    private static string EnglishOrdinal(string words)
    {
        var at = Math.Max(words.LastIndexOf(' '), words.LastIndexOf('-')) + 1;
        var last = words[at..];
        var ordinal = last switch
        {
            "one" => "first", "two" => "second", "three" => "third", "five" => "fifth", "eight" => "eighth", "nine" => "ninth",
            "twelve" => "twelfth",
            _ when last.EndsWith('y') => last[..^1] + "ieth",
            _ => last + "th",
        };
        return words[..at] + ordinal;
    }

    [GeneratedRegex("%([1-9])")]
    private static partial Regex Placeholder();
}
