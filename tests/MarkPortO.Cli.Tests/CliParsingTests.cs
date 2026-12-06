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

using MarkPortO.Cli;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Settings;
using MarkPortO.Core.Tests.Fixtures;

namespace MarkPortO.Cli.Tests;

public class CliParsingTests
{
    private static AppSettings FromFile(Action<AppSettings>? change = null)
    {
        var settings = AppSettings.CreateDefault();
        settings.Output.Folder = @"D:\from-file";
        settings.Input.Paths = [@"D:\file-input"];
        change?.Invoke(settings);
        return settings;
    }

    private static AppSettings Resolved(ConvertArgs args, AppSettings file)
    {
        var (settings, errors) = ConvertArgsResolver.Resolve(args, file);
        Assert.True(settings is not null, string.Join("; ", errors));
        return settings!;
    }

    [Theory]
    [InlineData("notepm", TableStyle.NotePm)]
    [InlineData("pipe", TableStyle.Pipe)]
    [InlineData("HTML", TableStyle.Html)]
    public void TheTableStyle_IsReadByItsName_AndTheOptionWinsOverTheSettingsFileAndThePreset(string text, TableStyle expected)
    {
        Assert.Equal(expected, Resolved(new ConvertArgs { TableStyle = text }, FromFile()).Output.TableStyle); // FR-160
        Assert.Equal(expected, Resolved(new ConvertArgs { TableStyle = text, Preset = "rag" }, FromFile()).Output.TableStyle);
        Assert.Equal(expected, ConvertArgsResolver.TryTableStyle(text));
        Assert.Equal(expected, Resolved(new ConvertArgs { TableStyle = text }, FromFile(s => s.Output.TableStyle = TableStyle.Html)).Output.TableStyle);
    }

    [Fact]
    public void TheTableStyle_IsTheOneOfTheSettingsFile_WhenTheOptionIsNotGiven_AndAnUnknownNameIsAnError()
    {
        Assert.Equal(TableStyle.NotePm, Resolved(new ConvertArgs(), FromFile()).Output.TableStyle);
        Assert.Equal(TableStyle.Pipe, Resolved(new ConvertArgs(), FromFile(s => s.Output.TableStyle = TableStyle.Pipe)).Output.TableStyle);
        Assert.Null(ConvertArgsResolver.TryTableStyle("markdown"));
        Assert.Null(ConvertArgsResolver.TryTableStyle(null));

        var (settings, errors) = ConvertArgsResolver.Resolve(new ConvertArgs { TableStyle = "markdown" }, FromFile());

        Assert.Null(settings);
        Assert.Contains(errors, e => e.StartsWith("--table-style", StringComparison.Ordinal) && e.Contains("notepm, pipe, html"));
    }

    [Fact]
    public void WhenNothingIsGiven_TheSettingsFileDecides()
    {
        var file = FromFile(s => { s.Images.Dpi = 200; s.Input.Recurse = true; s.Steps.Step2 = false; });

        var settings = Resolved(new ConvertArgs(), file);

        Assert.Equal(200, settings.Images.Dpi);
        Assert.True(settings.Input.Recurse);
        Assert.False(settings.Steps.Step2);
        Assert.Equal(@"D:\from-file", settings.Output.Folder);
        Assert.Equal([@"D:\file-input"], settings.Input.Paths);
    }

    [Fact]
    public void TheCommandLineWinsOverTheSettingsFile()
    {
        var file = FromFile(s => { s.Images.Dpi = 200; s.Input.Recurse = true; s.Steps.Step2 = false; s.Input.IncludeHiddenSheets = true; s.Input.IncludeHiddenSlides = true; });
        var args = new ConvertArgs
        {
            Inputs = [@"D:\cli-input"],
            Out = @"D:\cli-out",
            Dpi = 100,
            Recurse = false,
            IncludeHidden = false,
            Step2 = "on",
            Types = "xlsx, pptx",
            Engine = "libreoffice",
        };

        var settings = Resolved(args, file);

        Assert.Equal(100, settings.Images.Dpi);
        Assert.False(settings.Input.Recurse);
        Assert.False(settings.Input.IncludeHiddenSheets);
        Assert.False(settings.Input.IncludeHiddenSlides);
        Assert.True(settings.Steps.Step2);
        Assert.Equal(@"D:\cli-out", settings.Output.Folder);
        Assert.Equal([@"D:\cli-input"], settings.Input.Paths);
        Assert.Equal([DocumentKind.Xlsx, DocumentKind.Pptx], settings.Input.Types);
        Assert.Equal(EngineKind.LibreOffice, settings.Engine.Kind);
    }

