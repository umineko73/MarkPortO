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

using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Threading;
using MarkPortO.App.Services;
using MarkPortO.Core.Convert;
using MarkPortO.Core.Engines;
using MarkPortO.Core.Jobs;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Localization;
using MarkPortO.Core.Pipeline;
using MarkPortO.Core.Settings;
using MarkPortO.Core.Vlm;

namespace MarkPortO.App.ViewModels;

public sealed partial class MainViewModel
{
    // Only a single folder has unambiguous relative names and no explicitly selected files exempt from type filters.
    private sealed record FolderScan(IReadOnlyList<FileEntry> Entries, IReadOnlyList<DocumentKind> Types, bool Recurse, bool Other);
    private FolderScan? _folderScan;
    private HashSet<Guid> _folderJobs = [];

    private void RefreshInputFilter()
    {
        if (IsRunning || InputPaths.Count == 0)
        {
            return;
        }

        var input = _store.Current.Input;
        if (_folderScan is not { } scan || (input.Recurse && !scan.Recurse) || input.Types.Except(scan.Types).Any())
        {
            _ = RefreshPreviousAsync(showFiles: true);
            return;
        }

        _entries = scan.Entries.Where(e => input.Types.Contains(e.Kind)
                && (input.Recurse || Path.GetFileName(e.DisplayName) == e.DisplayName))
            .Select(e => e.WithSteps(Step2, Step3)).ToList();
        ShowEntries(_entries, scan.Other, [], false);
        ScheduleElsewhereCheck();
        UpdateRunCommands();
    }

    /// <summary>
    /// Looks in the output folder for the earlier run (FR-013e). It decides whether "resume" and "retry failed only" can be
    /// pressed and, when <paramref name="showFiles"/> is set, shows the files of that run in the list.
    /// </summary>
    /// <param name="inputsChanged">The inputs changed (or the screen starts): the output folder may follow the first input
    /// (FR-156).</param>
    private async Task RefreshPreviousAsync(bool showFiles, bool appendToStatus = false, Guid? jobId = null, bool inputsChanged = false)
    {
        var version = ++_scanVersion;
        _folderScan = null;
        _singleInputIsFile = null;

        // Each refresh counts itself while it runs: a newer search (also of OpenPastAsync) makes this one out of date, but it still ends.
        _refreshes++;
        IsRefreshingFiles = true;
        try
        {
            await WhileWaitingAsync(() => UiText.Get("Busy_ReadingFiles"), ()
                => RefreshPreviousCoreAsync(version, showFiles, appendToStatus, jobId, inputsChanged));
        }
        finally
        {
            _refreshes--;
            IsRefreshingFiles = _refreshes > 0;
        }
    }

