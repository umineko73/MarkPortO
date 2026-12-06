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

using System.CommandLine;
using MarkPortO.Core.Convert;
using MarkPortO.Core.Engines;
using MarkPortO.Core.Jobs;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Localization;
using MarkPortO.Core.Settings;
using MarkPortO.Core.Vlm;

namespace MarkPortO.Cli;

/// <summary>Exit codes of the command line (contracts/cli.md).</summary>
public static class ExitCodes
{
    public const int Success = 0;

    /// <summary>Some files or pages failed; the output of the others is kept.</summary>
    public const int SomeFailed = 1;

    /// <summary>The command line or settings.json is not valid.</summary>
    public const int InvalidArguments = 2;

    /// <summary>A check before the start failed (the engine cannot be used ...).</summary>
    public const int StartFailed = 3;

    /// <summary>A usage limit, a missing login, repeated failures or a limit of pages or cost stopped the run; it can be resumed (FR-049,
    /// FR-057).</summary>
    public const int StoppedByLimit = 4;

    /// <summary>Interrupted (Ctrl+C); can be resumed.</summary>
    public const int Interrupted = 130;
}

/// <summary>The command line. It only parses arguments and calls <see cref="ConvertService"/>, like the screen does (constitution
/// II).</summary>
public static class CliApp
{
    public static async Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken cancellationToken)
    {
        // The messages of the command line are English whatever the language of the computer (FR-037). The language of the
        // Markdown comes from ui.language in settings.json.
        LanguageResolver.Apply(LanguageResolver.English);

        var root = BuildRoot(stdout, stderr, cancellationToken);
        var parse = root.Parse(args);
        if (parse.Errors.Count > 0)
        {
            foreach (var error in parse.Errors)
            {
                await stderr.WriteLineAsync(error.Message);
            }

            await stderr.WriteLineAsync("Run 'markporto-cli --help' for usage.");
            return ExitCodes.InvalidArguments;
        }

        return await parse.InvokeAsync(new InvocationConfiguration { Output = stdout, Error = stderr }, cancellationToken);
    }

    private static RootCommand BuildRoot(TextWriter stdout, TextWriter stderr, CancellationToken cancellationToken)
    {
        var root = new RootCommand("MarkPortO: converts docx, xlsx and pptx files to Markdown and page images.");

        var inputs = new Argument<string[]>("inputs") { Description = "Files and/or folders to convert.",
            Arity = ArgumentArity.ZeroOrMore };
        var settings = new Option<string?>("--settings")
            { Description = "Path of settings.json (default: %APPDATA%\\MarkPortO\\settings.json)." };
        var output = new Option<string?>("--out") { Description = "Output folder." };
        var types = new Option<string?>("--types") { Description = "Types to convert in a folder: docx,xlsx,pptx,pdf (comma separated)." };
        var recurse = new Option<bool>("--recurse") { Description = "Also convert documents in sub-folders." };
        var noRecurse = new Option<bool>("--no-recurse") { Description = "Do not search sub-folders." };
        var includeHidden = new Option<bool>("--include-hidden")
            { Description = "Include hidden sheets and slides (both; --include-hidden-sheets and --include-hidden-slides set one)." };
        var noIncludeHidden = new Option<bool>("--no-include-hidden") { Description = "Leave out hidden sheets and slides." };
        var includeHiddenSheets = new Option<bool>("--include-hidden-sheets") { Description = "Include hidden sheets (xlsx)." };
        var noIncludeHiddenSheets = new Option<bool>("--no-include-hidden-sheets") { Description = "Leave out hidden sheets (xlsx)." };
        var includeHiddenSlides = new Option<bool>("--include-hidden-slides") { Description = "Include hidden slides (pptx)." };
        var noIncludeHiddenSlides = new Option<bool>("--no-include-hidden-slides") { Description = "Leave out hidden slides (pptx)." };
        var includeOffSlide = new Option<bool>("--include-off-slide")
            { Description = "Write the text of the shapes outside a slide (pptx), as a quote (the default)." };
        var noIncludeOffSlide = new Option<bool>("--no-include-off-slide")
            { Description = "Leave out the text of the shapes outside a slide (pptx)." };
        var emphasis = new Option<bool>("--emphasis")
            { Description = "Write text in bold between ** and text in italic between * (the default)." };
        var noEmphasis = new Option<bool>("--no-emphasis") { Description = "Do not mark text in bold or italic." };
        var pdfText = new Option<string?>("--pdf-text")
            { Description = "on or off: use the text layer of a PDF as the text of its pages (the default is on)." };
        var pictures = new Option<string?>("--pictures")
        {
            Description = "on or off: save the pictures of a Word, PowerPoint or Excel file in pictures/ and refer to them from the "
                + "Markdown (default: the settings file, off)."
        };
        var shapes = new Option<string?>("--shapes")
        {
            Description = "on or off: cut the drawn shapes of a Word, PowerPoint or Excel file (groups, and shapes of half an inch or "
                + "more) out of the page image into pictures/ (default: the settings file, off)."
        };
        var groupShapes = new Option<string?>("--group-shapes")
        {
            Description = "on or off: cut the shapes and pictures of a PowerPoint file that are near one another, or on the same row, and "
                + "those of a Word page and the shapes of an Excel sheet in the same way (in Word also those of several paragraphs), out "
                + "as one picture (default: the settings file, on). Used with --shapes on."
        };
        var chartPictures = new Option<string?>("--chart-pictures")
        {
            Description = "on or off: write a chart of a Word file as a picture cut out of the page image, before the table of its values; "
                + "off writes only the values, which is enough for RAG (default: the settings file, on; the preset rag turns it off). "
                + "Used with --shapes on."
        };
        var engine = new Option<string?>("--engine") { Description = "office or libreoffice." };
        var dpi = new Option<int?>("--dpi") { Description = "Resolution of the page images (72-600)." };
        var excelRange = new Option<string?>("--excel-range")
        {
            Description = "How the pages of an Excel sheet are cut: columns (all columns on the width of a page, as far as they stay "
                + "readable), sheet (the whole sheet on one page) or print-area (follow the print setup of the sheet)."
        };
        var pages = new Option<string?>("--pages")
        {
            Description = "The pages that Step 3 reads, like 3-5,8 (8- is from page 8, -4 is up to page 4; write --pages=-4). "
                + "Only for one file; Step 1 still converts the whole file."
        };
        var step2 = new Option<string?>("--step2")
            { Description = "on or off: make the page images and put them in the Markdown (how: --page-image)." };
        var step3 = new Option<string?>("--step3") { Description = "on or off: read the page images with the VLM." };
        var vlmSeparate = new Option<string?>("--vlm-separate")
            { Description = "on or off: write the results of Step 3 to a separate file, name_vlm.md." };
        var step1Tables = new Option<string?>("--step1-tables")
        {
            Description = "off, replace or omit: where the text of a page has a table, replace the tables of the VLM result by it "
                + "(replace), or leave them out (omit)."
        };
        var pageImage = new Option<string?>("--page-image")
        {
            Description = "image, reference or link: write the page image of a page in the Markdown as an image (a viewer shows it), as a "
                + "link (a viewer shows the link, not the image), or as a comment, <!-- page-image: images/page-001.png --> (a viewer "
                + "does not show it, a program or a model can read the path). Used with Step 2 (default: the settings file, reference)."
        };
        var step3Mode = new Option<string?>("--step3-mode")
        {
            Description = "supplement or transcribe: how Step 3 uses the VLM. supplement keeps the text of Step 1 and reads only the "
                + "pictures that Step 1 saved (--pictures on), and the pages that Step 1 has almost no text of; "
                + "transcribe reads every page whole (default: the settings file, supplement)."
        };
        var preset = new Option<string?>("--preset")
        {
            Description = "The preset of the conversion: human (shown as 'For reading': a Markdown for people to read), rag (shown as 'For "
                + "RAG': for a language model), or the name of a preset saved in the settings. It sets the options of Step 1 to Step 3; "
                + "the options given here win over it."
        };
        var structureNote = new Option<string?>("--structure-note")
        {
            Description = "on or off: write the description of the structure (\"About this Markdown\") at the top of the Markdown "
                + "(default: the settings file, on)."
        };
        var folderLayout = new Option<string?>("--folder-layout")
        {
            Description = "folder or contents: where the output of a folder goes. folder makes a folder of its name in the output folder "
                + "(default: the settings file, folder); contents puts what is in it straight into the output folder. "
                + "Not used with --resume."
        };
        var excelPerSheet = new Option<string?>("--excel-per-sheet")
        {
            Description = "on or off: write an xlsx as one Markdown for each sheet, <book>_<sheet>.md, in the folder of the book; "
                + "the page images are shared (default: the settings file, off). Not for an xlsx of an extractor."
        };
        var tableStyle = new Option<string?>("--table-style")
        {
            Description = "notepm, pipe or html: how the tables that MarkPortO reads are written. notepm marks a cell that a merged cell hides "
                + "as < (merged with the left cell) or ^ (merged with the cell above); pipe is a plain Markdown table in which each such cell "
                + "has the value of the merged cell; html is an HTML table with rowspan and colspan. The Markdown of an extractor and the "
                + "text of the VLM are not changed, and the chunks never have an HTML table (default: the settings file, notepm)."
        };
        var math = new Option<string?>("--math")
        {
            Description = "text or latex: how the equations of Word and PowerPoint are written. text is a line of text (a/b, x^2), as "
                + "before; latex writes LaTeX between $ (inline) or $$ (an equation on a line of its own): \\frac, scripts, roots, sums "
                + "and integrals with limits, delimiters, matrices, accents. An equation that cannot be written as LaTeX without losing "
                + "its structure stays a line of text, with a warning. Equations that are pictures, Excel, the VLM and the Markdown of an "
                + "extractor are not changed. In latex a $ of the text is written \\$ (default: the settings file, text). Also with --resume."
        };
        var chunks = new Option<string?>("--chunks")
        {
            Description = "on or off: write the chunks for retrieval (RAG) next to the Markdown, as <name>_chunks.jsonl: "
                + "one JSON object on each line, with the headings, the pages and the page images of each chunk (default: "
                + "the settings file, off; the preset rag turns it on)."
        };
        var chunkTokens = new Option<string?>("--chunk-tokens")
        {
            Description = "off, or a number from 64 to 8192: with --chunks, cut the chunks so that the text to embed (the headings and "
                + "the text, written as searchText) is at most this many ESTIMATED tokens. The estimate is markporto-heuristic-v1, a "
                + "weight for each character; it is not the count of any embedding model's tokenizer, so leave room under the limit of "
                + "your model. It covers searchText only: a prefix that the search server adds and the model's own tokens come on top. Nothing is left out (default: the settings file, off: the chunks are as before). Also with --resume."
        };
        var dropRepeated = new Option<string?>("--drop-repeated-tables")
        {
            Description = "on or off: leave out the tables that the VLM wrote again on a page, after the last table (a small model can go "
                + "on writing the same tables)."
        };
        var prompt = new Option<string?>("--prompt")
        {
            Description = "The name of the VLM prompt for every kind of file that has a prompt of this name (or 'standard'); "
                + "a kind without it keeps its own choice. Not used with --resume."
        };
        var promptDocx = new Option<string?>("--prompt-docx")
            { Description = "The name of the VLM prompt for Word files (or 'standard')." };
        var promptXlsx = new Option<string?>("--prompt-xlsx")
            { Description = "The name of the VLM prompt for Excel files (or 'standard')." };
        var promptPptx = new Option<string?>("--prompt-pptx")
            { Description = "The name of the VLM prompt for PowerPoint files (or 'standard')." };
        var promptPdf = new Option<string?>("--prompt-pdf") { Description = "The name of the VLM prompt for PDF files (or 'standard')." };
        var extractorDocx = new Option<string?>("--extractor-docx") {
            Description = "The extractor (a name in settings.json) that writes the Markdown of docx files; builtin is the built-in one." };
        var extractorXlsx = new Option<string?>("--extractor-xlsx")
            { Description = "The extractor that writes the Markdown of xlsx files." };
        var extractorPptx = new Option<string?>("--extractor-pptx")
            { Description = "The extractor that writes the Markdown of pptx files." };
        var extractorPdf = new Option<string?>("--extractor-pdf") { Description = "The extractor that writes the Markdown of pdf files." };
        var connection = new Option<string?>("--connection") { Description = "Name of the VLM connection in settings.json." };
        var maxPages = new Option<int?>("--max-pages") { Description =
            "Stop after this many pages have been read by Step 3 (default: the setting of the connection; empty is no limit)." };
        var maxCost = new Option<double?>("--max-cost")
            { Description = "Stop after Step 3 has cost this many US dollars, when the command says what it costs." };
        var parallel = new Option<int?>("--parallel")
            { Description = "How many external commands run at the same time (default: the setting of the connection)." };
        var resume = new Option<bool>("--resume") { Description = "Resume an interrupted run." };
        var job = new Option<string?>("--job") { Description = "With --resume: the job to resume." };
        var retryFailed = new Option<bool>("--retry-failed") { Description = "With --resume: run the failed files again." };
        var changedOnly = new Option<bool>("--changed-only")
        {
            Description = "Convert only the files that changed since their last conversion in the output folder, were never converted, or "
                + "did not finish; they are written to their earlier folders."
        };
        var sameFolder = new Option<string?>("--same-folder")
        {
            Description = "on or off: on converts every file and writes each into the folder of its earlier conversion in the output "
                + "folder, when it has one (its Markdown and page images are replaced); off makes a new folder for each file. Default: "
                + "the settings file (off)."
        };
        var result = new Option<string?>("--result") { Description = "Write the result as JSON to this file." };
        var quiet = new Option<bool>("--quiet") { Description = "Show less progress." };

        var convert = new Command("convert", "Convert documents.");
        convert.Arguments.Add(inputs);
        foreach (var option in new Option[]
        {
            settings, output, types, recurse, noRecurse, includeHidden, noIncludeHidden,
            includeHiddenSheets, noIncludeHiddenSheets, includeHiddenSlides, noIncludeHiddenSlides,
            includeOffSlide, noIncludeOffSlide, emphasis, noEmphasis, pdfText, pictures, shapes,
            groupShapes, chartPictures, engine, dpi, excelRange, step2, step3, vlmSeparate,
            pages, step1Tables, pageImage, dropRepeated, step3Mode, preset, structureNote, chunks, chunkTokens, math,
            folderLayout, excelPerSheet, tableStyle, prompt, promptDocx, promptXlsx, promptPptx, promptPdf, extractorDocx, extractorXlsx,
            extractorPptx, extractorPdf, connection, maxPages, maxCost, parallel, resume, job, retryFailed, changedOnly,
            sameFolder, result, quiet,
        })
        {
            convert.Options.Add(option);
        }

        convert.SetAction((parse, token) =>
        {
            static bool? Flag(bool on, bool off) => on ? true : off ? false : null;
            var bound = new ConvertArgs
            {
                Inputs = parse.GetValue(inputs) ?? [],
                SettingsPath = parse.GetValue(settings),
                Out = parse.GetValue(output),
                Types = parse.GetValue(types),
                Recurse = Flag(parse.GetValue(recurse), parse.GetValue(noRecurse)),
                IncludeHidden = Flag(parse.GetValue(includeHidden), parse.GetValue(noIncludeHidden)),
                IncludeHiddenSheets = Flag(parse.GetValue(includeHiddenSheets), parse.GetValue(noIncludeHiddenSheets)),
                IncludeHiddenSlides = Flag(parse.GetValue(includeHiddenSlides), parse.GetValue(noIncludeHiddenSlides)),
                IncludeOffSlideText = Flag(parse.GetValue(includeOffSlide), parse.GetValue(noIncludeOffSlide)),
                Emphasis = Flag(parse.GetValue(emphasis), parse.GetValue(noEmphasis)),
                PdfText = parse.GetValue(pdfText),
                Pictures = parse.GetValue(pictures),
                Shapes = parse.GetValue(shapes),
                GroupShapes = parse.GetValue(groupShapes),
                ChartPictures = parse.GetValue(chartPictures),
                Engine = parse.GetValue(engine),
                Dpi = parse.GetValue(dpi),
                ExcelRange = parse.GetValue(excelRange),
                Pages = parse.GetValue(pages),
                Step2 = parse.GetValue(step2),
                Step3 = parse.GetValue(step3),
                VlmSeparate = parse.GetValue(vlmSeparate),
                Step1Tables = parse.GetValue(step1Tables),
                PageImage = parse.GetValue(pageImage),
                DropRepeatedTables = parse.GetValue(dropRepeated),
                Step3Mode = parse.GetValue(step3Mode),
                Preset = parse.GetValue(preset),
                StructureNote = parse.GetValue(structureNote),
                Chunks = parse.GetValue(chunks),
                ChunkTokens = parse.GetValue(chunkTokens),
                FolderLayout = parse.GetValue(folderLayout),
                ExcelPerSheet = parse.GetValue(excelPerSheet),
                TableStyle = parse.GetValue(tableStyle),
                Math = parse.GetValue(math),
                Prompt = parse.GetValue(prompt),
                PromptDocx = parse.GetValue(promptDocx),
                PromptXlsx = parse.GetValue(promptXlsx),
                PromptPptx = parse.GetValue(promptPptx),
                PromptPdf = parse.GetValue(promptPdf),
                ExtractorDocx = parse.GetValue(extractorDocx),
                ExtractorXlsx = parse.GetValue(extractorXlsx),
                ExtractorPptx = parse.GetValue(extractorPptx),
                ExtractorPdf = parse.GetValue(extractorPdf),
                Connection = parse.GetValue(connection),
                MaxPages = parse.GetValue(maxPages),
                MaxCost = parse.GetValue(maxCost),
                Parallel = parse.GetValue(parallel),
                Resume = parse.GetValue(resume),
                Job = parse.GetValue(job),
                RetryFailed = parse.GetValue(retryFailed),
                ChangedOnly = parse.GetValue(changedOnly),
                SameFolder = parse.GetValue(sameFolder),
                ResultPath = parse.GetValue(result),
                Quiet = parse.GetValue(quiet),
            };
            return ConvertAsync(bound, stdout, stderr, token == CancellationToken.None ? cancellationToken : token);
        });

        var listJobs = new Command("list-jobs", "List the jobs kept in an output folder (to choose one to resume).");
        var listOut = new Option<string?>("--out") { Description = "Output folder." };
        listJobs.Options.Add(listOut);
        listJobs.SetAction((parse, _) => ListJobsAsync(parse.GetValue(listOut), stdout, stderr));

        var checkConnection = new Command("check-connection",
            "Check an VLM connection: it can be reached and has the model; with --image, that the model can read a picture.");
        var checkName = new Option<string?>("--connection")
            { Description = "Name of the connection (default: the selected one in settings.json)." };
        var checkImage = new Option<bool>("--image") { Description = "Also check that the model can read an image." };
        var checkSettings = new Option<string?>("--settings") { Description = "Path of settings.json." };
        checkConnection.Options.Add(checkName);
        checkConnection.Options.Add(checkImage);
        checkConnection.Options.Add(checkSettings);
        checkConnection.SetAction((parse, token) =>
            CheckConnectionAsync(parse.GetValue(checkSettings), parse.GetValue(checkName), parse.GetValue(checkImage),
                stdout, stderr, token == CancellationToken.None ? cancellationToken : token));

        var listConnections = new Command("list-connections", "List the VLM connections in settings.json (the access key is never shown).");
        var listSettings = new Option<string?>("--settings") { Description = "Path of settings.json." };
        listConnections.Options.Add(listSettings);
        listConnections.SetAction((parse, _) => ListConnectionsAsync(parse.GetValue(listSettings), stdout, stderr));

        var consent = new Command("consent",
            "Agree that the page images are sent outside the local network by a connection (an external command, or a server that is not "
                + "in the local network), or that the documents are sent outside by an extractor.");
        var consentName = new Argument<string>("connection") { Description = "Name of the connection, or of the extractor." };
        var consentRevoke = new Option<bool>("--revoke") { Description = "Withdraw the consent." };
        var consentSettings = new Option<string?>("--settings") { Description = "Path of settings.json." };
        consent.Arguments.Add(consentName);
        consent.Options.Add(consentRevoke);
        consent.Options.Add(consentSettings);
        consent.SetAction((parse, _) => ConsentAsync(parse.GetValue(consentName)!, parse.GetValue(consentRevoke),
            parse.GetValue(consentSettings), stdout, stderr));

        root.Subcommands.Add(convert);
        root.Subcommands.Add(consent);
        root.Subcommands.Add(listJobs);
        root.Subcommands.Add(checkConnection);
        root.Subcommands.Add(listConnections);
        foreach (var command in PortableCommands.Build(stdout, stderr, cancellationToken))
        {
            root.Subcommands.Add(command);
        }

        return root;
    }

    /// <summary>The <c>convert</c> command.</summary>
    internal static async Task<int> ConvertAsync(ConvertArgs args, TextWriter stdout, TextWriter stderr,
        CancellationToken cancellationToken)
    {
        // The parser takes an unknown option for an input; a misspelt option must not turn into a file name.
        var stray = args.Inputs.FirstOrDefault(i => i.StartsWith('-') && !File.Exists(i) && !Directory.Exists(i));
        if (stray is not null)
        {
            await stderr.WriteLineAsync($"error: unrecognized option or argument '{stray}'.");
            await stderr.WriteLineAsync("Run 'markporto-cli convert --help' for usage.");
            return ExitCodes.InvalidArguments;
        }

        // 1. settings.json (an explicit path must exist; the default may be missing)
        var settingsPath = args.SettingsPath ?? SettingsStore.DefaultPath;
        if (args.SettingsPath is not null && !File.Exists(settingsPath))
        {
            await stderr.WriteLineAsync($"settings.json was not found: {settingsPath}");
            return ExitCodes.InvalidArguments;
        }

        AppSettings fromFile;
        using (var store = new SettingsStore(settingsPath))
        {
            var loaded = store.Load();
            foreach (var warning in loaded.Warnings)
            {
                await stderr.WriteLineAsync("warning: " + warning);
            }

            if (loaded.ValidationErrors.Count > 0)
            {
                foreach (var error in loaded.ValidationErrors)
                {
                    await stderr.WriteLineAsync($"error: settings.json: {error}");
                }

                return ExitCodes.InvalidArguments;
            }

            fromFile = loaded.Settings;
        }

        var resuming = args.Resume;
        if (!resuming && (args.Job is not null || args.RetryFailed))
        {
            await stderr.WriteLineAsync("error: --job and --retry-failed can only be used together with --resume.");
            return ExitCodes.InvalidArguments;
        }

        // 2. the command line wins over the file (FR-025); nothing is written back
        var (settings, errors) = ConvertArgsResolver.Resolve(args, fromFile, requireInputs: !resuming);
        if (settings is null)
        {
            foreach (var error in errors)
            {
                await stderr.WriteLineAsync("error: " + error);
            }

            return ExitCodes.InvalidArguments;
        }

        if (resuming && args.Pages is not null)
        {
            await stderr.WriteLineAsync("error: --pages cannot be used with --resume; the job keeps its page range.");
            return ExitCodes.InvalidArguments;
        }

        if (resuming && args.FolderLayout is not null)
        {
            await stderr.WriteLineAsync("error: --folder-layout cannot be used with --resume; the job keeps where its output goes.");
            return ExitCodes.InvalidArguments;
        }

        if (resuming)
        {
            return await ResumeAsync(args, settings, stdout, stderr, cancellationToken);
        }

        if (args.Parallel is not null && settings.FindConnection(settings.Vlm.Selected) is { Kind: ConnectionKind.OpenAi })
        {
            await stderr.WriteLineAsync("warning: --parallel is for external commands; it is ignored for this connection.");
        }

        // 3. the documents
        var found = InputEnumerator.Enumerate(settings.Input.Paths, settings.Input.Types, settings.Input.Recurse,
            settings.Output.FolderLayout);
        foreach (var warning in found.Warnings)
        {
            await stderr.WriteLineAsync("warning: " + warning);
        }

        if (found.Inputs.Count == 0)
        {
            await stderr.WriteLineAsync("error: no documents to convert were found.");
            return ExitCodes.InvalidArguments;
        }

        if (!string.IsNullOrWhiteSpace(args.Pages))
        {
            if (found.Inputs.Count != 1 || found.InputFolder is not null)
            {
                await stderr.WriteLineAsync("error: --pages can be used only when one file is converted.");
                return ExitCodes.InvalidArguments;
            }

            try
            {
                MarkPortO.Core.Pipeline.PageRange.Parse(args.Pages);
            }
            catch (FormatException ex)
            {
                await stderr.WriteLineAsync("error: --pages: " + ex.Message);
                return ExitCodes.InvalidArguments;
            }
        }

        var options = ConvertRequest.OptionsFrom(settings);
        options.Pages = string.IsNullOrWhiteSpace(args.Pages) ? null : args.Pages.Trim();
        var request = new ConvertRequest
        {
            Inputs = found.Inputs,
            GivenInputs = settings.Input.Paths,
            InputFolder = found.InputFolder,
            OutputFolder = settings.Output.Folder,
            Options = options,
        };

        // Only the files that changed since their last conversion, written to their earlier folders (FR-126).
        if (args.ChangedOnly)
        {
            if (PreviousOutputs.Load(settings.Output.Folder, settings.Output.FolderLayout).ChangedOnly(request) is not { } changed)
            {
                await stdout.WriteLineAsync("No file has changed since its last conversion.");
                return ExitCodes.Success;
            }

            if (!args.Quiet)
            {
                await stdout.WriteLineAsync($"{changed.Inputs.Count} of {request.Inputs.Count} files changed since their last conversion.");
            }

            request = changed;
        }
        else if (settings.Output.SameFolder)
        {
            // Every file, written to the folder of its earlier conversion (FR-129).
            request = PreviousOutputs.Load(settings.Output.Folder, settings.Output.FolderLayout).SameFolders(request);
        }

        // 4. run
        VlmSetup? vlm = null;
        if (settings.Steps.Step3)
        {
            var (setup, setupError) = VlmSetupFactory.Create(settings);
            if (setup is null)
            {
                await stderr.WriteLineAsync("error: " + setupError);
                return ExitCodes.InvalidArguments;
            }

            vlm = setup;
        }

        using var vlmLifetime = vlm;
        var engine = EngineFactory.Create(settings.Engine);
        using var engineLifetime = engine as IDisposable;
        await PrintSendingNoteAsync(vlm, stdout);
        var service = new ConvertService(engine, vlm: vlm, extractors: settings.Extractors);
        var progress = new ConsoleProgress(stdout, args.Quiet);
        service.DocumentChanged += progress.Report;

        ConvertResult result;
        try
        {
            result = await service.RunAsync(request, cancellationToken);
        }
        catch (ConvertStartException ex)
        {
            await stderr.WriteLineAsync("error: " + ex.Message);
            return ExitCodes.StartFailed;
        }

        return await FinishAsync(args, result, stdout, stderr);
    }

    /// <summary>The <c>convert --resume</c> command: resume an interrupted job, or retry its failed files.</summary>
    private static async Task<int> ResumeAsync(ConvertArgs args, AppSettings settings, TextWriter stdout,
        TextWriter stderr, CancellationToken cancellationToken)
    {
        Guid? jobId = null;
        if (args.Job is not null)
        {
            if (!Guid.TryParse(args.Job, out var parsed))
            {
                await stderr.WriteLineAsync($"error: --job: '{args.Job}' is not a job id (see 'markporto-cli list-jobs').");
                return ExitCodes.InvalidArguments;
            }

            jobId = parsed;
        }

        // Only steps named on the command line change; the rest is as in the earlier run.
        bool? Step(string? value) => value?.ToLowerInvariant() switch { "on" => true, "off" => false, _ => null };

        var request = new ResumeRequest
        {
            OutputFolder = settings.Output.Folder,
            JobId = jobId,
            GivenInputs = args.Inputs,
            Mode = args.RetryFailed ? ResumeMode.RetryFailed : ResumeMode.Unfinished,
            Step2 = Step(args.Step2),
            Step3 = Step(args.Step3),
            VlmSeparate = Step(args.VlmSeparate),
            Step1Tables = ConvertArgsResolver.TryStep1Tables(args.Step1Tables),
            PageImage = ConvertArgsResolver.TryPageImage(args.PageImage),
            DropRepeatedTables = Step(args.DropRepeatedTables),
            Step3Mode = ConvertArgsResolver.TryStep3Mode(args.Step3Mode),
            StructureNote = Step(args.StructureNote),
            Chunks = Step(args.Chunks),
            ChunkTokenBudget = ConvertArgsResolver.TryChunkTokens(args.ChunkTokens),
            ExcelPerSheet = Step(args.ExcelPerSheet),
            TableStyle = ConvertArgsResolver.TryTableStyle(args.TableStyle),
            MathStyle = ConvertArgsResolver.TryMathStyle(args.Math),
            Connection = args.Connection,
        };

        // The VLM connection is made when one is selected: the earlier run may have used step 3, and a resume then
        // checks the connection again. It is an error only when --step3 on asks for it explicitly.
        VlmSetup? vlm = null;
        if (!string.IsNullOrWhiteSpace(settings.Vlm.Selected))
        {
            var (setup, setupError) = VlmSetupFactory.Create(settings);
            if (setup is null && string.Equals(args.Step3, "on", StringComparison.OrdinalIgnoreCase))
            {
                await stderr.WriteLineAsync("error: " + setupError);
                return ExitCodes.InvalidArguments;
            }

            vlm = setup;
        }

        using var vlmLifetime = vlm;
        var engine = EngineFactory.Create(settings.Engine);
        using var engineLifetime = engine as IDisposable;
        await PrintSendingNoteAsync(vlm, stdout);
        var service = new ConvertService(engine, vlm: vlm, extractors: settings.Extractors);
        var progress = new ConsoleProgress(stdout, args.Quiet);
        service.DocumentChanged += progress.Report;
        service.DocumentSkipped += progress.Skipped;

        ConvertResult result;
        try
        {
            result = await service.ResumeAsync(request, cancellationToken);
        }
        catch (JobNotFoundException ex)
        {
            await stderr.WriteLineAsync("error: " + ex.Message);
            return ExitCodes.InvalidArguments;
        }
        catch (ConvertStartException ex)
        {
            await stderr.WriteLineAsync("error: " + ex.Message);
            return ExitCodes.StartFailed;
        }

        await stdout.WriteLineAsync($"Resumed job {result.Job.JobId}.");
        return await FinishAsync(args, result, stdout, stderr);
    }

    /// <summary>Writes the result file, prints the summary, and gives the exit code.</summary>
    private static async Task<int> FinishAsync(ConvertArgs args, ConvertResult result, TextWriter stdout, TextWriter stderr)
    {
        if (args.ResultPath is not null)
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(args.ResultPath));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await File.WriteAllTextAsync(args.ResultPath, ConvertResultJson.Serialize(result), MarkPortO.Core.IO.AtomicFile.Utf8NoBom,
                CancellationToken.None);
        }

        var done = result.Documents.Count(d => d.IsDone());
        var failed = result.Documents.Count(d => d.IsFailed());
        var failedPages = result.Documents.Sum(d => d.Pages.Count(p => p.Step3 == PageStep3Status.Failed || p.Error is not null));
        await stdout.WriteLineAsync(
            $"{done} done, {failed} failed, {result.Documents.Count - done - failed} not finished. Output: {result.Job.OutputRoot}");
        if (failedPages > 0)
        {
            await stdout.WriteLineAsync($"{failedPages} page(s) could not be processed (see the warnings in the result and the Markdown).");
        }

        foreach (var document in result.Documents.Where(d => d.IsFailed()))
        {
            await stderr.WriteLineAsync($"failed: {document.SourcePath}: {document.Error?.Message}");
        }

        if (result.WasInterrupted && result.Job.StopReason is { } reason)
        {
            await stderr.WriteLineAsync("stopped: " + reason);
            return ExitCodes.StoppedByLimit;
        }

        if (result.WasInterrupted)
        {
            return ExitCodes.Interrupted;
        }

        return failed > 0 || failedPages > 0 ? ExitCodes.SomeFailed : ExitCodes.Success;
    }

    /// <summary>The <c>check-connection</c> command (FR-019b).</summary>
    private static async Task<int> CheckConnectionAsync(string? settingsPath, string? name, bool image,
        TextWriter stdout, TextWriter stderr, CancellationToken cancellationToken)
    {
        var (settings, exit) = await LoadSettingsAsync(settingsPath, stderr);
        if (settings is null)
        {
            return exit;
        }

        var connection = settings.FindConnection(name ?? settings.Vlm.Selected);
        if (connection is null)
        {
            await stderr.WriteLineAsync(
                $"error: the connection '{name ?? settings.Vlm.Selected}"
                + $"' was not found in settings.json (see 'markporto-cli list-connections').");
            return ExitCodes.InvalidArguments;
        }

        // Nothing is started and nothing is sent without the consent (FR-046).
        if (VlmSetupFactory.ConsentMissing(connection) is { } missing)
        {
            await stdout.WriteLineAsync("NG  consent: " + missing.Message);
            return ExitCodes.StartFailed;
        }

        Func<CancellationToken, Task<CheckResult>> checkConnection;
        Func<CancellationToken, Task<CheckResult>> checkImage;
        IDisposable? owned = null;
        if (connection.Kind == ConnectionKind.Command)
        {
            var commandChecker = new MarkPortO.Core.Vlm.Command.CommandConnectionChecker(connection,
                new MarkPortO.Core.Vlm.Command.CommandVlmReader(connection));
            checkConnection = commandChecker.CheckConnectionAsync;
            checkImage = commandChecker.CheckImageAsync;
        }
        else
        {
            var key = ApiKeyResolver.Resolve(connection);
            if (key.Error is not null)
            {
                await stderr.WriteLineAsync("error: " + key.Error);
                return ExitCodes.InvalidArguments;
            }

            var client = new VlmClient(connection, key.Key);
            owned = client;
            var checker = new ConnectionChecker(client, connection);
            checkConnection = checker.CheckConnectionAsync;
            checkImage = checker.CheckImageAsync;
        }

        using var lifetime = owned;
        var connectionResult = await checkConnection(cancellationToken);
        await stdout.WriteLineAsync((connectionResult.Ok ? "OK  connection: " : "NG  connection: ") + connectionResult.Message);
        var ok = connectionResult.Ok;

        if (image)
        {
            var imageResult = await checkImage(cancellationToken);
            await stdout.WriteLineAsync((imageResult.Ok ? "OK  image: " : "NG  image: ") + imageResult.Message);
            ok &= imageResult.Ok;
        }

        return ok ? ExitCodes.Success : ExitCodes.StartFailed;
    }

    /// <summary>The <c>list-connections</c> command. The access key is never printed, only where it comes from.</summary>
    private static async Task<int> ListConnectionsAsync(string? settingsPath, TextWriter stdout, TextWriter stderr)
    {
        var (settings, exit) = await LoadSettingsAsync(settingsPath, stderr);
        if (settings is null)
        {
            return exit;
        }

        if (settings.Vlm.Connections.Count == 0)
        {
            await stdout.WriteLineAsync("No connections.");
            return ExitCodes.Success;
        }

        foreach (var connection in settings.Vlm.Connections)
        {
            var selected = string.Equals(connection.Name, settings.Vlm.Selected, StringComparison.OrdinalIgnoreCase) ? "*" : " ";
            var consent = ExternalConsent.StateOf(connection) switch
            {
                ConsentState.NotRequired => "not-needed",
                ConsentState.Granted => "yes",
                ConsentState.Outdated => "outdated",
                _ => "no",
            };
            var limits = string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"max-pages={(connection.MaxPages is { } p ? p.ToString(System.Globalization.CultureInfo.InvariantCulture) : "none")}  max-cost={(connection.MaxCostUsd is { } c ? c.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) : "none")}");
            var line = connection.Kind == ConnectionKind.Command
                ? $"{selected} {connection.Name}  "
                    + $"command={(connection.Command ?? CommandKind.Claude).ToString().ToLowerInvariant()}  "
                    + $"model={(string.IsNullOrWhiteSpace(connection.Model) ? "(default)" : connection.Model)}  "
                    + $"effort={(connection.Effort.Length == 0 ? "(default)" : connection.Effort)}  "
                    + $"parallel={connection.Parallel}  timeout={connection.TimeoutSeconds}s  consent={consent}  {limits}"
                : $"{selected} {connection.Name}  {connection.BaseUrl}  model={connection.Model}  "
                    + $"timeout={connection.TimeoutSeconds}s  key={ApiKeyResolver.Describe(connection)}  consent={consent}  {limits}";
            await stdout.WriteLineAsync(line);
        }

        return ExitCodes.Success;
    }

    /// <summary>
    /// Tells where the page images go before a run that sends them outside the local network (FR-051). The consent is
    /// already given, or the run does not start; nothing is asked on the command line.
    /// </summary>
    private static async Task PrintSendingNoteAsync(VlmSetup? vlm, TextWriter stdout)
    {
        if (vlm?.Connection is not { } connection || !ExternalConsent.IsRequired(connection) || !ExternalConsent.MayUse(connection))
        {
            return;
        }

        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var limits = connection.MaxPages is null && vlm.MaxCostUsd is null && vlm.MaxPages is null
            ? string.Empty
            : $" Limits: pages {(vlm.MaxPages ?? connection.MaxPages)?.ToString(inv) ?? "none"}, cost "
                + $"{(vlm.MaxCostUsd ?? connection.MaxCostUsd)?.ToString("0.####", inv) ?? "none"}.";
        await stdout.WriteLineAsync(
            $"Page images will be sent outside the local network, to: {ExternalConsent.Destination(connection)}. Usage charges may apply."
            + $"{limits}");
    }

    /// <summary>The <c>consent</c> command (FR-046, FR-052): writes the consent into settings.json, or withdraws it.</summary>
    private static async Task<int> ConsentAsync(string name, bool revoke, string? settingsPath, TextWriter stdout, TextWriter stderr)
    {
        var path = settingsPath ?? SettingsStore.DefaultPath;
        if (settingsPath is not null && !File.Exists(path))
        {
            await stderr.WriteLineAsync($"settings.json was not found: {path}");
            return ExitCodes.InvalidArguments;
        }

        using var store = new SettingsStore(path, TimeSpan.FromMilliseconds(1));
        var loaded = store.Load();
        foreach (var warning in loaded.Warnings)
        {
            await stderr.WriteLineAsync("warning: " + warning);
        }

        if (loaded.ValidationErrors.Count > 0)
        {
            foreach (var error in loaded.ValidationErrors)
            {
                await stderr.WriteLineAsync($"error: settings.json: {error}");
            }

            return ExitCodes.InvalidArguments;
        }

        if (store.IsReadOnly)
        {
            await stderr.WriteLineAsync("error: settings.json cannot be changed by this version.");
            return ExitCodes.InvalidArguments;
        }

        var connection = loaded.Settings.FindConnection(name);
        if (connection is null)
        {
            if (loaded.Settings.FindExtractor(name) is { } extractor)
            {
                return await ConsentExtractorAsync(store, extractor, revoke, stdout, stderr);
            }

            await stderr.WriteLineAsync(
                $"error: the connection or the extractor '{name}' was not found in settings.json (see 'markporto-cli list-connections').");
            return ExitCodes.InvalidArguments;
        }

        if (!ExternalConsent.IsRequired(connection))
        {
            await stderr.WriteLineAsync($"error: the connection '{connection.Name}' stays inside the local network and needs no consent.");
            return ExitCodes.InvalidArguments;
        }

        if (revoke)
        {
            store.Update(settings => ExternalConsent.Revoke(settings.FindConnection(name)!));
            store.Flush();
            await stdout.WriteLineAsync($"The consent for '{connection.Name}' was withdrawn.");
            return ExitCodes.Success;
        }

        foreach (var line in ExternalConsent.Notice(connection))
        {
            await stdout.WriteLineAsync(line);
        }

        store.Update(settings => ExternalConsent.Grant(settings.FindConnection(name)!, DateTimeOffset.UtcNow));
        store.Flush();
        await stdout.WriteLineAsync($"The consent for '{connection.Name}' was recorded in {store.FilePath}.");
        return ExitCodes.Success;
    }

    /// <summary>The <c>consent</c> command for an extractor (FR-110): the same as for a connection, for a command that sends documents
    /// outside.</summary>
    private static async Task<int> ConsentExtractorAsync(SettingsStore store, ExtractorProfile extractor,
        bool revoke, TextWriter stdout, TextWriter stderr)
    {
        if (!extractor.SendsExternally)
        {
            await stderr.WriteLineAsync(
                $"error: the extractor '{extractor.Name}' is not marked as sending documents outside and needs no consent.");
            return ExitCodes.InvalidArguments;
        }

        if (revoke)
        {
            store.Update(settings => ExternalConsent.Revoke(settings.FindExtractor(extractor.Name)!));
            store.Flush();
            await stdout.WriteLineAsync($"The consent for '{extractor.Name}' was withdrawn.");
            return ExitCodes.Success;
        }

        foreach (var line in ExternalConsent.Notice(extractor))
        {
            await stdout.WriteLineAsync(line);
        }

        store.Update(settings => ExternalConsent.Grant(settings.FindExtractor(extractor.Name)!, DateTimeOffset.UtcNow));
        store.Flush();
        await stdout.WriteLineAsync($"The consent for '{extractor.Name}' was recorded in {store.FilePath}.");
        return ExitCodes.Success;
    }

    private static async Task<(AppSettings? Settings, int Exit)> LoadSettingsAsync(string? settingsPath, TextWriter stderr)
    {
        var path = settingsPath ?? SettingsStore.DefaultPath;
        if (settingsPath is not null && !File.Exists(path))
        {
            await stderr.WriteLineAsync($"settings.json was not found: {path}");
            return (null, ExitCodes.InvalidArguments);
        }

        using var store = new SettingsStore(path);
        var loaded = store.Load();
        foreach (var warning in loaded.Warnings)
        {
            await stderr.WriteLineAsync("warning: " + warning);
        }

        if (loaded.ValidationErrors.Count > 0)
        {
            foreach (var error in loaded.ValidationErrors)
            {
                await stderr.WriteLineAsync($"error: settings.json: {error}");
            }

            return (null, ExitCodes.InvalidArguments);
        }

        return (loaded.Settings, ExitCodes.Success);
    }

    /// <summary>The <c>list-jobs</c> command.</summary>
    private static async Task<int> ListJobsAsync(string? outFolder, TextWriter stdout, TextWriter stderr)
    {
        if (string.IsNullOrWhiteSpace(outFolder) || !Directory.Exists(outFolder))
        {
            await stderr.WriteLineAsync($"error: --out: the output folder was not found: {outFolder}");
            return ExitCodes.InvalidArguments;
        }

        var jobs = new StateStore(outFolder).ListJobs();
        if (jobs.Count == 0)
        {
            await stdout.WriteLineAsync("No jobs.");
            return ExitCodes.Success;
        }

        var store = new StateStore(outFolder);
        foreach (var job in jobs)
        {
            var status = job.Status == JobStatus.Running && !store.IsLocked(job.JobId) ? "Interrupted" : job.Status.ToString();
            await stdout.WriteLineAsync(string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"{job.JobId}  {status,-20}  {job.UpdatedAt:yyyy-MM-ddTHH:mm:ssZ}  {string.Join(" ", job.Inputs)}"));
        }

        return ExitCodes.Success;
    }
}
