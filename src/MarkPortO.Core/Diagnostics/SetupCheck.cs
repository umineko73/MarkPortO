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

using MarkPortO.Core.Engines;
using MarkPortO.Core.Extraction;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Localization;
using MarkPortO.Core.Settings;
using MarkPortO.Core.Vlm;

namespace MarkPortO.Core.Diagnostics;

/// <summary>How one thing that the conversion needs stands.</summary>
public enum SetupStatus
{
    /// <summary>It is there (or not needed).</summary>
    Ok,

    /// <summary>It can be used, but something is worth knowing.</summary>
    Notice,

    /// <summary>It is missing or wrong: a conversion with these conditions would not run, or not as chosen.</summary>
    Missing,
}

/// <param name="Id">A stable name for tests and scripts (<c>engine</c>, <c>extractor:docx</c>, <c>vlm</c> ...).</param>
/// <param name="Title">What was looked at.</param>
/// <param name="Detail">What was found, in a short sentence. Never a key, an environment value or a prompt.</param>
/// <param name="Remedy">What to do about it; <c>null</c> when nothing is to be done.</param>
public sealed record SetupItem(string Id, SetupStatus Status, string Title, string Detail, string? Remedy);

public sealed record SetupReport(IReadOnlyList<SetupItem> Items)
{
    /// <summary>Nothing is missing: a conversion with these conditions can start.</summary>
    public bool IsReady => Items.All(i => i.Status != SetupStatus.Missing);
}

/// <summary>
/// Looks, on this computer only, at what the chosen conditions of the conversion need: the engine (Microsoft Office or LibreOffice), the
/// external extractors and the VLM connection (FR-220). It starts no program, opens no connection and sends nothing: the real
/// communication stays with <c>check-connection</c> and with "Try" of an extractor. It installs nothing and changes no setting.
/// </summary>
public static class SetupCheck
{
    /// <summary>The page where LibreOffice is published by its project.</summary>
    public const string LibreOfficeDownload = "https://www.libreoffice.org/download/download-libreoffice/";

    /// <param name="settings">The conditions: what the screen or <c>settings.json</c> holds.</param>
    /// <param name="createEngine">The engine for the settings; the real one when <c>null</c> (tests give their own).</param>
    /// <param name="readEnvironment">Reads an environment variable; only whether it is set is looked at.</param>
    public static SetupReport Run(AppSettings settings, Func<EngineSettings, IDocumentEngine>? createEngine = null,
        Func<string, string?>? readEnvironment = null)
    {
        readEnvironment ??= name => Environment.GetEnvironmentVariable(name);
        var items = new List<SetupItem> { CheckEngine(settings, createEngine ?? EngineFactory.Create) };
        items.AddRange(CheckExtractors(settings));
        if (settings.Steps.Step3)
        {
            items.Add(CheckVlm(settings, readEnvironment));
        }

        return new SetupReport(items);
    }

    private static SetupItem CheckEngine(AppSettings settings, Func<EngineSettings, IDocumentEngine> create)
    {
        var kind = settings.Engine.Kind;
        var title = kind == EngineKind.Office
            ? Loc.T("Engine: Microsoft Office")
            : Loc.T("Engine: LibreOffice");
        IDocumentEngine? engine = null;
        try
        {
            engine = create(settings.Engine);
            var availability = engine.CheckAvailability();
            if (availability.IsAvailable)
            {
                var version = engine.Describe(DocumentKind.Docx);
                return new SetupItem("engine", SetupStatus.Ok, title,
                    string.IsNullOrWhiteSpace(version) ? Loc.T("Found.") : Loc.T("Found: {0}", version), null);
            }

            var remedy = kind == EngineKind.Office
                ? Loc.T("Install Microsoft Office, or choose LibreOffice as the engine ({0}).", LibreOfficeDownload)
                : Loc.T("Install LibreOffice ({0}), or set the path of soffice.exe in the settings (engine.libreOfficePath), or choose Microsoft Office.",
                    LibreOfficeDownload);
            return new SetupItem("engine", SetupStatus.Missing, title, availability.Reason ?? Loc.T("Not found."), remedy);
        }
        finally
        {
            (engine as IDisposable)?.Dispose();
        }
    }