    private async Task RefreshPreviousCoreAsync(int version, bool showFiles, bool appendToStatus, Guid? jobId, bool inputsChanged)
    {
        var folder = _store.Current.Output.Folder;
        IReadOnlyList<string> inputs = [.. InputPaths];
        var notes = new List<string>();
        if (_pendingNote is { } pending && showFiles)
        {
            notes.Add(pending);
            _pendingNote = null;
        }

        if (showFiles && jobId is null && !_restoreSuspended)
        {
            var (current, followed) = await FollowTheFirstInputAsync(version, folder, inputs, inputsChanged, notes);
            if (!current)
            {
                return; // out of date
            }

            folder = followed;
        }

        var settings = _store.Current;
        IReadOnlyList<DocumentKind> types = [.. settings.Input.Types];
        var (recurse, layout, step2, step3) = (settings.Input.Recurse, settings.Output.FolderLayout,
            settings.Steps.Step2, settings.Steps.Step3);

        // The run of the inputs of the screen (FR-130). Without a run to resume or retry, the newest run that finished is shown (FR-129).
        // "other": the output folder has a run of other inputs that can be resumed; it is not shown, but the status tells where to find it.
        var (entries, singleFile, folderJobs) = await Task.Run(() =>
        {
            var files = FileStates.Find(folder, inputs, types, recurse, layout, step2, step3);
            // ChangedFileCount is bound to the menu. Avoid probing the server whenever WPF asks for its text.
            var folders = files.ToDictionary(e => e.Path, _ => false, StringComparer.OrdinalIgnoreCase);
            bool IsFolder(string path) => folders.TryGetValue(path, out var known) ? known : folders[path] = Directory.Exists(path);
            var jobs = files.Select(e => e.Job).OfType<JobState>().DistinctBy(j => j.JobId)
                .Where(j => j.Inputs.Any(IsFolder)).Select(j => j.JobId).ToHashSet();
            return (files, inputs.Count == 1 && !IsFolder(inputs[0]), jobs);
        });
        var (run, finished, other) = await Task.Run(() => FindRuns(folder, inputs, jobId));
        if (version != _scanVersion || IsRunning)
        {
            return;
        }

        // No file of the list is left by the kinds chosen: an earlier run shows only the documents of those kinds (MP-05).
        if (showFiles && jobId is null && entries.Count == 0)
        {
            run = OfKinds(run, types);
            finished = OfKinds(finished, types);
        }

        _previous = run;
        _folderJobs = folderJobs;
        _singleInputIsFile = singleFile;
        // Step choices can change while a slow folder is being read.
        if (step2 != Step2 || step3 != Step3)
        {
            entries = entries.Select(e => e.WithSteps(Step2, Step3)).ToList();
        }

        _entries = entries;
        if (inputs.Count == 1 && !IsOneFile && entries.Count > 0)
        {
            _folderScan = new FolderScan(entries, types, recurse, other);
        }
        ScheduleElsewhereCheck();
        if (showFiles && jobId is null && entries.Count > 0)
        {
            ShowEntries(entries, other, notes, appendToStatus);
        }
        else if (showFiles)
        {
            ShowRun(run, finished, other, appendToStatus);
        }

        UpdateRunCommands();
    }

    /// <summary>
    /// FR-156, FR-158: the output folder follows the first input, and the conditions follow its record. Returns the output folder (it may
    /// be null, as settings.json may say), and whether this refresh is still current: not when a newer one has begun (or a run) meanwhile.
    /// </summary>
    private async Task<(bool Current, string Folder)> FollowTheFirstInputAsync(int version, string folder,
        IReadOnlyList<string> inputs, bool inputsChanged, List<string> notes)
    {
        // FR-156: the first input, and the output folder it was converted into.
        var history = _store.Current.History;
        var (first, missing) = await Task.Run(() =>
        {
            var found = PreviousState.FindFirst(folder, inputs, history, out var gone);
            return (found, gone);
        });
        if (version != _scanVersion || IsRunning)
        {
            return (false, folder);
        }

        if (first is { Remembered: true } && !inputsChanged)
        {
            first = null; // the output folder was chosen: it is kept until the inputs change
        }
        else if (first is { Remembered: true } remembered)
        {
            folder = remembered.Output;
            _store.Update(s => s.Output.Folder = remembered.Output);
            Raise(nameof(OutputFolder));
            notes.Add(UiText.Get("Status_OutputSwitched", remembered.Output));
        }
        else if (first is null && missing is not null && inputsChanged)
        {
            notes.Add(UiText.Get("Status_OutputMissing", missing));
        }

        // FR-158: the conditions follow the first; they come back when no file of the list has a record.
        var key = first is null ? null : HistorySettings.Normalize(first.Input) + "|" + HistorySettings.Normalize(folder);
        if (_readFirstAgain || !string.Equals(key, _firstKey, StringComparison.OrdinalIgnoreCase))
        {
            if (first is not null)
            {
                var input = first.Input;
                var output = folder;
                var recorded = await Task.Run(() => PreviousState.ConditionsOf(output, input));
                if (version != _scanVersion || IsRunning)
                {
                    return (false, folder); // a newer refresh reads them (the key is set only by the one that puts them back)
                }

                _firstKey = key;
                _readFirstAgain = false;

                if (recorded is not null)
                {
                    if (!_store.ShowConditions(recorded.Conditions))
                    {
                        notes.Add(UiText.Get("Status_ConnectionMissing", recorded.Conditions.Connection));
                    }

                    if (recorded.OthersDiffer > 0)
                    {
                        notes.Add(UiText.Get("Status_OtherConditions", recorded.OthersDiffer));
                    }

                    RaiseAllConditions();
                }
            }
            else
            {
                _firstKey = key;
                _readFirstAgain = false;
                if (_store.RevertConditions())
                {
                    RaiseAllConditions();
                }
            }
        }

        return (true, folder);
    }

