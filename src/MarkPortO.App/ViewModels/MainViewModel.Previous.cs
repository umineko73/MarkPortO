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
    /// <summary>
    /// Looks in the output folder for the earlier run (FR-013e). It decides whether "resume" and "retry failed only" can be
    /// pressed and, when <paramref name="showFiles"/> is set, shows the files of that run in the list.
    /// </summary>
    /// <param name="inputsChanged">The inputs changed (or the screen starts): the output folder may follow the first input (FR-156).</param>
    private async Task RefreshPreviousAsync(bool showFiles, bool appendToStatus = false, Guid? jobId = null, bool inputsChanged = false)
    {
        var version = ++_scanVersion;

        // Each refresh counts itself while it runs: a newer search (also of OpenPastAsync) makes this one out of date, but it still ends.
        _refreshes++;
        IsRefreshingFiles = true;
        try
        {
            await WhileWaitingAsync(() => UiText.Get("Busy_ReadingFiles"), () => RefreshPreviousCoreAsync(version, showFiles, appendToStatus, jobId, inputsChanged));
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
            // FR-156: the first input, and the output folder it was converted into.
            var history = _store.Current.History;
            var (first, missing) = await Task.Run(() =>
            {
                var found = PreviousState.FindFirst(folder, inputs, history, out var gone);
                return (found, gone);
            });
            if (version != _scanVersion || IsRunning)
            {
                return;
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
                        return; // a newer refresh reads them (the key is set only by the one that puts them back)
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
        }

        var current = _store.Current;
        IReadOnlyList<DocumentKind> types = [.. current.Input.Types];
        var (recurse, layout, step2, step3) = (current.Input.Recurse, current.Output.FolderLayout, current.Steps.Step2, current.Steps.Step3);

        // The run of the inputs of the screen (FR-130). Without a run to resume or retry, the newest run that finished is shown (FR-129).
        // "other": the output folder has a run of other inputs that can be resumed; it is not shown, but the status tells where to find it.
        var entries = await Task.Run(() => FileStates.Find(folder, inputs, types, recurse, layout, step2, step3));
        var (run, finished, other) = await Task.Run(() =>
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
        });
        if (version != _scanVersion || IsRunning)
        {
            return;
        }

        _previous = run;
        _entries = entries;
        ScheduleElsewhereCheck();
        if (showFiles && jobId is null && entries.Count > 0)
        {
            // FR-157: each file of the inputs with its last record.
            Files.Clear();
            foreach (var entry in entries)
            {
                Files.Add(new FileItemViewModel(entry, OutputRoot));
            }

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
                var before = _statusSource;
                var keepEarlier = appendToStatus && Status != UiText.Get("Status_Ready");
                SetStatus(() => keepEarlier ? $"{before()} / {text}" : text);
            }
            else if (!appendToStatus)
            {
                SetStatus(() => UiText.Get("Status_Ready"));
            }
        }
        else if (showFiles)
        {
            Files.Clear();
            if (finished is not null)
            {
                foreach (var document in finished.Documents)
                {
                    Files.Add(new FileItemViewModel(FileStatusProjector.Project(document), OutputRoot));
                }

                var count = finished.Documents.Count;
                var before = _statusSource;
                var keepEarlier = appendToStatus && Status != UiText.Get("Status_Ready");
                SetStatus(() => keepEarlier ? $"{before()} / {UiText.Get("Status_Previous_Done", count)}" : UiText.Get("Status_Previous_Done", count));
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
                var before = _statusSource;
                var keepEarlier = appendToStatus && Status != UiText.Get("Status_Ready");
                SetStatus(() => keepEarlier ? $"{before()} / {Text()}" : Text());
            }
            else if (other)
            {
                var before = _statusSource;
                var keepEarlier = appendToStatus && Status != UiText.Get("Status_Ready");
                SetStatus(() => keepEarlier ? $"{before()} / {UiText.Get("Status_Previous_Other")}" : UiText.Get("Status_Previous_Other"));
            }
            else if (!appendToStatus)
            {
                SetStatus(() => UiText.Get("Status_Ready")); // the text about the conversion that was shown is out of date
            }
        }

        UpdateRunCommands();
    }

    /// <summary>
    /// Opens files of the window of past outputs (FR-121, FR-128): their source files become the inputs, their earlier conversions fill the
    /// list of files, and the output folder of the screen becomes <paramref name="outputRoot"/>. Nothing is converted; the user starts it.
    /// When <paramref name="resumeJobId"/> is given (one file whose run can be resumed), that run is "the previous conversion", so that "resume"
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
        await WhileWaitingAsync(() => UiText.Get("Busy_ReadingFiles"), async () => run = await Task.Run(() =>
        {
            var store = new StateStore(outputRoot);
            return resumeJobId is { } id && store.LoadJob(id) is { } job ? PreviousRunFinder.ForJob(store, job) : PreviousRunFinder.Find(outputRoot);
        }));
        if (version != _scanVersion || IsRunning)
        {
            return true;
        }

        _previous = run;
        var count = documents.Count;
        SetStatus(() =>
        {
            var opened = UiText.Get("Status_PastOpened", count);
            return run switch
            {
                { CanResume: true } => opened + " / " + UiText.Get("Status_Previous_Resume", run.DoneCount, run.FailedCount, run.UnfinishedCount),
                { CanRetryFailed: true } => opened + " / " + UiText.Get("Status_Previous_Retry", run.DoneCount, run.FailedCount, run.UnfinishedCount),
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
        var head = result.WasInterrupted ? UiText.Get("Status_Head_Interrupted") : failed > 0 ? UiText.Get("Status_Head_DoneWithFailures") : UiText.Get("Status_Head_Done");
        var summary = UiText.Get("Status_Summary", head, done, failed, rest, result.Job.OutputRoot);
        return result.WasInterrupted && result.Job.StopReason is { } reason ? summary + " " + reason : summary;
    }

    /// <summary>Fills the list with every file of the run (waiting), before the first step starts.</summary>
    private void Fill(IReadOnlyList<DocumentRecord> documents)
    {
        Files.Clear();
        foreach (var document in documents)
        {
            Files.Add(new FileItemViewModel(FileStatusProjector.Project(document), OutputRoot));
        }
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
    public System.Windows.Visibility ProgressVisibility => IsRunning && Files.Count > 0 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    /// <summary>"3 / 15": the files finished and the files of the run.</summary>
    public string ProgressText => $"{FinishedCount} / {Files.Count}";

    private void RaiseProgress()
    {
        Raise(nameof(FinishedCount));
        Raise(nameof(ProgressVisibility));
        Raise(nameof(ProgressText));
    }
}