    private static IEnumerable<SetupItem> CheckExtractors(AppSettings settings)
    {
        foreach (var kind in new[] { DocumentKind.Docx, DocumentKind.Xlsx, DocumentKind.Pptx, DocumentKind.Pdf })
        {
            var name = settings.Input.Extractors.For(kind);
            if (name.Length == 0 || !settings.Input.Types.Contains(kind))
            {
                continue;
            }

            var id = "extractor:" + kind.ToString().ToLowerInvariant();
            var title = Loc.T("Extractor for {0}: {1}", kind.ToString().ToLowerInvariant(), name);
            var profile = settings.FindExtractor(name);
            if (profile is null)
            {
                yield return new SetupItem(id, SetupStatus.Missing, title,
                    Loc.T("There is no extractor with this name in the settings."),
                    Loc.T("Add it in Settings > Extractor settings, or choose the built-in reader."));
                continue;
            }

            if (ExtractorRunner.Validate(profile) is { } problem)
            {
                yield return new SetupItem(id, SetupStatus.Missing, title, problem,
                    Loc.T("Correct the command and its arguments in Settings > Extractor settings, then press Try."));
                continue;
            }

            // Only the file is looked for. The command is not started here: "Try" does that, on a file the user chooses.
            if (ExtractorRunner.FindProgram(profile.Command) is null)
            {
                yield return new SetupItem(id, SetupStatus.Missing, title,
                    Loc.T("The command '{0}' was not found.", profile.Command),
                    Loc.T("Install the tool by its own instructions, or give the full path of its program in Settings > Extractor settings, then press Try."));
                continue;
            }

            if (ExternalConsent.StateOf(profile) is ConsentState.Missing or ConsentState.Outdated)
            {
                yield return new SetupItem(id, SetupStatus.Missing, title,
                    Loc.T("This extractor sends the documents outside the PC, and your consent is not given."),
                    Loc.T("Agree in Settings > Extractor settings, or run: markporto-cli consent {0}", profile.Name));
                continue;
            }

            if (!string.IsNullOrWhiteSpace(profile.WorkingDirectory) && !Directory.Exists(profile.WorkingDirectory))
            {
                yield return new SetupItem(id, SetupStatus.Missing, title,
                    Loc.T("The working folder of the extractor does not exist."),
                    Loc.T("Correct the working folder in Settings > Extractor settings, or leave it empty."));
                continue;
            }

            yield return new SetupItem(id, SetupStatus.Ok, title,
                Loc.T("The command is there. It has not been run: press Try in Settings > Extractor settings to run it on a file."),
                null);
        }
    }

    private static SetupItem CheckVlm(AppSettings settings, Func<string, string?> readEnvironment)
    {
        var title = Loc.T("VLM connection (Step 3)");
        var connection = settings.FindConnection(settings.Vlm.Selected);
        if (connection is null)
        {
            return new SetupItem("vlm", SetupStatus.Missing, title, Loc.T("No VLM connection is selected."),
                Loc.T("Choose or add one in Settings > VLM connections, or turn Step 3 off."));
        }

        title = Loc.T("VLM connection (Step 3): {0}", connection.Name);
        if (connection.Kind == ConnectionKind.Command)
        {
            var command = string.IsNullOrWhiteSpace(connection.Executable)
                ? Vlm.Command.CommandAdapters.For(connection.Command ?? CommandKind.Claude).DefaultExecutable
                : connection.Executable;
            if (ExtractorRunner.FindProgram(command) is null)
            {
                return new SetupItem("vlm", SetupStatus.Missing, title, Loc.T("The command '{0}' was not found.", command),
                    Loc.T("Install the tool by its own instructions, or give the full path of its program in the connection settings."));
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(connection.BaseUrl) || !Uri.TryCreate(connection.BaseUrl, UriKind.Absolute, out _))
            {
                return new SetupItem("vlm", SetupStatus.Missing, title, Loc.T("The address (URL) of the server is not valid."),
                    Loc.T("Correct it in Settings > VLM connections."));
            }

            if (string.IsNullOrWhiteSpace(connection.Model))
            {
                return new SetupItem("vlm", SetupStatus.Missing, title, Loc.T("The model is not set."),
                    Loc.T("Set the model in Settings > VLM connections."));
            }

            // Only whether the variable is set is looked at; its value is never read into the report.
            if (!string.IsNullOrWhiteSpace(connection.ApiKeyEnv) && string.IsNullOrEmpty(readEnvironment(connection.ApiKeyEnv.Trim())))
            {
                return new SetupItem("vlm", SetupStatus.Missing, title,
                    Loc.T("The environment variable {0} for the access key is not set.", connection.ApiKeyEnv.Trim()),
                    Loc.T("Set the variable, then start MarkPortO again."));
            }
        }

        if (!ExternalConsent.MayUse(connection))
        {
            return new SetupItem("vlm", SetupStatus.Missing, title,
                Loc.T("This connection sends page images outside the local network, and your consent is not given."),
                Loc.T("Agree in Settings > VLM connections, or run: markporto-cli consent {0}", connection.Name));
        }

        return new SetupItem("vlm", SetupStatus.Ok, title,
            Loc.T("The settings are complete. Nothing was sent: use check-connection (or Test in the connection settings) to reach the server."),
            null);
    }
}