    /// <summary>The run of these inputs to resume or retry, else the newest that finished, and whether a run of other inputs can be
    /// resumed.</summary>
    private static (PreviousRun? Run, PreviousRun? Finished, bool Other) FindRuns(string folder, IReadOnlyList<string> inputs, Guid? jobId)
    {
        if (jobId is { } id)
        {
            // The run that has just ended, whatever its inputs (a run of a past output is resumed with other inputs on the screen).
            var store = new StateStore(folder);
            var ran = store.LoadJob(id) is { } job ? PreviousRunFinder.ForJob(store, job) : null;
            return (ran is { CanResume: true } or { CanRetryFailed: true } ? ran : null, (PreviousRun?)null, false);
        }

        if (inputs.Count == 0)
        {
            return (null, null, false);
        }

        if (PreviousRunFinder.Find(folder, inputs) is { } found)
        {
            return (found, null, false);
        }

        var done = PreviousRunFinder.LatestCompleted(folder, inputs);
        return ((PreviousRun?)null, done, done is null && PreviousRunFinder.Find(folder) is not null);
    }

    /// <summary>
    /// The run when all of its documents are of the kinds given; otherwise null. "Resume" goes on with the whole run, so a run
    /// partly outside the kinds is not shown (its shown part and what "resume" does would differ) (MP-08).
    /// </summary>
    private static PreviousRun? OfKinds(PreviousRun? run, IReadOnlyList<DocumentKind> kinds) =>
        run is { } shown && shown.Documents.All(d => kinds.Contains(d.Kind)) ? shown : null;

    /// <summary>Each file of the inputs with its last record in the list (FR-157), and how many of them are in each state.</summary>
    private void ShowEntries(IReadOnlyList<FileEntry> entries, bool other, List<string> notes, bool appendToStatus)
    {
        // FR-157: each file of the inputs with its last record.
        _files.Replace(entries.Select(entry => new FileItemViewModel(entry, OutputRoot)));
        ShowEntryCounts(entries, other, notes, appendToStatus);
    }

    private void ShowEntryCounts(IReadOnlyList<FileEntry> entries, bool other, List<string> notes, bool appendToStatus)
    {
        string? text = null;
        if (entries.Any(e => e.Document is not null))
        {
            var counted = entries.Where(e => e.State != FileState.RunningElsewhere).ToList();
            var (done, resume, fresh, changed) = (
                counted.Count(e => e.State is FileState.Done or FileState.DonePartlyFailed),
                counted.Count(e => e.CanResume),
                counted.Count(e => e.State == FileState.NotConverted),
                counted.Count(e => e.State == FileState.Changed));
            var elsewhere = entries.Count - counted.Count;
            text = UiText.Get("Status_Files", done, resume, fresh, changed)
                + (elsewhere > 0 ? " " + UiText.Get("Status_Files_Elsewhere", elsewhere) : string.Empty);
        }
        else if (other)
        {
            text = UiText.Get("Status_Previous_Other");
        }

        if (notes.Count > 0)
        {
            text = string.Join(" ", notes) + (text is null ? string.Empty : " " + text);
        }

        if (text is not null)
        {
            SetStatusAfter(() => text, appendToStatus);
        }
        else if (!appendToStatus)
        {
            SetStatus(() => UiText.Get("Status_Ready"));
        }
    }

