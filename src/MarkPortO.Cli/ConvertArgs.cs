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

using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Settings;

namespace MarkPortO.Cli;

/// <summary>The values given on the command line to <c>convert</c>. <c>null</c> means "not given": the settings decide.</summary>
public sealed record ConvertArgs
{
    public IReadOnlyList<string> Inputs { get; init; } = [];

    public string? SettingsPath { get; init; }

    public string? Out { get; init; }

    public string? Types { get; init; }

    public bool? Recurse { get; init; }

    /// <summary>Both hidden sheets and hidden slides; <see cref="IncludeHiddenSheets"/> and <see cref="IncludeHiddenSlides"/> set one and
    /// are applied after it.</summary>
    public bool? IncludeHidden { get; init; }

    public bool? IncludeHiddenSheets { get; init; }

    public bool? IncludeHiddenSlides { get; init; }

    public bool? IncludeOffSlideText { get; init; }

    /// <summary>Mark bold and italic text (FR-101).</summary>
    public bool? Emphasis { get; init; }

    public string? PdfText { get; init; }

    /// <summary>on / off: save the pictures of a docx, pptx or xlsx (FR-133 to FR-135).</summary>
    public string? Pictures { get; init; }

    /// <summary>on / off: cut the drawn shapes of a pptx or xlsx out of the page image (FR-136).</summary>
    public string? Shapes { get; init; }

    public string? GroupShapes { get; init; }

    /// <summary>on / off: write a chart of a docx as a picture before its values.</summary>
    public string? ChartPictures { get; init; }

    public string? Engine { get; init; }

    public int? Dpi { get; init; }

    public string? ExcelRange { get; init; }

    /// <summary>The pages that Step 3 reads (FR-097); for one file.</summary>
    public string? Pages { get; init; }

    public string? Step2 { get; init; }

    public string? Step3 { get; init; }

    public string? VlmSeparate { get; init; }

    public string? Step1Tables { get; init; }

    public string? PageImage { get; init; }

    public string? DropRepeatedTables { get; init; }

    /// <summary>How Step 3 uses the VLM (FR-150): <c>supplement</c> or <c>transcribe</c>.</summary>
    public string? Step3Mode { get; init; }

    /// <summary>The preset of the conversion (FR-151): <c>human</c>, <c>rag</c> or the name of a preset of the settings.</summary>
    public string? Preset { get; init; }

    /// <summary>Write the description of the structure at the top of the Markdown (FR-151): on or off.</summary>
    public string? StructureNote { get; init; }

    /// <summary>Write the chunks for retrieval next to the Markdown (FR-152): on or off.</summary>
    public string? Chunks { get; init; }

    /// <summary>The token budget of the chunks (FR-190): a number, or 0 / off for none.</summary>
    public string? ChunkTokens { get; init; }

    /// <summary>Where the output of a folder goes (FR-154): folder or contents.</summary>
    public string? FolderLayout { get; init; }

    /// <summary>Write an xlsx as one Markdown for each sheet (FR-153): on or off.</summary>
    public string? ExcelPerSheet { get; init; }

    /// <summary>How the tables are written (FR-160): notepm, pipe or html.</summary>
    public string? TableStyle { get; init; }

    /// <summary>How the equations of Word and PowerPoint are written (FR-200): text or latex.</summary>
    public string? Math { get; init; }

    /// <summary>The name of the prompt for each kind that has it (FR-115).</summary>
    public string? Prompt { get; init; }

    public string? PromptDocx { get; init; }

    public string? PromptXlsx { get; init; }

    public string? PromptPptx { get; init; }

    public string? PromptPdf { get; init; }

    public string? ExtractorDocx { get; init; }

    public string? ExtractorXlsx { get; init; }

    public string? ExtractorPptx { get; init; }

    public string? ExtractorPdf { get; init; }

    public string? Connection { get; init; }

    /// <summary>The most pages Step 3 reads in a job; overrides the connection (FR-057).</summary>
    public int? MaxPages { get; init; }

    /// <summary>The most Step 3 may cost in US dollars; overrides the connection (FR-057).</summary>
    public double? MaxCost { get; init; }

    /// <summary>How many external commands run at the same time; overrides the connection (FR-044).</summary>
    public int? Parallel { get; init; }

    public bool Resume { get; init; }

    public string? Job { get; init; }

    public bool RetryFailed { get; init; }

    /// <summary>Convert only the files that changed since their last conversion in the output folder (FR-126).</summary>
    public bool ChangedOnly { get; init; }

    /// <summary>Write each file into the folder of its earlier conversion in the output folder, when it has one (FR-129).</summary>
    public string? SameFolder { get; init; }

    public string? ResultPath { get; init; }

    public bool Quiet { get; init; }
}