    [Fact]
    public void ResolvingNeverChangesTheSettingsThatWereRead()
    {
        var file = FromFile(s => s.Images.Dpi = 200);

        Resolved(new ConvertArgs { Dpi = 100, Out = @"D:\other" }, file);

        Assert.Equal(200, file.Images.Dpi);
        Assert.Equal(@"D:\from-file", file.Output.Folder);
    }

    [Theory]
    [InlineData("docx", new[] { DocumentKind.Docx })]
    [InlineData("DOCX,xlsx", new[] { DocumentKind.Docx, DocumentKind.Xlsx })]
    [InlineData("pptx;docx pptx", new[] { DocumentKind.Pptx, DocumentKind.Docx })]
    public void Types_AreReadFromAList(string text, DocumentKind[] expected)
    {
        Assert.Equal(expected, Resolved(new ConvertArgs { Types = text }, FromFile()).Input.Types);
    }

    [Theory]
    [InlineData("pdf", new[] { DocumentKind.Pdf })]
    [InlineData("docx, PDF", new[] { DocumentKind.Docx, DocumentKind.Pdf })]
    public void Pdf_IsAType(string text, DocumentKind[] expected)
    {
        Assert.Equal(expected, Resolved(new ConvertArgs { Types = text }, FromFile()).Input.Types);
    }

    [Fact]
    public void PdfText_IsOnByDefault_AndTheOptionTurnsItOffOrOn()
    {
        Assert.True(Resolved(new ConvertArgs(), FromFile()).Input.UsePdfText);
        Assert.False(Resolved(new ConvertArgs { PdfText = "off" }, FromFile()).Input.UsePdfText);
        Assert.True(Resolved(new ConvertArgs { PdfText = "on" }, FromFile(s => s.Input.UsePdfText = false)).Input.UsePdfText);
        Assert.False(Resolved(new ConvertArgs(), FromFile(s => s.Input.UsePdfText = false)).Input.UsePdfText);
    }

    [Fact]
    public void Pictures_IsOffByDefault_AndTheOptionTurnsItOnOrOff()
    {
        Assert.False(Resolved(new ConvertArgs(), FromFile()).Input.ExtractPictures);
        Assert.True(Resolved(new ConvertArgs { Pictures = "on" }, FromFile()).Input.ExtractPictures);
        Assert.False(Resolved(new ConvertArgs { Pictures = "off" }, FromFile(s => s.Input.ExtractPictures = true)).Input.ExtractPictures);
        Assert.True(Resolved(new ConvertArgs(), FromFile(s => s.Input.ExtractPictures = true)).Input.ExtractPictures);
    }

    [Fact]
    public void PageImage_IsAReferenceByDefault_AndCanBeAnImage()
    {
        Assert.Equal(PageImageStyle.Reference, Resolved(new ConvertArgs(), FromFile()).Steps.PageImage);
        Assert.Equal(PageImageStyle.Image, Resolved(new ConvertArgs { PageImage = "image" }, FromFile()).Steps.PageImage);
        Assert.Equal(PageImageStyle.Link, Resolved(new ConvertArgs { PageImage = "link" }, FromFile()).Steps.PageImage);
        Assert.Equal(PageImageStyle.Reference, Resolved(new ConvertArgs { PageImage = "Reference" }, FromFile(s => s.Steps.PageImage = PageImageStyle.Image)).Steps.PageImage);
        Assert.Equal(PageImageStyle.Image, Resolved(new ConvertArgs(), FromFile(s => s.Steps.PageImage = PageImageStyle.Image)).Steps.PageImage);
    }