    /// <summary>No file of the inputs is listed: the files of the run of them that finished, or of the one that can go on.</summary>
    private void ShowRun(PreviousRun? run, PreviousRun? finished, bool other, bool appendToStatus)
    {
        Files.Clear();
        if (finished is not null)
        {
            foreach (var document in finished.Documents)
            {
                Files.Add(new FileItemViewModel(FileStatusProjector.Project(document), OutputRoot));
            }

            var count = finished.Documents.Count;
            SetStatusAfter(() => UiText.Get("Status_Previous_Done", count), appendToStatus);
        }
        else if (run is not null)
        {
            foreach (var document in run.Documents)
            {
                Files.Add(new FileItemViewModel(FileStatusProjector.Project(document), OutputRoot));
            }

            string Text() => run.CanResume
                ? UiText.Get("Status_Previous_Resume", run.DoneCount, run.FailedCount, run.UnfinishedCount)
                : UiText.Get("Status_Previous_Retry", run.DoneCount, run.FailedCount, run.UnfinishedCount);
            SetStatusAfter(Text, appendToStatus);
        }
        else if (other)
        {
            SetStatusAfter(() => UiText.Get("Status_Previous_Other"), appendToStatus);
        }
        else if (!appendToStatus)
        {
            SetStatus(() => UiText.Get("Status_Ready")); // the text about the conversion that was shown is out of date
        }
    }

    /// <summary>Shows the text, after the one shown when <paramref name="appendToStatus"/> is set (and something else than "ready" is
    /// shown).</summary>
    private void SetStatusAfter(Func<string> text, bool appendToStatus)
    {
        var before = _statusSource;
        var keepEarlier = appendToStatus && Status != UiText.Get("Status_Ready");
        SetStatus(() => keepEarlier ? $"{before()} / {text()}" : text());
    }

    /// <summary>
    /// Opens files of the window of past outputs (FR-121, FR-128): their source files become the inputs, their earlier conversions fill the
    /// list of files, and the output folder of the screen becomes <paramref name="outputRoot"/>. Nothing is converted; the user starts it.
    /// When <paramref name="resumeJobId"/> is given (one file whose run can be resumed), that run is "the previous conversion", so that
    /// "resume"
    /// and "retry failed only" work on it. Returns false when a conversion is running.
    /// </summary>
    public async Task<bool> OpenPastAsync(string outputRoot, IReadOnlyList<DocumentRecord> documents, Guid? resumeJobId = null)
    {
        if (IsRunning || documents.Count == 0)
        {
            return false;
        }

        var version = ++_scanVersion;
        if (!string.Equals(_store.Current.Output.Folder, outputRoot, StringComparison.OrdinalIgnoreCase))
        {
            _store.Update(s => s.Output.Folder = outputRoot);
            Raise(nameof(OutputFolder));
        }

        _keepList = true;
        try
        {
            InputPaths.Clear();
            foreach (var path in documents.Select(d => d.SourcePath).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                InputPaths.Add(path);
            }
        }
        finally
        {
            _keepList = false;
        }

        SaveInputs();
        _entries = [];
        Files.Clear();
        foreach (var document in documents)
        {
            Files.Add(new FileItemViewModel(FileStatusProjector.Project(document), OutputRoot));
        }

        // The run that "resume" acts on: the chosen one, or else the one the output folder has (as when the folder is chosen).
        PreviousRun? run = null;
        IReadOnlyList<FileEntry> listed = [];
        var settings = _store.Current;
        IReadOnlyList<string> opened = [.. InputPaths];
        await WhileWaitingAsync(() => UiText.Get("Busy_ReadingFiles"), async () =>
        {
            run = await Task.Run(() =>
            {
                var store = new StateStore(outputRoot);
                return resumeJobId is { } id && store.LoadJob(id) is { } job ? PreviousRunFinder.ForJob(store, job)
                    : PreviousRunFinder.Find(outputRoot);
            });
            // The opened files are the list too, with their last records: a step turned on afterwards is added to them (MP-03).
            listed = await Task.Run(() => FileStates.Find(outputRoot, opened, [.. settings.Input.Types], settings.Input.Recurse,
                settings.Output.FolderLayout, settings.Steps.Step2, settings.Steps.Step3));
        });
        if (version != _scanVersion || IsRunning)
        {
            return true;
        }

        _previous = run;
        // The list is taken only when every opened document is the last record of its file: a newer run of the same file is not the one
        // that "resume" goes on (MP-07), and the rows and the list must match (MP-09). Otherwise the list stays empty, as before.
        var openedJobs = documents.Select(d => d.JobId).ToHashSet();
        var shown = listed.Where(e => e.Document is { } document && openedJobs.Contains(document.JobId)).ToList();
        var every = documents.All(d => shown.Any(e => e.Document is { } x && x.JobId == d.JobId && x.DocId == d.DocId));
        _entries = every ? shown : [];
        var count = documents.Count;
        SetStatus(() =>
        {
            var opened = UiText.Get("Status_PastOpened", count);
            return run switch
            {
                { CanResume: true } => opened + " / " + UiText.Get("Status_Previous_Resume", run.DoneCount,
                    run.FailedCount, run.UnfinishedCount),
                { CanRetryFailed: true } => opened + " / " + UiText.Get("Status_Previous_Retry", run.DoneCount,
                    run.FailedCount, run.UnfinishedCount),
                _ => opened,
            };
        });
        UpdateRunCommands();
        return true;
    }