/// <summary>Combines the command line with the settings file: the command line wins (FR-025). Nothing is written back.</summary>
public static class ConvertArgsResolver
{
    /// <summary>
    /// Returns the settings to use for this run, or the problems found. The settings passed in are copied, not changed.
    /// </summary>
    /// <param name="args">The command line.</param>
    /// <param name="fromFile">The settings read from settings.json.</param>
    /// <param name="requireInputs">False when resuming: the inputs then only help to pick the job.</param>
    public static (AppSettings? Settings, IReadOnlyList<string> Errors) Resolve(ConvertArgs args,
        AppSettings fromFile, bool requireInputs = true)
    {
        var errors = new List<string>();

        // Work on a copy so the caller's settings stay as they were read.
        var settings = JsonDefaults.Deserialize<AppSettings>(JsonDefaults.Serialize(fromFile))!;

        // The preset first (FR-151): the options below are more particular, so they win over it.
        if (args.Preset is not null)
        {
            if (ConversionPreset.Find(settings, args.Preset) is { } preset)
            {
                preset.ApplyTo(settings);
                settings.PresetSelected = preset.Name;
            }
            else
            {
                errors.Add(
                    $"--preset: there is no preset named '{args.Preset}' (the built-in ones are {ConversionPreset.Human} and "
                    + $"{ConversionPreset.Rag}).");
            }
        }

        if (args.Inputs.Count > 0)
        {
            settings.Input.Paths = [.. args.Inputs];
        }

        if (args.Out is not null)
        {
            settings.Output.Folder = args.Out;
        }

        if (args.Types is not null)
        {
            var kinds = new List<DocumentKind>();
            foreach (var part in args.Types.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (Enum.TryParse<DocumentKind>(part, ignoreCase: true, out var kind) && Enum.IsDefined(kind))
                {
                    if (!kinds.Contains(kind))
                    {
                        kinds.Add(kind);
                    }
                }
                else
                {
                    errors.Add($"--types: '{part}' is not one of docx, xlsx, pptx, pdf.");
                }
            }

            settings.Input.Types = kinds;
        }

        if (args.Recurse is { } recurse)
        {
            settings.Input.Recurse = recurse;
        }

        if (args.IncludeHidden is { } includeHidden)
        {
            settings.Input.IncludeHiddenSheets = includeHidden;
            settings.Input.IncludeHiddenSlides = includeHidden;
        }

        if (args.IncludeHiddenSheets is { } includeHiddenSheets)
        {
            settings.Input.IncludeHiddenSheets = includeHiddenSheets;
        }

        if (args.IncludeHiddenSlides is { } includeHiddenSlides)
        {
            settings.Input.IncludeHiddenSlides = includeHiddenSlides;
        }

        if (args.IncludeOffSlideText is { } includeOffSlideText)
        {
            settings.Input.IncludeOffSlideText = includeOffSlideText;
        }

        if (args.Emphasis is { } emphasisOn)
        {
            settings.Input.Emphasis = emphasisOn;
        }

        if (args.Engine is not null)
        {
            if (Enum.TryParse<EngineKind>(args.Engine, ignoreCase: true, out var engine) && Enum.IsDefined(engine))
            {
                settings.Engine.Kind = engine;
            }
            else
            {
                errors.Add($"--engine: '{args.Engine}' is not one of office, libreoffice.");
            }
        }

        if (args.Dpi is { } dpi)
        {
            settings.Images.Dpi = dpi;
        }

        if (args.ExcelRange is not null)
        {
            if (string.Equals(args.ExcelRange, "rows", StringComparison.OrdinalIgnoreCase))
            {
                settings.Images.ExcelRange = ExcelRange.Columns; // "rows" was removed
            }
            else if (Enum.TryParse<ExcelRange>(args.ExcelRange.Replace("-", string.Empty, StringComparison.Ordinal),
                ignoreCase: true, out var excelRange) && Enum.IsDefined(excelRange))
            {
                settings.Images.ExcelRange = excelRange;
            }
            else
            {
                errors.Add($"--excel-range: '{args.ExcelRange}' is not one of columns, sheet, print-area.");
            }
        }

        ApplyOnOff("--pdf-text", args.PdfText, value => settings.Input.UsePdfText = value, errors);
        ApplyOnOff("--pictures", args.Pictures, value => settings.Input.ExtractPictures = value, errors);
        ApplyOnOff("--shapes", args.Shapes, value => settings.Input.ExtractShapes = value, errors);
        ApplyOnOff("--group-shapes", args.GroupShapes, value => settings.Input.GroupNearShapes = value, errors);
        ApplyOnOff("--chart-pictures", args.ChartPictures, value => settings.Input.ChartPictures = value, errors);
        ApplyOnOff("--step2", args.Step2, value => settings.Steps.Step2 = value, errors);
        ApplyOnOff("--step3", args.Step3, value => settings.Steps.Step3 = value, errors);
        ApplyOnOff("--vlm-separate", args.VlmSeparate, value => settings.Steps.VlmSeparate = value, errors);
        ApplyOnOff("--drop-repeated-tables", args.DropRepeatedTables, value => settings.Steps.DropRepeatedTables = value, errors);
        ApplyOnOff("--structure-note", args.StructureNote, value => settings.Output.StructureNote = value, errors);
        ApplyOnOff("--chunks", args.Chunks, value => settings.Output.Chunks = value, errors);
        if (args.ChunkTokens is not null)
        {
            if (TryChunkTokens(args.ChunkTokens) is { } tokens)
            {
                settings.Output.ChunkTokenBudget = tokens;
            }
            else
            {
                errors.Add($"--chunk-tokens: '{args.ChunkTokens}' is not off, 0, or a number from "
                    + $"{SettingsLimits.MinChunkTokens} to {SettingsLimits.MaxChunkTokens}.");
            }
        }

        ApplyOnOff("--excel-per-sheet", args.ExcelPerSheet, value => settings.Output.ExcelPerSheet = value, errors);
        ApplyOnOff("--same-folder", args.SameFolder, value => settings.Output.SameFolder = value, errors);
        foreach (var (kind, value) in new[]
        {
            (DocumentKind.Docx, args.ExtractorDocx), (DocumentKind.Xlsx, args.ExtractorXlsx),
            (DocumentKind.Pptx, args.ExtractorPptx), (DocumentKind.Pdf, args.ExtractorPdf)
        })
        {
            if (value is not null)
            {
                settings.Input.Extractors.Set(kind, value.Equals("builtin", StringComparison.OrdinalIgnoreCase) ? string.Empty : value);
            }
        }

        if (args.Step1Tables is not null)
        {
            if (TryStep1Tables(args.Step1Tables) is { } tables)
            {
                settings.Steps.Step1Tables = tables;
            }
            else
            {
                errors.Add($"--step1-tables: '{args.Step1Tables}' is not one of off, replace, omit.");
            }
        }

        if (args.Step3Mode is not null)
        {
            if (TryStep3Mode(args.Step3Mode) is { } mode)
            {
                settings.Steps.Step3Mode = mode;
            }
            else
            {
                errors.Add($"--step3-mode: '{args.Step3Mode}' is not one of supplement, transcribe.");
            }
        }

        if (args.FolderLayout is not null)
        {
            if (TryFolderLayout(args.FolderLayout) is { } layout)
            {
                settings.Output.FolderLayout = layout;
            }
            else
            {
                errors.Add($"--folder-layout: '{args.FolderLayout}' is not one of folder, contents.");
            }
        }

        if (args.Math is not null)
        {
            if (TryMathStyle(args.Math) is { } mathStyle)
            {
                settings.Output.MathStyle = mathStyle;
            }
            else
            {
                errors.Add($"--math: '{args.Math}' is not one of text, latex.");
            }
        }

        if (args.TableStyle is not null)
        {
            if (TryTableStyle(args.TableStyle) is { } tableStyle)
            {
                settings.Output.TableStyle = tableStyle;
            }
            else
            {
                errors.Add($"--table-style: '{args.TableStyle}' is not one of notepm, pipe, html.");
            }
        }

        if (args.PageImage is not null)
        {
            if (TryPageImage(args.PageImage) is { } style)
            {
                settings.Steps.PageImage = style;
            }
            else
            {
                errors.Add($"--page-image: '{args.PageImage}' is not one of image, reference, link.");
            }
        }

        ApplyPrompts(args, settings, errors);

        if (args.Connection is not null)
        {
            settings.Vlm.Selected = args.Connection;
        }

        if (settings.FindConnection(settings.Vlm.Selected) is { } chosen)
        {
            if (args.MaxPages is { } maxPages)
            {
                chosen.MaxPages = maxPages;
            }

            if (args.MaxCost is { } maxCost)
            {
                chosen.MaxCostUsd = maxCost;
            }

            if (args.Parallel is { } parallel)
            {
                chosen.Parallel = parallel;
            }
        }

        if (requireInputs && settings.Input.Paths.Count == 0)
        {
            errors.Add("No input was given. Name files or folders on the command line, or set input.paths in settings.json.");
        }

        errors.AddRange(settings.ValidateForRun());
        return errors.Count == 0 ? (settings, errors) : (null, errors);
    }