    [Fact]
    public void ChartPictures_IsOnByDefault_AndCanBeTurnedOff()
    {
        Assert.True(Resolved(new ConvertArgs(), FromFile()).Input.ChartPictures);
        Assert.False(Resolved(new ConvertArgs { ChartPictures = "off" }, FromFile()).Input.ChartPictures);
        Assert.True(Resolved(new ConvertArgs { ChartPictures = "on" }, FromFile(s => s.Input.ChartPictures = false)).Input.ChartPictures);
    }

    [Fact]
    public void GroupShapes_IsOnByDefault_AndCanBeTurnedOff()
    {
        Assert.True(Resolved(new ConvertArgs(), FromFile()).Input.GroupNearShapes);
        Assert.False(Resolved(new ConvertArgs { GroupShapes = "off" }, FromFile()).Input.GroupNearShapes);
        Assert.True(Resolved(new ConvertArgs { GroupShapes = "on" }, FromFile(s => s.Input.GroupNearShapes = false)).Input.GroupNearShapes);
    }

    [Fact]
    public void Shapes_IsOffByDefault_AndIsNotThePicturesOption()
    {
        Assert.False(Resolved(new ConvertArgs(), FromFile()).Input.ExtractShapes);
        var on = Resolved(new ConvertArgs { Shapes = "on" }, FromFile()).Input;
        Assert.True(on.ExtractShapes);
        Assert.False(on.ExtractPictures);
        Assert.False(Resolved(new ConvertArgs { Shapes = "off" }, FromFile(s => s.Input.ExtractShapes = true)).Input.ExtractShapes);
    }

    [Fact]
    public void Step3Mode_SetsHowStep3UsesTheVlm_AndTheSettingsAddToTheText()
    {
        Assert.Equal(Step3Mode.Supplement, Resolved(new ConvertArgs(), FromFile()).Steps.Step3Mode);
        Assert.Equal(Step3Mode.Transcribe, Resolved(new ConvertArgs { Step3Mode = "transcribe" }, FromFile()).Steps.Step3Mode);
        Assert.Equal(Step3Mode.Supplement, Resolved(new ConvertArgs { Step3Mode = "Supplement" }, FromFile(s => s.Steps.Step3Mode = Step3Mode.Transcribe)).Steps.Step3Mode);

        var (settings, errors) = ConvertArgsResolver.Resolve(new ConvertArgs { Step3Mode = "both" }, FromFile());
        Assert.Null(settings);
        Assert.Contains(errors, e => e.StartsWith("--step3-mode", StringComparison.Ordinal) && e.Contains("both"));
    }

    [Fact]
    public void APreset_SetsTheSteps_AndAnOptionGivenWithIt_WinsOverIt()
    {
        var rag = Resolved(new ConvertArgs { Preset = "rag" }, FromFile());
        Assert.False(rag.Input.Emphasis);
        Assert.True(rag.Steps.Step2);
        Assert.True(rag.Output.StructureNote);
        Assert.True(rag.Output.Chunks); // FR-152
        Assert.Equal("rag", rag.PresetSelected);
        Assert.False(rag.Steps.Step3); // no VLM connection is chosen: the preset does not turn Step3 on, so the conversion can start

        var withVlm = Resolved(new ConvertArgs { Preset = "rag" }, FromFile(s =>
        {
            s.Vlm.Connections = [new ConnectionProfile { Name = "local", BaseUrl = "http://localhost:1234/v1", Model = "m" }];
            s.Vlm.Selected = "local";
        }));
        Assert.True(withVlm.Steps.Step3);

        var human = Resolved(new ConvertArgs { Preset = "human", StructureNote = "on", Step3Mode = "transcribe" }, FromFile());
        Assert.True(human.Input.Emphasis);
        Assert.True(human.Output.StructureNote); // the option, not the preset
        Assert.False(human.Output.Chunks);
        Assert.False(Resolved(new ConvertArgs { Preset = "rag", Chunks = "off" }, FromFile()).Output.Chunks);
        Assert.True(Resolved(new ConvertArgs { Chunks = "ON" }, FromFile()).Output.Chunks);
        Assert.True(Resolved(new ConvertArgs { ExcelPerSheet = "on" }, FromFile()).Output.ExcelPerSheet); // FR-153
        Assert.False(Resolved(new ConvertArgs { Preset = "rag" }, FromFile()).Output.ExcelPerSheet); // not in a preset
        Assert.Equal(FolderLayout.Contents, Resolved(new ConvertArgs { FolderLayout = "Contents" }, FromFile()).Output.FolderLayout); // FR-154
        Assert.Equal(Step3Mode.Transcribe, human.Steps.Step3Mode);

        var (settings, errors) = ConvertArgsResolver.Resolve(new ConvertArgs { Preset = "nothing" }, FromFile());
        Assert.Null(settings);
        Assert.Contains(errors, e => e.StartsWith("--preset", StringComparison.Ordinal) && e.Contains("nothing"));
    }