    private static string Summary(ConvertResult result)
    {
        var done = result.Documents.Count(d => d.IsDone());
        var failed = result.Documents.Count(d => d.IsFailed());
        var rest = result.Documents.Count - done - failed;
        var head = result.WasInterrupted ? UiText.Get("Status_Head_Interrupted")
            : failed > 0 ? UiText.Get("Status_Head_DoneWithFailures") : UiText.Get("Status_Head_Done");
        var summary = UiText.Get("Status_Summary", head, done, failed, rest, result.Job.OutputRoot);
        return result.WasInterrupted && result.Job.StopReason is { } reason ? summary + " " + reason : summary;
    }

    /// <summary>Fills the list with every file of the run (waiting), before the first step starts.</summary>
    private void Fill(IReadOnlyList<DocumentRecord> documents)
    {
        _files.Replace(documents.Select(document => new FileItemViewModel(FileStatusProjector.Project(document), OutputRoot)));
    }

    private string OutputRoot() => _store.Current.Output.Folder;

    private void Apply(IReadOnlyList<FileRow> rows)
    {
        foreach (var row in rows)
        {
            var item = string.IsNullOrEmpty(row.FullPath)
                ? Files.FirstOrDefault(f => f.DocId == row.DocId)
                : Files.FirstOrDefault(f => string.Equals(f.FullPath, row.FullPath, StringComparison.OrdinalIgnoreCase));
            if (item is null)
            {
                Files.Add(new FileItemViewModel(row, OutputRoot));
            }
            else
            {
                item.Update(row);
            }
        }

        RaiseProgress();
    }

    /// <summary>The files of the list that are finished (well or not), for the bar of the progress of a run.</summary>
    public int FinishedCount => Files.Count(f => f.IsFinished);

    /// <summary>The bar of the progress is shown while a run goes on.</summary>
    public System.Windows.Visibility ProgressVisibility
        => IsRunning && Files.Count > 0 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    /// <summary>"3 / 15": the files finished and the files of the run.</summary>
    public string ProgressText => $"{FinishedCount} / {Files.Count}";

    private void RaiseProgress()
    {
        Raise(nameof(FinishedCount));
        Raise(nameof(ProgressVisibility));
        Raise(nameof(ProgressText));
    }
}
