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

using System.IO;
using MarkPortO.Core.Jobs;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Settings;
using MarkPortO.Core.Tests.Fixtures;
using static MarkPortO.App.Tests.PresetViewModelTests;

namespace MarkPortO.App.Tests;

/// <summary>
/// A run that does not start (the settings, the connection), and the earlier run shown when no file of the inputs is listed: the ways of
/// the run and of the search for the earlier run that the other tests do not go.
/// </summary>
public sealed class RunAndPreviousViewModelTests
{
    private static void WaitFor(Screen screen, Func<bool> condition, Func<string> what)
    {
        var until = DateTime.UtcNow.AddSeconds(15);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, what());
            screen.Pump();
            Thread.Sleep(20);
        }

        screen.Pump();
    }

    private static string Folder(Screen screen, params string[] parts) =>
        Path.Combine([Path.GetDirectoryName(screen.Store.FilePath)!, .. parts]);

    private static string Source(Screen screen, string folder, string name)
    {
        var path = Folder(screen, [.. folder.Split('/'), name]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [1, 2, 3]);
        return path;
    }

    private static string Shown(Screen screen) =>
        $"status: {screen.Model.Status}; files: {string.Join(", ", screen.Model.Files.Select(f => f.Entry?.State.ToString() ?? "-"))}";

    [Fact]
    public void ADpiOutOfItsRange_DoesNotStart_AndOpensTheConditionsAtIt() => Sta.Run(screen =>
    {
        Source(screen, "in", "a.docx");
        screen.Model.DropInputs([Folder(screen, "in")]); // saved in the settings, as the screen does
        WaitFor(screen, () => screen.Model.Files.Count == 1, () => Shown(screen));
        screen.Store.Update(s => s.Images.Dpi = 10);
        screen.Model.ConditionsExpanded = false; // folded: the run opens it at the DPI
        var rejected = new List<string>();
        screen.Model.ConditionItemRejected += rejected.Add;

        screen.Model.StartCommand.Execute(null);
        WaitFor(screen, () => screen.Model.Status.Contains("Status_CheckSettings", StringComparison.Ordinal), () => Shown(screen));

        Assert.Equal(["dpi"], rejected);
        Assert.True(screen.Model.ConditionsExpanded);
        Assert.False(screen.Model.IsRunning);
        Assert.Empty(new StateStore(screen.Settings.Output.Folder).ListJobs());
    });

    [Fact]
    public void AConnectionThatCannotBeMade_StopsTheRunOfStep3_AndSaysWhyInADialog() => Sta.Run(screen =>
    {
        var missing = "MARKPORTO_TEST_NOT_SET_" + Guid.NewGuid().ToString("N");
        Source(screen, "in", "a.docx");
        screen.Store.Update(s =>
        {
            s.Vlm.Connections.Add(new ConnectionProfile { Name = "keyless", BaseUrl = "http://127.0.0.1:9/v1", Model = "m", ApiKeyEnv = missing });
            s.Vlm.Selected = "keyless";
            s.Steps.Step3 = true;
        });
        var stopped = new List<string>();
        screen.Model.ShowStopped = stopped.Add;
        screen.Model.DropInputs([Folder(screen, "in")]); // saved in the settings, as the screen does
        WaitFor(screen, () => screen.Model.Files.Count == 1, () => Shown(screen));

        screen.Model.StartCommand.Execute(null);
        WaitFor(screen, () => stopped.Count > 0, () => Shown(screen));

        Assert.Contains(missing, stopped[0], StringComparison.Ordinal);
        Assert.Equal(stopped[0], screen.Model.Status);
        Assert.False(screen.Model.IsRunning);
        Assert.Empty(new StateStore(screen.Settings.Output.Folder).ListJobs());
    });

    [OfficeFact] // the run opens the engine before it checks the connection
    public void AConnectionThatDoesNotAnswer_StopsTheRunOfStep3_AndSaysWhyInADialog() => Sta.Run(screen =>
    {
        // A server that takes the connection and closes it at once: the check of the connection reaches it, and fails.
        var server = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        server.Start();
        var asked = 0;
        var serving = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    using var client = await server.AcceptTcpClientAsync();
                    Interlocked.Increment(ref asked);
                }
            }
            catch (Exception e) when (e is System.Net.Sockets.SocketException or ObjectDisposedException)
            {
                // stopped
            }
        });
        var port = ((System.Net.IPEndPoint)server.LocalEndpoint).Port;
        Source(screen, "in", "a.docx");
        screen.Store.Update(s =>
        {
            s.Vlm.Connections.Add(new ConnectionProfile { Name = "closed", BaseUrl = $"http://127.0.0.1:{port}/v1", Model = "m" });
            s.Vlm.Selected = "closed";
            s.Steps.Step3 = true;
        });
        var stopped = new List<string>();
        screen.Model.ShowStopped = stopped.Add;
        screen.Model.DropInputs([Folder(screen, "in")]); // saved in the settings, as the screen does
        WaitFor(screen, () => screen.Model.Files.Count == 1, () => Shown(screen));

        try
        {
            screen.Model.StartCommand.Execute(null);
            WaitFor(screen, () => stopped.Count > 0 && !screen.Model.IsRunning, () => Shown(screen));
        }
        finally
        {
            server.Stop();
            serving.Wait(5000);
        }

        Assert.Single(stopped);
        Assert.Equal(stopped[0], screen.Model.Status);
        Assert.True(asked > 0, "the connection was not checked: " + stopped[0]);
        var failed = MarkPortO.Core.Localization.Loc.T("The VLM connection check failed, so the conversion was not started. {0}", string.Empty).TrimEnd();
        Assert.StartsWith(failed, stopped[0], StringComparison.Ordinal); // the dialog says the check failed (review R2-01)
    });

    [Fact]
    public void WithoutAnOutputFolder_TheFilesOfTheInputsAreStillListed() => Sta.Run(screen => // review R1-01
    {
        Source(screen, "in", "a.docx");
        screen.Store.Update(s => s.Output.Folder = null!); // settings.json may say "folder": null

        screen.Model.InputPaths.Add(Folder(screen, "in"));
        WaitFor(screen, () => screen.Model.Files.Count == 1, () => Shown(screen));
    });

    [Fact]
    public void NoFileOfTheInputsListed_TheFinishedRunOfThemIsShown() => Sta.Run(screen =>
    {
        var a = Source(screen, "in", "a.docx");
        var output = screen.Settings.Output.Folder;
        var job = FakeRecords.Write(output, [a]);
        var store = new StateStore(output);
        var done = store.LoadJob(job.JobId)!;
        done.Inputs = [a]; // a run of this input
        store.SaveJob(done, touch: false);
        File.Delete(a); // the input is not there any more: no file is listed

        screen.Model.InputPaths.Add(a);
        WaitFor(screen, () => screen.Model.Status == "Status_Previous_Done", () => Shown(screen));

        Assert.Equal(["a.docx"], screen.Model.Files.Select(f => f.FileName));
    });

    [Fact]
    public void NoFileOfTheInputsListed_TheirRunThatCanGoOnIsShown() => Sta.Run(screen =>
    {
        var a = Source(screen, "in", "a.docx");
        var output = screen.Settings.Output.Folder;
        var job = FakeRecords.Write(output, [a]);
        var store = new StateStore(output);
        var left = store.LoadJob(job.JobId)!;
        left.Status = JobStatus.Interrupted;
        left.Inputs = [a];
        store.SaveJob(left, touch: false);
        var document = store.LoadDocument(job.JobId, "d0001")!;
        document.Step2 = StepStatus.Pending;
        store.SaveDocument(job.JobId, document);
        File.Delete(a);

        screen.Model.InputPaths.Add(a);
        WaitFor(screen, () => screen.Model.Status == "Status_Previous_Resume", () => Shown(screen));

        Assert.Single(screen.Model.Files);
        Assert.True(screen.Model.ResumeCommand.CanExecute(null), Shown(screen));
    });

    [Fact]
    public void NoFileOfTheInputsListed_ARunOfOtherInputsIsNotShown_ButTheStatusSaysThereIsOne() => Sta.Run(screen =>
    {
        Source(screen, "in", "a.docx");
        var other = Source(screen, "elsewhere", "x.docx");
        var output = screen.Settings.Output.Folder;
        var job = FakeRecords.Write(output, [other]);
        var store = new StateStore(output);
        var left = store.LoadJob(job.JobId)!;
        left.Status = JobStatus.Interrupted;
        store.SaveJob(left, touch: false);
        var document = store.LoadDocument(job.JobId, "d0001")!;
        document.Step2 = StepStatus.Pending;
        store.SaveDocument(job.JobId, document);
        screen.Store.Update(s => s.Input.Types.Remove(DocumentKind.Docx));

        screen.Model.InputPaths.Add(Folder(screen, "in"));
        WaitFor(screen, () => screen.Model.Status == "Status_Previous_Other", () => Shown(screen));

        Assert.Empty(screen.Model.Files);
    });

    [Fact]
    public void AStepTurnedOnAfterOpeningAPastOutput_IsAddedToTheOpenedFiles() => Sta.Run(screen =>
    {
        var a = Source(screen, "in", "a.docx");
        var output = screen.Settings.Output.Folder;
        var job = FakeRecords.Write(output, [a], o => { o.Step2 = false; o.Step3 = false; }); // done; neither Step2 nor Step3 was run
        var document = new StateStore(output).LoadDocument(job.JobId, "d0001")!;

        var opened = screen.Model.OpenPastAsync(output, [document]);
        WaitFor(screen, () => opened.IsCompleted, () => "the past output was not opened");

        screen.Model.Step2 = true;
        WaitFor(screen, () => screen.Model.Files.Count == 1 && screen.Model.Files[0].Entry?.State == FileState.StepPending,
            () => "Step2 was not added to the opened file");
        Assert.Equal((0, 1, 0), (screen.Model.ResumeCounts.GoOn, screen.Model.ResumeCounts.Steps, screen.Model.ResumeCounts.New));
    });

    [Fact]
    public void AFilterThatLeavesNoFile_ARefreshShowsNoEarlierFile() => Sta.Run(screen =>
    {
        var a = Source(screen, "in", "a.docx");
        FakeRecords.Write(screen.Settings.Output.Folder, [a]);
        screen.Model.InputPaths.Add(Folder(screen, "in"));
        WaitFor(screen, () => screen.Model.Files.Count == 1 && !screen.Model.IsRefreshingFiles, () => "the run was not listed");

        screen.Store.Update(s => s.Input.Types.Remove(DocumentKind.Docx));
        screen.Model.RefreshFilesCommand.Execute(null);
        WaitFor(screen, () => screen.Model.Files.Count == 0 && !screen.Model.IsRefreshingFiles, () => "the earlier file came back");

        Assert.Empty(screen.Model.Files);
    });

    [Fact]
    public void OpeningAnEarlierRun_DoesNotResumeANewerRunOfTheSameFile() => Sta.Run(screen =>
    {
        var a = Source(screen, "in", "a.docx");
        var output = screen.Settings.Output.Folder;
        var older = FakeRecords.Write(output, [a], o => { o.Step2 = false; o.Step3 = false; }, DateTime.Now.AddHours(-1));
        var newer = FakeRecords.Write(output, [a], o => { o.Step2 = false; o.Step3 = false; });
        var store = new StateStore(output);
        var left = store.LoadJob(newer.JobId)!;
        left.Status = JobStatus.Interrupted;
        store.SaveJob(left, touch: false);
        var unfinished = store.LoadDocument(newer.JobId, "d0001")!;
        unfinished.Step2 = StepStatus.Pending;
        store.SaveDocument(newer.JobId, unfinished);

        screen.Model.Step2 = false;
        screen.Model.Step3 = false;
        var opened = screen.Model.OpenPastAsync(output, [store.LoadDocument(older.JobId, "d0001")!]);
        WaitFor(screen, () => opened.IsCompleted, () => "the earlier run was not opened");

        Assert.Equal((0, 0, 0), (screen.Model.ResumeCounts.GoOn, screen.Model.ResumeCounts.Steps, screen.Model.ResumeCounts.New));
    });

    [Fact]
    public void OpeningFilesOfTwoRuns_WhenOneIsNewerForAFile_KeepsEveryOpenedRowOnAStepChange() => Sta.Run(screen =>
    {
        var a = Source(screen, "in", "a.docx");
        var b = Source(screen, "in", "b.docx");
        var output = screen.Settings.Output.Folder;
        var older = FakeRecords.Write(output, [a, b], o => { o.Step2 = false; o.Step3 = false; }, DateTime.Now.AddHours(-1));
        FakeRecords.Write(output, [a], o => { o.Step2 = false; o.Step3 = false; }); // a is newer in another run
        var store = new StateStore(output);
        var documents = new[] { store.LoadDocument(older.JobId, "d0001")!, store.LoadDocument(older.JobId, "d0002")! };

        screen.Model.Step2 = false;
        screen.Model.Step3 = false;
        var opened = screen.Model.OpenPastAsync(output, documents);
        WaitFor(screen, () => opened.IsCompleted, () => "the earlier runs were not opened");
        Assert.Equal(2, screen.Model.Files.Count);

        screen.Model.Step2 = true;
        screen.Pump();
        Assert.Equal(2, screen.Model.Files.Count);
    });
}