    [Fact]
    public void AnInvalidPdfText_IsReportedWithTheOptionName()
    {
        var (settings, errors) = ConvertArgsResolver.Resolve(new ConvertArgs { PdfText = "maybe" }, FromFile());

        Assert.Null(settings);
        Assert.Contains(errors, e => e.StartsWith("--pdf-text", StringComparison.Ordinal) && e.Contains("maybe"));
    }

    [Theory]
    [InlineData("--types", "doc")]
    [InlineData("--engine", "word")]
    [InlineData("--step2", "maybe")]
    [InlineData("--step3", "1")]
    public void InvalidValues_AreReportedWithTheOptionName(string option, string value)
    {
        var args = option switch
        {
            "--types" => new ConvertArgs { Types = value },
            "--engine" => new ConvertArgs { Engine = value },
            "--step2" => new ConvertArgs { Step2 = value },
            _ => new ConvertArgs { Step3 = value },
        };

        var (settings, errors) = ConvertArgsResolver.Resolve(args, FromFile());

        Assert.Null(settings);
        Assert.Contains(errors, e => e.StartsWith(option, StringComparison.Ordinal) && e.Contains(value));
    }

    [Theory]
    [InlineData(71)]
    [InlineData(601)]
    public void ADpiOutsideTheRange_IsRejected(int dpi)
    {
        var (settings, errors) = ConvertArgsResolver.Resolve(new ConvertArgs { Dpi = dpi }, FromFile());

        Assert.Null(settings);
        Assert.Contains(errors, e => e.Contains("images.dpi") && e.Contains("72") && e.Contains("600"));
    }

    [Fact]
    public void NoInputAnywhere_IsRejected()
    {
        var file = FromFile(s => s.Input.Paths = []);

        var (settings, errors) = ConvertArgsResolver.Resolve(new ConvertArgs(), file);

        Assert.Null(settings);
        Assert.Contains(errors, e => e.Contains("No input"));
    }

    [Fact]
    public void NoOutputFolderAnywhere_IsRejected()
    {
        var file = FromFile(s => s.Output.Folder = string.Empty);

        var (settings, errors) = ConvertArgsResolver.Resolve(new ConvertArgs(), file);

        Assert.Null(settings);
        Assert.Contains(errors, e => e.Contains("output.folder"));
    }

    [Fact]
    public void Step3_WithoutAConnection_IsRejected()
    {
        var (settings, errors) = ConvertArgsResolver.Resolve(new ConvertArgs { Step3 = "on" }, FromFile());

        Assert.Null(settings);
        Assert.Contains(errors, e => e.Contains("vlm.selected"));
    }

    // ---- parsing of the command line itself ----

    [Fact]
    public async Task UnknownOption_IsReportedAsInvalidArguments()
    {
        var run = await Cli.RunAsync("convert", "x.docx", "--no-such-option");

        Assert.Equal(ExitCodes.InvalidArguments, run.ExitCode);
        Assert.Contains("--no-such-option", run.Error);
    }

