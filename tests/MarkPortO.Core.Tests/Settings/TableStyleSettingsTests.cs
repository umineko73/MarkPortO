// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 umineko73

using System.Globalization;
using System.Text.Json;
using MarkPortO.Core.Jobs;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Markdown;
using MarkPortO.Core.Settings;
using MarkPortO.Core.Tests.Fixtures;

namespace MarkPortO.Core.Tests.Settings;

/// <summary>FR-160: the way tables are written goes through the settings, the conditions, the presets, the job and the record.</summary>
public class TableStyleSettingsTests
{
    [Fact]
    public void TheDefault_IsNotePm_AndASettingsFileFromBeforeHasIt()
    {
        Assert.Equal(TableStyle.NotePm, AppSettings.CreateDefault().Output.TableStyle);
        var old = JsonDefaults.Deserialize<AppSettings>("{\"output\":{\"folder\":\"D:\\\\out\"}}")!;
        Assert.Equal(TableStyle.NotePm, old.Output.TableStyle);
        Assert.Equal("D:\\out", old.Output.Folder);
        Assert.Equal(TableStyle.NotePm, new ConditionSet().TableStyle);
        Assert.Equal(TableStyle.NotePm, JsonDefaults.Deserialize<ConversionPreset>("{\"name\":\"mine\"}")!.TableStyle);
    }

    [Fact]
    public void TheSettingsFile_WritesTheStyleByItsName_AndReadsItBack()
    {
        var settings = AppSettings.CreateDefault();
        settings.Output.TableStyle = TableStyle.Html;

        var text = JsonDefaults.Serialize(settings);

        Assert.Contains("\"tableStyle\": \"html\"", text);
        Assert.Equal(TableStyle.Html, JsonDefaults.Deserialize<AppSettings>(text)!.Output.TableStyle);
    }

    [Fact]
    public void TheConditions_CarryTheStyle_ApplyItAndSayThatItDiffers()
    {
        var from = AppSettings.CreateDefault();
        from.Output.TableStyle = TableStyle.Pipe;
        var to = AppSettings.CreateDefault();

        var set = ConditionSet.From(from);
        Assert.False(set.SameAs(ConditionSet.From(to)));
        Assert.Contains(set.Differences(ConditionSet.From(to)), d => d.Contains("Pipe", StringComparison.Ordinal));
        set.ApplyTo(to);

        Assert.Equal(TableStyle.Pipe, to.Output.TableStyle);
        Assert.True(set.SameAs(ConditionSet.From(to)));
        Assert.Equal(TableStyle.Pipe, JsonDefaults.Deserialize<ConditionSet>(JsonDefaults.Serialize(set))!.TableStyle);
    }

    [Fact]
    public void ThePresets_CarryTheStyle_AndChangingItIsAChangeOfThePreset()
    {
        var settings = AppSettings.CreateDefault();
        var mine = ConversionPreset.From(settings, "mine");
        Assert.True(mine.Matches(settings));

        settings.Output.TableStyle = TableStyle.Html;
        Assert.False(mine.Matches(settings));
        var html = ConversionPreset.From(settings, "html");
        Assert.Equal(TableStyle.Html, html.TableStyle);
        settings.Output.TableStyle = TableStyle.NotePm;
        html.ApplyTo(settings);
        Assert.Equal(TableStyle.Html, settings.Output.TableStyle);
        Assert.All(ConversionPreset.BuiltIn, p => Assert.Equal(TableStyle.NotePm, p.TableStyle));
    }

    [Theory]
    [InlineData("ja", TableStyle.Pipe, "表: 通常のパイプ表")]
    [InlineData("ja", TableStyle.Html, "表: HTML表")]
    [InlineData("en", TableStyle.Pipe, "Tables: plain pipe")]
    [InlineData("en", TableStyle.Html, "Tables: HTML")]
    public void TheSummary_SaysAStyleThatIsNotTheUsualOne_AndIsSilentForTheUsualOne(string culture, TableStyle style, string expected)
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            var settings = AppSettings.CreateDefault();
            var usual = ConditionSummary.Build(settings);
            settings.Output.TableStyle = style;