    /// <summary>
    /// <c>--prompt</c> names the prompt of every kind that has one of this name; <c>--prompt-xlsx</c> and the like name the prompt of one
    /// kind, which must have it (FR-115).
    /// </summary>
    private static void ApplyPrompts(ConvertArgs args, AppSettings settings, List<string> errors)
    {
        var prompts = settings.Vlm.Prompts;
        if (args.Prompt is not null)
        {
            var any = false;
            foreach (var kind in Enum.GetValues<DocumentKind>())
            {
                if (PromptPresets.IsStandardName(args.Prompt))
                {
                    prompts.VariantsOf(kind).Selected = string.Empty;
                    any = true;
                }
                else if (prompts.VariantsOf(kind).Find(args.Prompt) is { } found)
                {
                    prompts.VariantsOf(kind).Selected = found.Name;
                    any = true;
                }
            }

            if (!any)
            {
                errors.Add($"--prompt: no kind of file has a prompt named '{args.Prompt}'.");
            }
        }

        foreach (var (option, value, kind) in new[]
        {
            ("--prompt-docx", args.PromptDocx, DocumentKind.Docx),
            ("--prompt-xlsx", args.PromptXlsx, DocumentKind.Xlsx),
            ("--prompt-pptx", args.PromptPptx, DocumentKind.Pptx),
            ("--prompt-pdf", args.PromptPdf, DocumentKind.Pdf),
        })
        {
            if (value is null)
            {
                continue;
            }

            if (PromptPresets.IsStandardName(value))
            {
                prompts.VariantsOf(kind).Selected = string.Empty;
            }
            else if (prompts.VariantsOf(kind).Find(value) is { } found)
            {
                prompts.VariantsOf(kind).Selected = found.Name;
            }
            else
            {
                errors.Add($"{option}: there is no prompt named '{value}'.");
            }
        }
    }