    [Fact]
    public async Task DpiThatIsNotANumber_IsReportedAsInvalidArguments()
    {
        var run = await Cli.RunAsync("convert", "x.docx", "--dpi", "high");

        Assert.Equal(ExitCodes.InvalidArguments, run.ExitCode);
    }

    [Fact]
    public async Task ASettingsFileThatDoesNotExist_IsReported_WhenNamedExplicitly()
    {
        using var temp = new TempDir();

        var run = await Cli.RunAsync("convert", "x.docx", "--settings", temp.Combine("missing.json"), "--out", temp.Combine("o"));

        Assert.Equal(ExitCodes.InvalidArguments, run.ExitCode);
        Assert.Contains("missing.json", run.Error);
    }

    [Fact]
    public async Task ASettingsFileWithInvalidValues_IsReportedWithTheOffendingKey()
    {
        using var temp = new TempDir();
        var settingsPath = temp.Combine("settings.json");
        File.WriteAllText(settingsPath, "{ \"images\": { \"dpi\": 9999 } }");

        var run = await Cli.RunAsync("convert", "x.docx", "--settings", settingsPath, "--out", temp.Combine("o"));

        Assert.Equal(ExitCodes.InvalidArguments, run.ExitCode);
        Assert.Contains("images.dpi", run.Error);
    }

    [Fact]
    public async Task TheSettingsFile_IsNeverWrittenBack()
    {
        using var temp = new TempDir();
        var settingsPath = temp.Combine("settings.json");
        File.WriteAllText(settingsPath, "{ \"images\": { \"dpi\": 200 } }");
        var before = File.ReadAllText(settingsPath);

        await Cli.RunAsync("convert", temp.Combine("none.docx"), "--settings", settingsPath, "--out", temp.Combine("o"), "--dpi", "100");

        Assert.Equal(before, File.ReadAllText(settingsPath));
    }

    [Fact]
    public async Task Help_ListsTheConvertCommand()
    {
        var run = await Cli.RunAsync("--help");

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("convert", run.Output);
    }

    [Fact]
    public async Task ConvertHelp_ListsTheDocumentedOptions()
    {
        var run = await Cli.RunAsync("convert", "--help");

        foreach (var option in new[] { "--settings", "--out", "--types", "--recurse", "--include-hidden", "--engine", "--dpi", "--step2", "--step3", "--connection", "--resume", "--job", "--retry-failed", "--result", "--quiet" })
        {
            Assert.Contains(option, run.Output);
        }
    }

    [Theory]
    [InlineData("columns", MarkPortO.Core.Jobs.Models.ExcelRange.Columns)]
    [InlineData("sheet", MarkPortO.Core.Jobs.Models.ExcelRange.Sheet)]
    [InlineData("rows", MarkPortO.Core.Jobs.Models.ExcelRange.Columns)]
    [InlineData("print-area", MarkPortO.Core.Jobs.Models.ExcelRange.PrintArea)]
    [InlineData("PrintArea", MarkPortO.Core.Jobs.Models.ExcelRange.PrintArea)]
    public void TheExcelRangeIsTakenFromTheCommandLine(string text, MarkPortO.Core.Jobs.Models.ExcelRange expected)
    {
        var settings = Resolved(new ConvertArgs { ExcelRange = text }, FromFile());

        Assert.Equal(expected, settings.Images.ExcelRange);
    }

