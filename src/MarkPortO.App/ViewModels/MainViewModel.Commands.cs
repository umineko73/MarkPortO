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
    // ---- commands ----

    public RelayCommand StartCommand { get; }

    public RelayCommand StartChangedCommand { get; }

    public RelayCommand InterruptCommand { get; }

    public RelayCommand ResumeCommand { get; }

    /// <summary>"Read again with the VLM": the pages that are marked (FR-139).</summary>
    public RelayCommand RereadCommand { get; }

    /// <summary>The one main button of the conversion: "Resume", else "Start", else "Changed files"; the others are in its menu.</summary>
    public RelayCommand MainRunCommand { get; }

    private enum MainRun
    {
        None,
        Resume,
        Start,
        Changed,
    }

    /// <summary>
    /// What the main button does now. When the list has the files of the inputs, it decides: "Resume" when a file of it goes on, else
    /// "Start", else "Changed files"; an earlier run of the output folder that the list does not take (a type taken off since, for
    /// example) goes on only from the menu. Without such a list (nothing listed yet, or a past output opened), the run of the output
    /// folder comes first: both "Start" and "Resume" can be pressed then, and going on loses nothing.
    /// </summary>
    private MainRun NextRun()
    {
        if (IsRunning)
        {
            return MainRun.None;
        }

        var resume = ResumeCommand.CanExecute(null);
        if (resume && (_entries.Count == 0 || FileStates.ToResume(_entries).Count > 0))
        {
            return MainRun.Resume;
        }

        return StartCommand.CanExecute(null) ? MainRun.Start
            : StartChangedCommand.CanExecute(null) ? MainRun.Changed
            : resume ? MainRun.Resume
            : MainRun.None;
    }

    /// <summary>The text of the main button, with what it takes: "Resume (go on 2, add a step 1, new 3)".</summary>
    public string MainRunText => NextRun() switch
    {
        MainRun.Resume => ResumeText(),
        MainRun.Start => Files.Count > 0 ? UiText.Get("Main_RunStartCount", Files.Count) : UiText.Get("Main_Start"),
        MainRun.Changed => ChangedFileCount is > 0 and var changed ? UiText.Get("Main_RunChangedCount", changed)
            : UiText.Get("Main_ChangedOnly"),
        _ => IsRunning ? UiText.Get("Main_RunRunning") : UiText.Get("Main_RunNothing"),
    };

    public string MainRunTip => NextRun() switch
    {
        MainRun.Resume => UiText.Get("Main_ResumeTip"),
        MainRun.Start => UiText.Get("Main_StartTip"),
        MainRun.Changed => UiText.Get("Main_ChangedOnlyTip"),
        _ => UiText.Get("Main_RunNothingTip"),
    };

    /// <summary>"Changed files" in the menu, with how many files it converts when the list knows it.</summary>
    public string ChangedMenuText => ChangedFileCount is > 0 and var changed ? UiText.Get("Main_ChangedOnlyCount", changed)
        : UiText.Get("Main_ChangedOnly");

    /// <summary>"Run Step3 again" in the menu, with how many pages it reads.</summary>
    public string RereadMenuText => RereadPageCount is > 0 and var pages ? UiText.Get("Main_RereadCount", pages)
        : UiText.Get("Main_Reread");

    /// <summary>The files chosen in the list can be converted again from Step1.</summary>
    public bool CanReconvertSelected =>
        CanEdit && (Selected is { Source: not null } || _selectedFiles.Any(f => f.Source is not null));
        // a file with an earlier conversion (ReconvertAsync)

    private IReadOnlyList<FileItemViewModel> _selectedFiles = [];

    /// <summary>The files chosen in the list (it can choose several; <see cref="Selected"/> is one of them).</summary>
    public void SetSelectedFiles(IReadOnlyList<FileItemViewModel> files)
    {
        _selectedFiles = files;
        Raise(nameof(CanReconvertSelected));
    }

    /// <summary>The files of the list that "Resume" takes: those that go on (or are tried again), those that get a step, and the new
    /// ones.</summary>
    public (int GoOn, int Steps, int New) ResumeCounts
    {
        get
        {
            var take = FileStates.ToResume(_entries);
            var steps = take.Count(e => e.State == FileState.StepPending);
            var fresh = take.Count(e => e.State == FileState.NotConverted);
            return (take.Count - steps - fresh, steps, fresh);
        }
    }

    private string ResumeText()
    {
        var (goOn, steps, fresh) = ResumeCounts;
        if (goOn + steps + fresh == 0)
        {
            return UiText.Get("Main_Resume"); // the run of the output folder goes on (a past output, or a list not made yet)
        }

        var parts = new List<string>();
        if (goOn > 0)
        {
            parts.Add(UiText.Get("Main_RunPartGoOn", goOn));
        }

        if (steps > 0)
        {
            parts.Add(UiText.Get("Main_RunPartStep", steps));
        }

        if (fresh > 0)
        {
            parts.Add(UiText.Get("Main_RunPartNew", fresh));
        }

        return UiText.Get("Main_RunResumeCount", string.Join(UiText.Get("Main_RunPartSeparator"), parts));
    }

    /// <summary>
    /// The files of the list that "Changed files" converts: as <see cref="PreviousOutputs.ChangedOnly"/> takes them, those that are not up
    /// to date (never converted, their last conversion not finished, or changed since).
    /// </summary>
    public int ChangedFileCount
    {
        get
        {
            // A run of a folder made with the other layout wrote elsewhere: its files are converted as new ones (PreviousOutputs.Load).
            var layout = _store.Current.Output.FolderLayout;
            var elsewhere = _entries.Select(e => e.Job).OfType<JobState>().Distinct()
                .Where(j => j.Options.FolderLayout != layout && j.Inputs.Any(Directory.Exists)).Select(j => j.JobId).ToHashSet();
            return _entries.Count(e => e.State != FileState.RunningElsewhere // the run leaves out a file that another process converts
                && (e.Document is not { } document || !document.IsDone() || e.State == FileState.Changed
                    || elsewhere.Contains(document.JobId)));
        }
    }

    /// <summary>
    /// The pages "Run Step3 again" reads (FR-139), as <see cref="RereadAsync"/> takes them: the job of the first file of the list that has
    /// some; of its documents in the list, the marked pages and the pages read with other settings than those of now (they are marked when
    /// it
    /// starts); and the marked pages of its documents that the list does not show (the reading takes the whole job).
    /// </summary>
    public int RereadPageCount
    {
        get
        {
        if (!Step3)
        {
            return 0;
        }

        Guid? job = null;
        var count = 0;
        foreach (var document in Files.Select(f => f.Source).OfType<DocumentRecord>())
        {
            var stale = document.Step3 == StepStatus.Done
                ? RereadMarks.Stale(document, CurrentStep3(document.Kind).Model, CurrentStep3(document.Kind).Prompt,
                    CurrentStep3(document.Kind).Mode).Select(p => p.Index).ToHashSet()
                : [];
            var pages = RereadMarks.Markable(document).Count(p => p.RereadMark || stale.Contains(p.Index));
            if (pages == 0 || document.JobId == Guid.Empty || (job is { } id && id != document.JobId))
            {
                continue;
            }

            job = document.JobId;
            count += pages;
        }

        return job is { } id2 ? count + UnlistedMarkedPages(id2) : count;
        }
    }

    /// <summary>The marked pages of the documents of a job that the list does not show; read once for each list (they change only when a
    /// run ends).</summary>
    private int UnlistedMarkedPages(Guid job)
    {
        if (_unlistedMarks is { } known && known.Job == job)
        {
            return known.Pages;
        }

        var listed = Files.Select(f => f.Source).OfType<DocumentRecord>().Where(d => d.JobId == job).Select(d
            => d.DocId).ToHashSet(StringComparer.Ordinal);
        var pages = 0;
        try
        {
            var store = new StateStore(_store.Current.Output.Folder);
            foreach (var id in store.LoadJob(job)?.Documents.Where(id => !listed.Contains(id)) ?? [])
            {
                pages += store.LoadDocument(job, id) is { } document ? RereadMarks.Count(document).Marked : 0;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // The count leaves them out; the reading itself tells what it could not read.
        }

        _unlistedMarks = (job, pages);
        return pages;
    }

    private (Guid Job, int Pages)? _unlistedMarks;

    private void RaiseRunTexts()
    {
        MainRunCommand.RaiseCanExecuteChanged();
        Raise(nameof(MainRunText));
        Raise(nameof(MainRunTip));
        Raise(nameof(ChangedMenuText));
        Raise(nameof(RereadMenuText));
        Raise(nameof(CanReconvertSelected));
    }

    /// <summary>The pages that are marked can be read again: Step 3 is on, nothing is running, and a page is marked (FR-139).</summary>
    public bool CanReread => !IsRunning && Step3 && (Files.Any(f => f.RereadCount.Marked > 0) || StaleCount() > 0);

    /// <summary>The model and the prompt that a reading of a file of this kind would use now: the choices on the screen (FR-139).</summary>
    private (string? Model, string Prompt, Step3Mode Mode) CurrentStep3(DocumentKind kind)
    {
        var settings = _store.Current;
        return (Step3Settings.ModelText(settings.FindConnection(settings.Vlm.Selected)),
            Step3Settings.PromptText(settings.Vlm.Prompts.VariantsOf(kind).Selected), settings.Steps.Step3Mode);
    }

    /// <summary>How many pages of the list were read with other settings than those on the screen (the connection, the prompt of their kind
    /// of file): Step 3 can be run again for them.</summary>
    public int StaleCount() => Files.Sum(f => f.Source is { } document && document.Step3 == StepStatus.Done
        ? RereadMarks.Stale(document, CurrentStep3(document.Kind).Model, CurrentStep3(document.Kind).Prompt,
            CurrentStep3(document.Kind).Mode).Count()
        : 0);

    /// <summary>The state of "Run Step 3 again" is worked out again (the settings of Step 3 or the list changed).</summary>
    public void RaiseRereadState()
    {
        RereadCommand.RaiseCanExecuteChanged();
        Raise(nameof(CanReread));
        Raise(nameof(RereadMenuText));
    }

    /// <summary>The marks of a re-reading can be put on the files chosen in the list: Step 3 is on and nothing runs (FR-138).</summary>
    public bool CanMarkSelectedForReread => !IsRunning && Step3 && Selected is { CanReread: true };

    /// <summary>
    /// Puts the marks of a re-reading on the pages of a document, or takes them off (FR-138); <paramref name="pages"/> null is every page.
    /// Not while something runs (the state is being written). Returns false when the marks could not be kept.
    /// </summary>
    public bool SetRereadMarks(DocumentRecord document, IEnumerable<int>? pages, bool marked)
    {
        if (IsRunning)
        {
            return false;
        }

        var store = new StateStore(_store.Current.Output.Folder);
        var saved = pages is null
            ? RereadMarks.SetAll(store, document, marked)
            : RereadMarks.Set(store, document, pages, marked);
        RefreshRereadMarks(document);
        return saved;
    }

    /// <summary>Marks the pages of the document that could not be read.</summary>
    public bool MarkFailedForReread(DocumentRecord document)
    {
        if (IsRunning)
        {
            return false;
        }

        var saved = RereadMarks.MarkFailed(new StateStore(_store.Current.Output.Folder), document);
        RefreshRereadMarks(document);
        return saved;
    }

    private void RefreshRereadMarks(DocumentRecord document)
    {
        Raise(nameof(CanMarkSelectedForReread));
        Files.FirstOrDefault(f => ReferenceEquals(f.Source, document))?.Reproject();
        RereadCommand.RaiseCanExecuteChanged();
        Raise(nameof(CanReread));
        Raise(nameof(RereadMenuText));
    }

    /// <summary>
    /// Reads the marked pages again (FR-139): only those pages go to the VLM, with the connection and the prompts that are chosen on the
    /// screen. Step 1 and
    /// Step 2 are not done again, and the earlier text of a page stays until the page has been read.
    /// </summary>
    public Task RereadAsync()
    {
        if (!CanReread || !ConfirmSending())
        {
            return Task.CompletedTask;
        }

        // The pages that were read with other settings than those on the screen are read again too: they are marked, so that the list shows
        // it.
        var store = new StateStore(_store.Current.Output.Folder);
        foreach (var file in Files.Where(f => f.Source is { Step3: StepStatus.Done }).ToList())
        {
            var document = file.Source!;
            var (model, prompt, step3Mode) = CurrentStep3(document.Kind);
            if (RereadMarks.Stale(document, model, prompt, step3Mode).Any())
            {
                RereadMarks.MarkStale(store, document, model, prompt, step3Mode);
                RefreshRereadMarks(document);
            }
        }

        // The files of the list are one run (FR-130): the marked pages of the first file's job. A document of another job is not read here.
        var jobId = Files.Where(f => f.RereadCount.Marked > 0).Select(f => f.Source?.JobId).FirstOrDefault(id
            => id is { } v && v != Guid.Empty);
        if (jobId is null)
        {
            SetStatus(() => UiText.Get("Status_RereadNoJob"));
            return Task.CompletedTask;
        }

        return RunAsync((service, snapshot, token) =>
            service.ResumeAsync(
                new ResumeRequest
                {
                    OutputFolder = snapshot.Output.Folder,
                    JobId = jobId,
                    Mode = ResumeMode.Reread,
                    Step3 = true,
                    PromptNames = ConvertRequest.OptionsFrom(snapshot).PromptNames,
                    Step3Mode = snapshot.Steps.Step3Mode,
                },
                token));
    }

    public RelayCommand RedoAllCommand { get; }

    public RelayCommand AddFilesCommand { get; }

    public RelayCommand AddFolderCommand { get; }

    public RelayCommand ClearInputsCommand { get; }

    public RelayCommand RemoveSelectedInputsCommand { get; }

    /// <summary>The rows selected in the list of inputs; the window sets it when the selection changes.</summary>
    public IReadOnlyList<string> SelectedInputPaths { get; private set; } = [];

    public void SetSelectedInputs(IEnumerable<string> paths)
    {
        SelectedInputPaths = [.. paths];
        RemoveSelectedInputsCommand.RaiseCanExecuteChanged();
    }

    public RelayCommand BrowseOutputCommand { get; }

    public RelayCommand ConnectionSettingsCommand { get; }

    public RelayCommand ExtractorSettingsCommand { get; }

    public RelayCommand PromptsCommand { get; }

    /// <summary>How the page image of a page is written in the Markdown: 0 an image that a viewer shows, 1 a comment that it does not, 2 a
    /// link (FR-149).</summary>
    public int PageImageIndex
    {
        get => (int)_store.Current.Steps.PageImage;
        set
        {
            if (value is >= 0 and <= 2)
            {
                _store.Update(s => s.Steps.PageImage = (PageImageStyle)value);
            }

            Raise();
        }
    }

    /// <summary>Write the VLM results to a separate file (FR-058).</summary>
    public bool VlmSeparate
    {
        get => _store.Current.Steps.VlmSeparate;
        set
        {
            _store.Update(s => s.Steps.VlmSeparate = value);
            Raise();
            Raise(nameof(VlmSeparateIndex));
        }
    }

    /// <summary>Where the results of Step3 go, as the list shows it: 0 in the Markdown, 1 in a separate file (FR-058).</summary>
    public int VlmSeparateIndex
    {
        get => VlmSeparate ? 1 : 0;
        set => VlmSeparate = value == 1;
    }

    /// <summary>What is done with the tables of the VLM result where the text of the page has a table: 0 they stay, 1 Step1 replaces them,
    /// 2 they are left out (FR-105).</summary>
    public int Step1TablesIndex
    {
        get => (int)_store.Current.Steps.Step1Tables;
        set
        {
            if (value is >= 0 and <= 2)
            {
                _store.Update(s => s.Steps.Step1Tables = (Step1TablesMode)value);
            }

            Raise();
        }
    }

    /// <summary>Leave the tables that the VLM wrote again on a page out of the Markdown (FR-124).</summary>
    /// <summary>
    /// "Start" and "Reconvert all" write a file that was converted before into its earlier folder (true) or into a new folder (false)
    /// (FR-129).
    /// The two items of the drop-down list beside the buttons are the two values (<see cref="SameFolderIndex"/>).
    /// </summary>
    public bool SameFolder
    {
        get => _store.Current.Output.SameFolder;
        set
        {
            if (value != _store.Current.Output.SameFolder)
            {
                _store.Update(s => s.Output.SameFolder = value);
                Raise();
                Raise(nameof(SameFolderIndex));
            }
        }
    }

    /// <summary>The drop-down list: 0 makes a new folder, 1 writes into the earlier one.</summary>
    public int SameFolderIndex
    {
        get => SameFolder ? 1 : 0;
        set => SameFolder = value == 1;
    }

    public bool DropRepeatedTables
    {
        get => _store.Current.Steps.DropRepeatedTables;
        set
        {
            _store.Update(s => s.Steps.DropRepeatedTables = value);
            Raise();
        }
    }

    /// <summary>How Step3 uses the VLM (FR-150): 0 adds to the text of Step1, 1 reads every page whole.</summary>
    public int Step3ModeIndex
    {
        get => (int)_store.Current.Steps.Step3Mode;
        set
        {
            if (value is >= 0 and <= 1)
            {
                _store.Update(s => s.Steps.Step3Mode = (Step3Mode)value);
                RaiseRereadState(); // the pages read with the other use can be read again
            }

            Raise();
        }
    }

    /// <summary>Step 3: read the page images with the VLM.</summary>
    public bool Step3
    {
        get => _store.Current.Steps.Step3;
        set
        {
            _store.Update(s => s.Steps.Step3 = value);
            RefreshEntriesForSteps();
            Raise(nameof(CanEditVlmSeparate));
            Raise(nameof(CanEditStep1Tables));
            Raise(nameof(CanEditPrompts));
            Raise(nameof(PagesTip));
            Raise(nameof(PdfHintVisibility));
            Raise(nameof(Step3DetailsVisibility));
            Raise(nameof(PagesVisibility));
            RereadCommand.RaiseCanExecuteChanged();
            Raise(nameof(CanReread));
            Raise(nameof(RereadMenuText));
            Raise(nameof(CanMarkSelectedForReread));
            Raise();
        }
    }

    /// <summary>The name of the VLM connection in use, for display.</summary>
    public string ConnectionInUse => string.IsNullOrEmpty(_store.Current.Vlm.Selected) ? UiText.Get("Conn_None")
        : _store.Current.Vlm.Selected;

    private Task OpenConnectionSettingsAsync()
    {
        ShowConnectionSettings?.Invoke();
        RaiseConnection(); // the window may have added, removed or chosen a connection
        return Task.CompletedTask;
    }

    private Task OpenExtractorSettingsAsync()
    {
        ShowExtractorSettings?.Invoke();

        // The window may have added, removed or renamed extractors, or changed what is chosen.
        foreach (var name in new[] { nameof(ExtractorChoices), nameof(ExtractorVisibility), nameof(ExtractorDocx),
            nameof(ExtractorXlsx), nameof(ExtractorPptx), nameof(ExtractorPdf) })
        {
            Raise(name);
        }

        RaiseOptions();

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _cancellation?.Cancel();
        _elsewhereTimer?.Dispose();
        _store.Dispose();
    }

    private System.Threading.Timer? _elsewhereTimer;

    /// <summary>
    /// While the list has a file that another process converts (FR-157), its state is looked for again every 10 seconds, so that it can be
    /// taken when that run has ended.
    /// </summary>
    private void ScheduleElsewhereCheck()
    {
        if (!_entries.Any(e => e.State == FileState.RunningElsewhere))
        {
            _elsewhereTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            return;
        }

        _elsewhereTimer ??= new System.Threading.Timer(_ => _dispatcher.BeginInvoke(() =>
        {
            if (!IsRunning && _entries.Any(e => e.State == FileState.RunningElsewhere) && Files.Any(f => f.Entry is not null))
            {
                _ = RefreshPreviousAsync(showFiles: true);
            }
        }));
        _elsewhereTimer.Change(TimeSpan.FromSeconds(10), Timeout.InfiniteTimeSpan);
    }

    private TaskCompletionSource? _runFinished;

    /// <summary>
    /// Asks a conversion that is running to stop, and waits until it has closed what it opened (Office, the connection, the state of the
    /// job).
    /// Returns false when it did not finish within the time.
    /// </summary>
    public async Task<bool> StopAsync(TimeSpan timeout)
    {
        if (!IsRunning || _runFinished is not { } finished)
        {
            return true;
        }

        SetStatus(() => UiText.Get("Status_Interrupting"));
        _cancellation?.Cancel();
        return await Task.WhenAny(finished.Task, Task.Delay(timeout)).ConfigureAwait(true) == finished.Task;
    }
}
