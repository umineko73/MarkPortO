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
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Settings;

namespace MarkPortO.Core.Tests.Settings;

/// <summary>FR-200: the way equations are written is a setting, a condition, a preset and a part of the job.</summary>
public class MathStyleSettingsTests
{
    [Fact]
    public void TheDefault_IsText_AndFilesFromBeforeHaveIt()
    {
        Assert.Equal(MathStyle.Text, AppSettings.CreateDefault().Output.MathStyle);
        Assert.Equal(MathStyle.Text, JsonDefaults.Deserialize<AppSettings>("{\"output\":{\"folder\":\"D:\\\\out\"}}")!.Output.MathStyle);
        Assert.Equal(MathStyle.Text, new ConditionSet().MathStyle);
        Assert.Equal(MathStyle.Text, JsonDefaults.Deserialize<ConversionPreset>("{\"name\":\"mine\"}")!.MathStyle);
        Assert.Equal(MathStyle.Text, JsonDefaults.Deserialize<OptionsSnapshot>("{\"dpi\":150}")!.MathStyle);
        var old = JsonDefaults.Deserialize<DocumentRecord>("{\"docId\":\"d0001\",\"step1\":\"done\"}")!;
        Assert.Equal(MathStyle.Text, old.MathStyle);
        Assert.False(old.MathRead);
    }

    [Fact]
    public void TheSettingsFile_WritesTheStyleByItsName_AndReadsItBack()
    {
        var settings = AppSettings.CreateDefault();
        settings.Output.MathStyle = MathStyle.Latex;

        var text = JsonDefaults.Serialize(settings);

        Assert.Contains("\"mathStyle\": \"latex\"", text);
        Assert.Equal(MathStyle.Latex, JsonDefaults.Deserialize<AppSettings>(text)!.Output.MathStyle);
    }

    [Fact]
    public void TheConditionsAndThePresets_CarryTheStyle_AndChangingItIsAChange()
    {
        var from = AppSettings.CreateDefault();
        from.Output.MathStyle = MathStyle.Latex;
        var to = AppSettings.CreateDefault();

        var set = ConditionSet.From(from);
        Assert.False(set.SameAs(ConditionSet.From(to)));
        Assert.Contains(set.Differences(ConditionSet.From(to)), d => d.Contains("Latex", StringComparison.Ordinal));
        set.ApplyTo(to);
        Assert.Equal(MathStyle.Latex, to.Output.MathStyle);
        Assert.True(set.SameAs(ConditionSet.From(to)));

        var settings = AppSettings.CreateDefault();
        var mine = ConversionPreset.From(settings, "mine");
        Assert.True(mine.Matches(settings));
        settings.Output.MathStyle = MathStyle.Latex;
        Assert.False(mine.Matches(settings));
        var latex = ConversionPreset.From(settings, "latex");
        settings.Output.MathStyle = MathStyle.Text;
        latex.ApplyTo(settings);
        Assert.Equal(MathStyle.Latex, settings.Output.MathStyle);
        Assert.All(ConversionPreset.BuiltIn, p => Assert.Equal(MathStyle.Text, p.MathStyle));
    }

    [Theory]
    [InlineData("ja", "数式: LaTeX")]
    [InlineData("en", "Equations: LaTeX")]
    public void TheSummary_SaysLaTeX_AndIsSilentForText(string culture, string expected)
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            var settings = AppSettings.CreateDefault();
            var usual = ConditionSummary.Build(settings);
            settings.Output.MathStyle = MathStyle.Latex;

            Assert.Contains(expected, ConditionSummary.Build(settings), StringComparison.Ordinal);
            Assert.DoesNotContain(expected, usual, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }

    [Fact]
    public void TheJobAndTheDocument_KeepTheStyle()
    {
        var options = new OptionsSnapshot { MathStyle = MathStyle.Latex };
        var document = new DocumentRecord { DocId = "d0001", MathStyle = MathStyle.Latex, MathRead = true };

        Assert.Equal(MathStyle.Latex, JsonDefaults.Deserialize<OptionsSnapshot>(JsonDefaults.Serialize(options))!.MathStyle);
        var back = JsonDefaults.Deserialize<DocumentRecord>(JsonDefaults.Serialize(document))!;
        Assert.Equal(MathStyle.Latex, back.MathStyle);
        Assert.True(back.MathRead);
    }
}