    [Fact]
    public void TheHiddenSheetsAndTheHiddenSlides_CanBeSetApartAfterTheOneFlagForBoth()
    {
        var both = Resolved(new ConvertArgs { IncludeHidden = true }, FromFile());
        Assert.True(both.Input.IncludeHiddenSheets);
        Assert.True(both.Input.IncludeHiddenSlides);

        var apart = Resolved(new ConvertArgs { IncludeHidden = true, IncludeHiddenSlides = false }, FromFile());
        Assert.True(apart.Input.IncludeHiddenSheets);
        Assert.False(apart.Input.IncludeHiddenSlides);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheTextOutsideTheSlide_IsTakenFromTheCommandLine(bool on)
    {
        var settings = Resolved(new ConvertArgs { IncludeOffSlideText = on }, FromFile());

        Assert.Equal(on, settings.Input.IncludeOffSlideText);
    }

    [Fact]
    public void Emphasis_IsOnWithoutAnOption_AndTheCommandLineSetsIt()
    {
        Assert.True(Resolved(new ConvertArgs(), FromFile()).Input.Emphasis);
        Assert.False(Resolved(new ConvertArgs { Emphasis = false }, FromFile()).Input.Emphasis);
        Assert.True(Resolved(new ConvertArgs { Emphasis = true }, FromFile()).Input.Emphasis);
    }

    [Fact]
    public void AnUnknownExcelRange_IsAnError()
    {
        var (settings, errors) = ConvertArgsResolver.Resolve(new ConvertArgs { ExcelRange = "everything" }, FromFile());

        Assert.Null(settings);
        Assert.Contains(errors, e => e.Contains("--excel-range", StringComparison.Ordinal));
    }

    [Fact]
    public void ThePromptOption_ChoosesThePromptOfEveryKindThatHasIt()
    {
        var settings = Resolved(new ConvertArgs { Prompt = "cloud" }, FromFile());

        foreach (var kind in Enum.GetValues<DocumentKind>())
        {
            Assert.Equal(PromptPresets.CloudName, settings.Vlm.Prompts.VariantsOf(kind).Selected);
        }

        var one = Resolved(new ConvertArgs { Prompt = "local", PromptXlsx = "standard" }, FromFile());
        Assert.Equal(PromptPresets.LocalName, one.Vlm.Prompts.DocxVariants.Selected);
        Assert.Equal(string.Empty, one.Vlm.Prompts.XlsxVariants.Selected);
    }

    [Fact]
    public void APromptThatIsNotThere_IsAnError()
    {
        var (_, errors) = ConvertArgsResolver.Resolve(new ConvertArgs { Prompt = "nothing" }, FromFile());
        Assert.Contains(errors, e => e.Contains("--prompt", StringComparison.Ordinal));

        var (_, kindErrors) = ConvertArgsResolver.Resolve(new ConvertArgs { PromptPdf = "nothing" }, FromFile());
        Assert.Contains(kindErrors, e => e.Contains("--prompt-pdf", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("text", MathStyle.Text)]
    [InlineData("LaTeX", MathStyle.Latex)]
    public void TheMathStyle_IsReadByItsName_AndTheOptionWinsOverTheSettingsFileAndThePreset(string text, MathStyle expected)
    {
        Assert.Equal(expected, Resolved(new ConvertArgs { Math = text }, FromFile()).Output.MathStyle); // FR-200
        Assert.Equal(expected, Resolved(new ConvertArgs { Math = text, Preset = "rag" }, FromFile()).Output.MathStyle);
        Assert.Equal(expected, ConvertArgsResolver.TryMathStyle(text));
        Assert.Equal(expected, Resolved(new ConvertArgs { Math = text }, FromFile(s => s.Output.MathStyle = MathStyle.Latex)).Output.MathStyle);
    }

    [Fact]
    public void TheMathStyle_IsTheOneOfTheSettingsFile_WhenTheOptionIsNotGiven_AndAnUnknownNameIsAnError()
    {
        Assert.Equal(MathStyle.Text, Resolved(new ConvertArgs(), FromFile()).Output.MathStyle);
        Assert.Equal(MathStyle.Latex, Resolved(new ConvertArgs(), FromFile(s => s.Output.MathStyle = MathStyle.Latex)).Output.MathStyle);
        Assert.Null(ConvertArgsResolver.TryMathStyle("tex"));
        Assert.Null(ConvertArgsResolver.TryMathStyle(null));

        var (_, errors) = ConvertArgsResolver.Resolve(new ConvertArgs { Math = "tex" }, FromFile());
        Assert.Contains(errors, e => e.StartsWith("--math", StringComparison.Ordinal) && e.Contains("text, latex"));
    }
}
