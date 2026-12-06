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
using System.Globalization;
using MarkPortO.Core.Diagnostics;
using MarkPortO.Core.Export;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Settings;

namespace MarkPortO.Cli;

/// <summary>The commands for the setup check (FR-220) and the portable export (FR-230). Both call the shared code of the Core, as the
/// screen does (constitution II).</summary>
internal static class PortableCommands
{
    internal static IEnumerable<Command> Build(TextWriter stdout, TextWriter stderr, CancellationToken cancellationToken)
    {
        var check = new Command("check-setup",
            "Look at what the chosen conditions need (Office or LibreOffice, extractors, the VLM connection). Nothing is run, started "
                + "or sent, and nothing is installed or changed; use check-connection to reach a server.");
        var checkSettings = new Option<string?>("--settings") { Description = "Path of settings.json." };
        var checkEngine = new Option<string?>("--engine") { Description = "office or libreoffice (instead of settings.json)." };
        var checkStep3 = new Option<string?>("--step3") { Description = "on or off (instead of settings.json)." };
        check.Options.Add(checkSettings);
        check.Options.Add(checkEngine);
        check.Options.Add(checkStep3);
        check.SetAction((parse, _) => CheckSetupAsync(parse.GetValue(checkSettings), parse.GetValue(checkEngine),
            parse.GetValue(checkStep3), stdout, stderr));

        var export = new Command("export",
            "Copy a finished output to a new folder or ZIP to take to another PC: the Markdown, the pictures it needs and the chunks. "
                + "The output and its .markporto are not changed. A name that is taken gets (2), (3) ...");
        var from = new Option<string>("--from") { Description = "The output folder (the --out of the conversion).", Required = true };
        var to = new Option<string>("--to") { Description = "The new folder, or the .zip file with --zip.", Required = true };
        var zip = new Option<bool>("--zip") { Description = "Write a ZIP file." };
        var noChunks = new Option<bool>("--no-chunks") { Description = "Leave out the _chunks.jsonl files." };
        var noVlm = new Option<bool>("--no-vlm") { Description = "Leave out the _vlm.md files." };
        var allowIncomplete = new Option<bool>("--allow-incomplete")
        {
            Description = "Write although a document is not finished or a file that the Markdown needs is missing (the manifest says so).",
        };
        var dryRun = new Option<bool>("--plan") { Description = "Only show what would be copied and what would not." };
        foreach (var option in new Option[] { from, to, zip, noChunks, noVlm, allowIncomplete, dryRun })
        {
            export.Options.Add(option);
        }

        export.SetAction((parse, token) => ExportAsync(
            new PortableExportRequest(parse.GetValue(from)!, parse.GetValue(to)!, parse.GetValue(zip), !parse.GetValue(noChunks),
                !parse.GetValue(noVlm), parse.GetValue(allowIncomplete)),
            parse.GetValue(dryRun), stdout, stderr, token == CancellationToken.None ? cancellationToken : token));

        return [check, export];
    }

    private static async Task<int> CheckSetupAsync(string? settingsPath, string? engineName, string? step3, TextWriter stdout, TextWriter stderr)
    {
        var path = settingsPath ?? SettingsStore.DefaultPath;
        if (settingsPath is not null && !File.Exists(path))
        {
            await stderr.WriteLineAsync($"settings.json was not found: {path}");
            return ExitCodes.InvalidArguments;
        }

        using var store = new SettingsStore(path);
        var loaded = store.Load();
        if (loaded.ValidationErrors.Count > 0)
        {
            foreach (var error in loaded.ValidationErrors)
            {
                await stderr.WriteLineAsync($"error: settings.json: {error}");
            }

            return ExitCodes.InvalidArguments;
        }

        var settings = loaded.Settings;
        if (engineName is not null)
        {
            if (!Enum.TryParse<EngineKind>(engineName, ignoreCase: true, out var kind) || !Enum.IsDefined(kind))
            {
                await stderr.WriteLineAsync("error: --engine must be office or libreoffice.");
                return ExitCodes.InvalidArguments;
            }

            settings.Engine.Kind = kind;
        }

        if (step3 is not null)
        {
            if (!string.Equals(step3, "on", StringComparison.OrdinalIgnoreCase) && !string.Equals(step3, "off", StringComparison.OrdinalIgnoreCase))
            {
                await stderr.WriteLineAsync("error: --step3 must be on or off.");
                return ExitCodes.InvalidArguments;
            }

            settings.Steps.Step3 = string.Equals(step3, "on", StringComparison.OrdinalIgnoreCase);
        }

        var report = SetupCheck.Run(settings);
        foreach (var item in report.Items)
        {
            var mark = item.Status switch { SetupStatus.Ok => "OK  ", SetupStatus.Notice => "NOTE", _ => "NG  " };
            await stdout.WriteLineAsync($"{mark} {item.Title}: {item.Detail}");
            if (item.Remedy is not null && item.Status != SetupStatus.Ok)
            {
                await stdout.WriteLineAsync($"     -> {item.Remedy}");
            }
        }

        await stdout.WriteLineAsync(report.IsReady ? "Ready." : "Something is missing: see the lines marked NG.");
        return report.IsReady ? ExitCodes.Success : ExitCodes.StartFailed;
    }

    private static async Task<int> ExportAsync(PortableExportRequest request, bool planOnly, TextWriter stdout, TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var plan = PortableExporter.Plan(request);
        await stdout.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
            $"{plan.Documents.Count} document(s), {plan.Files.Count} file(s), {plan.TotalBytes:N0} bytes; {plan.LeftOut} file(s) of the output are left out on purpose (state, logs, the record, unused pictures)."));
        foreach (var issue in plan.Issues)
        {
            var tag = issue.Severity switch { ExportSeverity.Blocked => "BLOCKED", ExportSeverity.Incomplete => "INCOMPLETE", _ => "note" };
            await stdout.WriteLineAsync($"{tag}  {issue.Code}: {issue.Message}" + (issue.File is null ? string.Empty : $" ({issue.File})"));
        }

        if (plan.IsBlocked)
        {
            return ExitCodes.StartFailed;
        }

        await stdout.WriteLineAsync($"Destination: {plan.ResolvedDestination}");
        if (planOnly)
        {
            return plan.IsIncomplete ? ExitCodes.SomeFailed : ExitCodes.Success;
        }

        if (!plan.CanExecute)
        {
            await stderr.WriteLineAsync("error: the export would be incomplete. Correct it, or use --allow-incomplete.");
            return ExitCodes.SomeFailed;
        }

        var result = PortableExporter.Execute(plan, cancellationToken: cancellationToken);
        if (!result.Success)
        {
            await stderr.WriteLineAsync("error: " + result.Error);
            return result.Cancelled ? ExitCodes.Interrupted : ExitCodes.SomeFailed;
        }

        await stdout.WriteLineAsync($"Exported {result.FileCount} file(s) to {result.Destination}"
            + (plan.IsIncomplete ? " (incomplete: the manifest lists the problems)." : "."));
        return plan.IsIncomplete ? ExitCodes.SomeFailed : ExitCodes.Success;
    }
}
