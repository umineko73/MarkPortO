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

/// <summary>What a folder dialog is for; each purpose remembers the folder it was last opened in on its own.</summary>
public enum FolderPurpose
{
    Input,
    Output,
}

/// <summary>
/// The main window: what to convert, where to put it, and the list of files with the state of each. It only
/// collects the user's choices and calls <see cref="ConvertService"/>, like the command line does (constitution II).
/// Every value the user sets is written to settings.json at once and comes back at the next start (FR-018).
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly SettingsStore _store;
    private readonly Dispatcher _dispatcher;
    private CancellationTokenSource? _cancellation;
    private string _status = string.Empty;
    private Func<string> _statusSource = () => string.Empty; // makes the text again when the language changes
    private bool _running;
    private bool _refreshingFiles;
    private int _refreshes; // the refreshes of the list that are running (on the UI thread)
    private int _waits; // the waits until the screen can be used again that are running (on the UI thread)
    private int _waitTurn;
    // counts the times the screen began to wait, so that a delay of an earlier wait does not show the message of a later one
    private bool _showsWait;
    private Func<string> _waitText = () => string.Empty; // makes the text again when the language changes
    private Task _addTurn = Task.CompletedTask; // the inputs added before, checked one after another (AddInputsAsync)
    private int _inputsReplaced;
    // counts the times the list of inputs was put in whole (OpenFromHistory): an add asked for before is not taken
    private bool _readFirstAgain;
    // going back to an input of the history: the conditions of the first are read again, though its key is the same
    private string _dpiText;
    private string _pageRangeText = string.Empty;
    private FileItemViewModel? _selected;
    private PreviousRun? _previous;

    /// <summary>The files of the inputs, each with its last record in the output folder (FR-157); empty when not looked for.</summary>
    private IReadOnlyList<FileEntry> _entries = [];
    private int _scanVersion;

    // The inputs are being set together with the list of files (a past output is opened): the change of the inputs does not refill the
    // list.
    private bool _keepList;

    // FR-156・FR-158: the first input and output folder whose conditions are on the screen (null: none); a work set stops both (FR-159)
    // until the inputs are changed.
    private string? _firstKey;
    private bool _restoreSuspended;

    // A note for the status that the next search of the states shows with its own text (FR-160, FR-159).
    private string? _pendingNote;

    // FR-159: the work set that was opened, and its conditions, until the inputs are changed.
    private string? _workSetName;
    private string? _workSetConditions;

    public MainViewModel(SettingsStore store, Dispatcher dispatcher)
    {
        _store = store;
        _dispatcher = dispatcher;

        var loaded = store.Load();
        var messages = loaded.Warnings.Concat(loaded.ValidationErrors).ToList();
        _statusSource = () => messages.Count > 0 ? string.Join(" / ", messages) : UiText.Get("Status_Ready");

        var settings = store.Current;
        InputPaths = new ObservableCollection<string>(settings.Input.Paths);
        _dpiText = settings.Images.Dpi.ToString(CultureInfo.InvariantCulture);
        if (DetectEngines() is { } engineNote)
        {
            var before = _statusSource;
            _statusSource = () => messages.Count > 0 ? $"{before()} / {engineNote()}" : engineNote();
            ConditionsExpanded = true; // the engine is in the folded part: the message is about it
        }

        _status = _statusSource();

        // The line of the folded part is made again when one of its items changes (FR-102).
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Recurse) or nameof(FolderLayoutIndex) or nameof(TypeDocx)
                or nameof(TypeXlsx) or nameof(TypePptx) or nameof(TypePdf)
                or nameof(SelectedEngine) or nameof(DpiText) or nameof(Emphasis) or nameof(ExtractPictures)
                    or nameof(ExtractShapes) or nameof(GroupNearShapes) or nameof(ChartPictures)
                or nameof(ExtractorDocx) or nameof(ExtractorXlsx) or nameof(ExtractorPptx) or nameof(ExtractorPdf)
                or nameof(IncludeHiddenSheets) or nameof(IncludeHiddenSlides) or nameof(IncludeOffSlideText) or nameof(UsePdfText)
                or nameof(ExcelColumns) or nameof(ExcelSheet) or nameof(ExcelPrintArea)
                or nameof(PageImageIndex) or nameof(Step2) or nameof(Step3)
                or nameof(VlmSeparate) or nameof(Step1TablesIndex) or nameof(DropRepeatedTables)
                or nameof(StructureNote) or nameof(Chunks) or nameof(ChunkTokenBudget) or nameof(ExcelPerSheet) or nameof(TableStyleIndex) or nameof(MathStyleIndex))
            {
                Raise(nameof(ConditionSummaryText));
            }

            // Whether the settings still have the values of the preset is worked out again after any change (FR-151).
            if (e.PropertyName is not (nameof(PresetStateText) or nameof(Status) or nameof(FinishedCount)
                or nameof(ProgressText) or nameof(ProgressVisibility)))
            {
                Raise(nameof(PresetStateText));
            }
        };

        // The four ways to convert; the list of files decides which can be pressed (FR-129):
        // empty: "Start". Something not finished: "Resume" and "Reconvert all". Everything done: "Reconvert all" and "Changed files only".
        // FR-157: "Start" when the list is empty or no file has been converted; "Reconvert all" otherwise.
        StartCommand = new RelayCommand(StartAllAsync, () => CanStart() && (Files.Count == 0 || ListIsNotConverted));
        ResumeCommand = new RelayCommand(
            () => FileStates.ToResume(_entries).Count > 0
                ? ResumeFilesAsync()
                : ResumeAsync(_previous is { CanResume: true } ? ResumeMode.Unfinished : ResumeMode.RetryFailed),
            () => !IsRunning && HasPrevious);
        RedoAllCommand = new RelayCommand(StartAllAsync, () => CanStart() && Files.Count > 0 && !ListIsNotConverted);
        StartChangedCommand = new RelayCommand(
            () => StartAsync(RunKind.ChangedOnly),
            () => CanStart() && (_entries.Count > 0 ? _entries.Any(e => e.State == FileState.Changed)
                : Files.Count > 0 && Files.All(f => f.IsDone)));
        RereadCommand = new RelayCommand(() => RereadAsync(), () => CanReread);
        InterruptCommand = new RelayCommand(InterruptAsync, () => IsRunning);
        MainRunCommand = new RelayCommand(
            () =>
            {
                (NextRun() switch
                {
                    MainRun.Resume => ResumeCommand,
                    MainRun.Start => StartCommand,
                    MainRun.Changed => StartChangedCommand,
                    _ => null,
                })?.Execute(null);
                return Task.CompletedTask;
            },
            () => NextRun() != MainRun.None);
        AddFilesCommand = new RelayCommand(AddFilesAsync, () => !IsRunning);
        RefreshFilesCommand = new RelayCommand(() => RefreshPreviousAsync(showFiles: true),
            () => !IsRunning && !IsRefreshingFiles && InputPaths.Count > 0);
        AddFolderCommand = new RelayCommand(AddFolderAsync, () => !IsRunning);
        ClearInputsCommand = new RelayCommand(ClearInputsAsync, () => !IsRunning);
        RemoveSelectedInputsCommand = new RelayCommand(RemoveSelectedInputsAsync, () => !IsRunning && SelectedInputPaths.Count > 0);
        BrowseOutputCommand = new RelayCommand(BrowseOutputAsync, () => !IsRunning);
        ConnectionSettingsCommand = new RelayCommand(OpenConnectionSettingsAsync, () => !IsRunning);
        ExtractorSettingsCommand = new RelayCommand(OpenExtractorSettingsAsync, () => !IsRunning);
        PromptsCommand = new RelayCommand(() => { ShowPrompts?.Invoke(); RefreshPrompts(); return Task.CompletedTask; }, () => !IsRunning);
        PromptChoices = [.. new[] { DocumentKind.Docx, DocumentKind.Xlsx, DocumentKind.Pptx, DocumentKind.Pdf }.Select(k
            => new PromptChoiceViewModel(k, _store))];

        // FR-130: the list of files shows the earlier conversion of the inputs of the screen, so a change of the inputs looks for it again
        // (the list empties when the output folder has no conversion of the new inputs).
        InputPaths.CollectionChanged += (_, _) =>
        {
            _folderScan = null;
            _singleInputIsFile = null;
            if (!_keepList)
            {
                InputsChanged();
            }
        };
        Files.CollectionChanged += (_, _) =>
        {
            _unlistedMarks = null;
            _selectedFiles = [];
            UpdateRunCommands();
            RaiseProgress();
        };
        foreach (var choice in PromptChoices)
        {
            choice.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(PromptChoiceViewModel.SelectedIndex))
                {
                    RaiseRereadState();
                }
            };
        }
        _ = RefreshPreviousAsync(showFiles: true, appendToStatus: true, inputsChanged: true);
        // the earlier state of the inputs (FR-156〜158)
    }

    private void InputsChanged()
    {
        _restoreSuspended = false;
        _workSetName = null;
        UpdateRunCommands();
        _ = RefreshPreviousAsync(showFiles: true, inputsChanged: true);
    }

    /// <summary>Opens the window for VLM connections (set by the window).</summary>
    public Action? ShowConnectionSettings { get; set; }

    public Action? ShowExtractorSettings { get; set; }

    public Action? ShowPrompts { get; set; }

    /// <summary>The choice of the prompt for each kind of file (FR-115).</summary>
    public IReadOnlyList<PromptChoiceViewModel> PromptChoices { get; } = [];

    /// <summary>The settings of Step 3 are shown while Step 3 is on (FR-102): they do nothing when it is off.</summary>
    public System.Windows.Visibility Step3DetailsVisibility
        => Step3 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    /// <summary>The page range is shown for one file only (FR-097).</summary>
    public System.Windows.Visibility PagesVisibility => Step3DetailsVisibility == System.Windows.Visibility.Visible && IsOneFile
        ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    // ---- what the view needs to show dialogs (set by the window) ----

    public Func<FolderPurpose, string?>? PickFolder { get; set; }

    public Func<IReadOnlyList<string>>? PickFiles { get; set; }

    /// <summary>Asks a yes/no question with the given text; true for yes (set by the window).</summary>
    public Func<string, bool>? Confirm { get; set; }

    /// <summary>Asks whether to add inputs whose earlier output folder or conditions differ from the first (FR-160); true adds
    /// them.</summary>
    public Func<string, bool>? ConfirmAdd { get; set; }

    /// <summary>Tells the user, in a dialog, why a conversion did not start or stopped because of the VLM (the status bar alone is easy to
    /// miss).</summary>
    public Action<string>? ShowStopped { get; set; }

    // ---- state ----

    public ObservableCollection<string> InputPaths { get; }

    public RelayCommand RefreshFilesCommand { get; }

    private readonly FileList _files = [];
    public ObservableCollection<FileItemViewModel> Files => _files;

    // Notify the grid and recalculate commands and totals once, not once for every file.
    private sealed class FileList : ObservableCollection<FileItemViewModel>
    {
        public void Replace(IEnumerable<FileItemViewModel> rows)
        {
            var next = rows.ToList();
            CheckReentrancy();
            Items.Clear();
            foreach (var row in next)
            {
                Items.Add(row);
            }

            OnPropertyChanged(new(nameof(Count)));
            OnPropertyChanged(new("Item[]"));
            OnCollectionChanged(new(System.Collections.Specialized.NotifyCollectionChangedAction.Reset));
        }
    }

    public FileItemViewModel? Selected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value))
            {
                Raise(nameof(CanMarkSelectedForReread));
                Raise(nameof(CanReconvertSelected));
            }
        }
    }

    public string Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    /// <summary>
    /// Shows a message in the status bar. The message is kept as the way to make it, so that it is made again in the new
    /// language when the language is changed.
    /// </summary>
    private void SetStatus(Func<string> source)
    {
        _statusSource = source;
        Status = source();
    }

    // ---- the folded part of the conditions (FR-102) ----

    /// <summary>The part with the kinds of file and the conversion is open. It is kept in the settings.</summary>
    public bool ConditionsExpanded
    {
        get => _store.Current.Ui.ConditionsExpanded;
        set
        {
            if (value == _store.Current.Ui.ConditionsExpanded)
            {
                return;
            }

            _store.Update(s => s.Ui.ConditionsExpanded = value);
            Raise();
            Raise(nameof(ConditionsCollapsedVisibility));
        }
    }

    /// <summary>The line of the choices is shown when the part is closed.</summary>
    public System.Windows.Visibility ConditionsCollapsedVisibility
        => ConditionsExpanded ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;

    /// <summary>What is chosen in the folded part, in one line.</summary>
    public string ConditionSummaryText => ConditionSummary.Build(_store.Current);

    /// <summary>An item of the folded part (<c>dpi</c>, <c>engine</c>, <c>types</c>) was refused while the part was closed: the part is
    /// open now, the screen puts the focus on the item.</summary>
    public event Action<string>? ConditionItemRejected;

    private void OpenCondition(string item)
    {
        if (ConditionsExpanded)
        {
            return; // it is on the screen already
        }

        ConditionsExpanded = true;
        ConditionItemRejected?.Invoke(item);
    }

}

/// <summary>An engine the combo box offers.</summary>
public sealed record EngineChoice(EngineKind Kind, string Name);