    /// <summary><c>off</c>, <c>replace</c> or <c>omit</c> (<c>on</c> is <c>replace</c>); <c>null</c> for anything else.</summary>
    internal static Step1TablesMode? TryStep1Tables(string? value) => value?.ToLowerInvariant() switch
    {
        "off" => Step1TablesMode.Off,
        "on" or "replace" => Step1TablesMode.Replace,
        "omit" => Step1TablesMode.Omit,
        _ => null,
    };

    /// <summary><c>folder</c> or <c>contents</c>; <c>null</c> for anything else (FR-154).</summary>
    internal static FolderLayout? TryFolderLayout(string? value) => value?.ToLowerInvariant() switch
    {
        "folder" => MarkPortO.Core.Jobs.Models.FolderLayout.Folder,
        "contents" => MarkPortO.Core.Jobs.Models.FolderLayout.Contents,
        _ => null,
    };

    /// <summary><c>supplement</c> or <c>transcribe</c>; <c>null</c> for anything else (FR-150).</summary>
    internal static Step3Mode? TryStep3Mode(string? value) => value?.ToLowerInvariant() switch
    {
        "supplement" => MarkPortO.Core.Jobs.Models.Step3Mode.Supplement,
        "transcribe" => MarkPortO.Core.Jobs.Models.Step3Mode.Transcribe,
        _ => null,
    };

    /// <summary><c>notepm</c>, <c>pipe</c> or <c>html</c>; <c>null</c> for anything else.</summary>
    /// <summary>The budget that <c>--chunk-tokens</c> gave (0 for off), or null when it is not one.</summary>
    internal static int? TryChunkTokens(string? value)
    {
        if (string.Equals(value?.Trim(), "off", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        return int.TryParse(value?.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n)
            && (n == 0 || n is >= SettingsLimits.MinChunkTokens and <= SettingsLimits.MaxChunkTokens) ? n : null;
    }

    /// <summary><c>text</c> or <c>latex</c>; <c>null</c> for anything else (FR-200).</summary>
    internal static MathStyle? TryMathStyle(string? value) => value?.ToLowerInvariant() switch
    {
        "text" => MathStyle.Text,
        "latex" => MathStyle.Latex,
        _ => null,
    };

    internal static TableStyle? TryTableStyle(string? value) => value?.ToLowerInvariant() switch
    {
        "notepm" => TableStyle.NotePm,
        "pipe" => TableStyle.Pipe,
        "html" => TableStyle.Html,
        _ => null,
    };

    /// <summary><c>image</c>, <c>reference</c> or <c>link</c>; <c>null</c> for anything else.</summary>
    internal static PageImageStyle? TryPageImage(string? value) => value?.ToLowerInvariant() switch
    {
        "image" => PageImageStyle.Image,
        "reference" => PageImageStyle.Reference,
        "link" => PageImageStyle.Link,
        _ => null,
    };

    private static void ApplyOnOff(string option, string? value, Action<bool> apply, List<string> errors)
    {
        switch (value?.ToLowerInvariant())
        {
            case null:
                break;
            case "on":
                apply(true);
                break;
            case "off":
                apply(false);
                break;
            default:
                errors.Add($"{option}: '{value}' is not 'on' or 'off'.");
                break;
        }
    }
}