            Assert.Contains(expected, ConditionSummary.Build(settings), StringComparison.Ordinal);
            Assert.DoesNotContain(expected, usual, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }

    [Fact]
    public void TheJobAndTheDocument_KeepTheStyle_AndOnesFromBeforeHaveTheNotePmStyle()
    {
        var options = new OptionsSnapshot { TableStyle = TableStyle.Pipe };
        var document = new DocumentRecord { DocId = "d0001", TableStyle = TableStyle.Html };

        Assert.Equal(TableStyle.Pipe, JsonDefaults.Deserialize<OptionsSnapshot>(JsonDefaults.Serialize(options))!.TableStyle);
        Assert.Equal(TableStyle.Html, JsonDefaults.Deserialize<DocumentRecord>(JsonDefaults.Serialize(document))!.TableStyle);
        Assert.Equal(TableStyle.NotePm, JsonDefaults.Deserialize<OptionsSnapshot>("{\"dpi\":150}")!.TableStyle);
        Assert.Equal(TableStyle.NotePm, JsonDefaults.Deserialize<DocumentRecord>("{\"docId\":\"d0001\",\"step1\":\"done\"}")!.TableStyle);
    }

    [Theory]
    [InlineData(TableStyle.NotePm, "notePm")]
    [InlineData(TableStyle.Pipe, "pipe")]
    [InlineData(TableStyle.Html, "html")]
    public void TheRecordOfTheConversion_SaysTheStyle_AndALaterReadOfTheRecordFindsIt(TableStyle style, string name)
    {
        using var dir = new TempDir();
        var folder = dir.Combine("out", "book");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "book.md"), "#");
        var job = new JobState
        {
            JobId = Guid.NewGuid(),
            CreatedAt = DateTime.UtcNow,
            OutputRoot = dir.Combine("out"),
            Options = new OptionsSnapshot { Types = [DocumentKind.Docx], TableStyle = style },
        };
        var document = new DocumentRecord
        {
            DocId = "d0001",
            SourcePath = dir.Combine("in", "book.docx"),
            DisplayName = "book.docx",
            Kind = DocumentKind.Docx,
            OutputFolder = folder,
            MarkdownLanguage = "en",
            Step1 = StepStatus.Done,
            Step2 = StepStatus.NotApplicable,
            Step3 = StepStatus.NotApplicable,
            TableStyle = style,
            Pages = [new PageRecord { Index = 1 }],
        };

        using var json = JsonDocument.Parse(ConversionRecord.Render(job, document));
        Assert.Equal(name, json.RootElement.GetProperty("conditions").GetProperty("tableStyle").GetString());

        ConversionRecord.Write(job, document);
        var past = Assert.Single(PastOutputs.LoadRecords(dir.Combine("out")));
        Assert.Equal(style, past.Document.TableStyle);
    }

    [Fact]
    public void ARecordFromBeforeTheSetting_IsReadAsTheNotePmStyle()
    {
        using var dir = new TempDir();
        var folder = dir.Combine("out", "book");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "book.md"), "#");
        var job = new JobState { JobId = Guid.NewGuid(), CreatedAt = DateTime.UtcNow, OutputRoot = dir.Combine("out"), Options = new OptionsSnapshot() };
        var document = new DocumentRecord
        {
            DocId = "d0001", SourcePath = dir.Combine("in", "book.docx"), DisplayName = "book.docx", Kind = DocumentKind.Docx,
            OutputFolder = folder, MarkdownLanguage = "en", Step1 = StepStatus.Done, Step2 = StepStatus.NotApplicable,
            Step3 = StepStatus.NotApplicable, Pages = [new PageRecord { Index = 1 }],
        };
        var text = ConversionRecord.Render(job, document);
        var old = System.Text.RegularExpressions.Regex.Replace(text, "\r?\n *\"tableStyle\": \"notePm\",?", string.Empty);
        Assert.DoesNotContain("tableStyle", old, StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(folder, ConversionRecord.FileName), old);

        var past = Assert.Single(PastOutputs.LoadRecords(dir.Combine("out")));

        Assert.Equal(TableStyle.NotePm, past.Document.TableStyle);
    }
}
