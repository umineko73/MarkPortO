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

using MarkPortO.Core.Diagnostics;
using MarkPortO.Core.Engines;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Settings;
using MarkPortO.Core.Vlm;

namespace MarkPortO.Core.Tests.Diagnostics;

/// <summary>The check of what the chosen conditions need (FR-220): local only, nothing run, nothing sent, no secret in the report.</summary>
public sealed class SetupCheckTests
{
    private sealed class FakeEngine(bool available) : IDocumentEngine
    {
        public EngineKind Kind => EngineKind.LibreOffice;

        public EngineAvailability CheckAvailability() => available ? EngineAvailability.Available : EngineAvailability.Unavailable("not installed");

        public string? Describe(DocumentKind kind) => "FakeOffice 1.2";

        public Task ExportPdfAsync(PdfExportRequest request, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }

    private static SetupReport Run(AppSettings settings, bool engine = true, Func<string, string?>? env = null) =>
        SetupCheck.Run(settings, _ => new FakeEngine(engine), env ?? (_ => null));

    private static string Program => Environment.ProcessPath!;

    private static ExtractorProfile Profile(string command) => new()
    {
        Name = "tool", Command = command, Args = ["{input}", "{output}"],
    };

    [Fact]
    public void WithTheEngineThere_AndNothingElseChosen_TheSetupIsReady()
    {
        var report = Run(new AppSettings());

        Assert.True(report.IsReady);
        Assert.Equal("engine", Assert.Single(report.Items).Id);
        Assert.Contains("FakeOffice 1.2", report.Items[0].Detail);
    }

    [Fact]
    public void AMissingEngine_IsReported_WithWhatToDo()
    {
        var report = Run(new AppSettings(), engine: false);

        Assert.False(report.IsReady);
        var item = Assert.Single(report.Items);
        Assert.Equal(SetupStatus.Missing, item.Status);
        Assert.False(string.IsNullOrWhiteSpace(item.Remedy));
    }

    [Fact]
    public void AnExtractorWhoseCommandIsNotThere_IsMissing_AndAnExistingOneIsOk_WithoutRunningIt()
    {
        var settings = new AppSettings();
        settings.Input.Extractors.Docx = "tool";
        settings.Extractors.Add(Profile(@"Z:\no\such\program.exe"));

        Assert.Contains(Run(settings).Items, i => i.Id == "extractor:docx" && i.Status == SetupStatus.Missing);

        settings.Extractors[0] = Profile(Program);
        var ok = Run(settings).Items.Single(i => i.Id == "extractor:docx");
        Assert.Equal(SetupStatus.Ok, ok.Status);
        Assert.Contains("not been run", ok.Detail.Replace("実行していません", "not been run"));
    }

    [Fact]
    public void AnExtractorThatIsNamedButNotDefined_OrInvalid_OrNotConsented_IsMissing()
    {
        var settings = new AppSettings();
        settings.Input.Extractors.Docx = "ghost";
        Assert.Contains(Run(settings).Items, i => i.Id == "extractor:docx" && i.Status == SetupStatus.Missing);

        settings.Input.Extractors.Docx = "tool";
        settings.Extractors.Add(new ExtractorProfile { Name = "tool", Command = Program, Args = ["--nothing"] });
        Assert.Contains(Run(settings).Items, i => i.Id == "extractor:docx" && i.Status == SetupStatus.Missing); // no {input}

        settings.Extractors[0] = Profile(Program);
        settings.Extractors[0].SendsExternally = true;
        Assert.Contains(Run(settings).Items, i => i.Id == "extractor:docx" && i.Status == SetupStatus.Missing);
    }

    [Fact]
    public void AnExtractorOfAKindThatIsNotConverted_IsNotLookedAt()
    {
        var settings = new AppSettings();
        settings.Input.Types = [DocumentKind.Xlsx];
        settings.Input.Extractors.Docx = "ghost";

        Assert.DoesNotContain(Run(settings).Items, i => i.Id.StartsWith("extractor:"));
    }

    [Fact]
    public void TheVlmIsLookedAtOnlyWhenStep3IsOn()
    {
        var settings = new AppSettings();
        Assert.DoesNotContain(Run(settings).Items, i => i.Id == "vlm");

        settings.Steps.Step3 = true;
        Assert.Contains(Run(settings).Items, i => i.Id == "vlm" && i.Status == SetupStatus.Missing); // nothing selected
    }

    [Fact]
    public void TheVlm_NeedsItsCommandItsUrlItsModelItsKeyAndItsConsent_WithoutSendingAnything()
    {
        var settings = new AppSettings();
        settings.Steps.Step3 = true;
        var connection = new ConnectionProfile
        {
            Name = "local", Kind = ConnectionKind.OpenAi, BaseUrl = "http://localhost:1234/v1", Model = "m", ApiKeyEnv = "MY_KEY",
        };
        settings.Vlm.Connections.Add(connection);
        settings.Vlm.Selected = "local";

        var unset = Run(settings).Items.Single(i => i.Id == "vlm");
        Assert.Equal(SetupStatus.Missing, unset.Status);
        Assert.Contains("MY_KEY", unset.Detail);

        var set = Run(settings, env: name => name == "MY_KEY" ? "sk-the-secret-value" : null);
        Assert.Equal(SetupStatus.Ok, set.Items.Single(i => i.Id == "vlm").Status);

        connection.Model = string.Empty;
        Assert.Equal(SetupStatus.Missing, Run(settings, env: _ => "x").Items.Single(i => i.Id == "vlm").Status);

        connection.Model = "m";
        connection.BaseUrl = "https://api.example.com/v1"; // outside the local network: a consent is needed
        Assert.Equal(SetupStatus.Missing, Run(settings, env: _ => "x").Items.Single(i => i.Id == "vlm").Status);
        ExternalConsent.Grant(connection, DateTimeOffset.UtcNow);
        Assert.Equal(SetupStatus.Ok, Run(settings, env: _ => "x").Items.Single(i => i.Id == "vlm").Status);

        settings.Vlm.Connections[0] = new ConnectionProfile { Name = "local", Kind = ConnectionKind.Command, Command = CommandKind.Codex, Executable = @"Z:\none.exe" };
        Assert.Equal(SetupStatus.Missing, Run(settings).Items.Single(i => i.Id == "vlm").Status);
    }

    [Fact]
    public void TheReport_NeverHoldsAKeyAnEnvironmentValueAPromptOrACommandLine()
    {
        var settings = new AppSettings();
        settings.Steps.Step3 = true;
        settings.Vlm.Prompts.Docx = "THE-PRIVATE-PROMPT";
        settings.Vlm.Connections.Add(new ConnectionProfile
        {
            Name = "c", BaseUrl = "http://localhost:1234/v1", Model = "m", ApiKey = "sk-plain-key", ApiKeyEnv = "MY_KEY",
        });
        settings.Vlm.Selected = "c";
        settings.Input.Extractors.Pdf = "tool";
        settings.Extractors.Add(new ExtractorProfile
        {
            Name = "tool", Command = @"Z:\none.exe", Args = ["{input}", "{output}", "--token=ARG-SECRET"],
            Env = new Dictionary<string, string> { ["TOKEN"] = "ENV-SECRET" },
        });

        var text = string.Join("\n", Run(settings, env: _ => "ENV-VALUE").Items.Select(i => $"{i.Title} {i.Detail} {i.Remedy}"));

        foreach (var secret in new[] { "sk-plain-key", "ENV-VALUE", "THE-PRIVATE-PROMPT", "ARG-SECRET", "ENV-SECRET" })
        {
            Assert.DoesNotContain(secret, text);
        }
    }
}
