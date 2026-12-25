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
    // ---- running ----

    /// <summary>
    /// The question before page images are sent outside the local network (FR-051): where they go, that charges may apply,
    /// and the limits. <c>true</c> when nothing needs to be asked, or the user said yes. Without the consent nothing is asked
    /// here: the check before the run reports it.
    /// </summary>
    /// <summary>The chosen connection sends outside the PC and the user has to be asked before each run (FR-114).</summary>
    private bool SendingNeedsQuestion()
    {
        var settings = _store.Current;
        return settings.FindConnection(settings.Vlm.Selected) is { } connection
            && ExternalConsent.IsRequired(connection)
            && ExternalConsent.MayUse(connection)
            && Confirm is not null;
    }

    /// <param name="readsStep3">Whether the run reads pages with the VLM; by default, Step3 on the screen.</param>
    private bool ConfirmSending(bool? readsStep3 = null)
    {
        var settings = _store.Current;
        if (!(readsStep3 ?? settings.Steps.Step3)
            || settings.FindConnection(settings.Vlm.Selected) is not { } connection
            || !ExternalConsent.IsRequired(connection)
            || !ExternalConsent.MayUse(connection)
            || Confirm is not { } confirm)
        {
            return true;
        }

        var none = UiText.Get("Conn_LimitNone");
        var limits = connection.MaxPages is null && connection.MaxCostUsd is null
            ? string.Empty
            : UiText.Get(
                "Confirm_StartExternalLimits",
                connection.MaxPages?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? none,
                connection.MaxCostUsd?.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) ?? none);
        var prompts = settings.Vlm.Prompts;
        var language = LanguageResolver.Resolve(settings.Ui.Language);
        bool SendsText(DocumentKind kind)
        {
            try
            {
                return PromptSupplement.UsesPageText(prompts.Resolve(kind, language, prompts.VariantsOf(kind).Selected));
            }
            catch (PromptNotFoundException)
            {
                return false; // the run stops with a message of its own
            }
        }

        if (new[] { DocumentKind.Docx, DocumentKind.Xlsx, DocumentKind.Pptx }.Any(SendsText))
        {
            limits = UiText.Get("Confirm_StartExternalText") + limits;
        }

        return confirm(UiText.Get("Confirm_StartExternal", InputPaths.Count, ExternalConsent.Destination(connection), limits));
    }

    /// <summary>How a run that starts from the inputs converts them.</summary>
    private enum RunKind
    {
        /// <summary>Every file, each into a new folder.</summary>
        New,

        /// <summary>Every file, each into the folder of its earlier conversion when it has one (FR-129).</summary>
        SameFolders,

        /// <summary>Only the files that changed since their last conversion, into their earlier folders (FR-126).</summary>
        ChangedOnly,
    }

    private Task StartAsync(RunKind kind)
    {
        if (!ConfirmSending())
        {
            return Task.CompletedTask;
        }

        // The interrupted runs that this one replaces are given up once it has really started (FR-013g). There is no question first:
        // "Reconvert all" says what it does, and "Resume" is the button beside it (FR-129).
        return StartRunAsync(kind, RunsAStartReplaces());
    }

    /// <summary>
    /// The interrupted runs of the inputs that a new run replaces (FR-013g): when the list has the files of the inputs, only the runs whose
    /// unfinished files are all in it. A run with a file that the list does not take (a type taken off since, for example) is kept for a
    /// later
    /// "Resume", as the main button offers "Start" then (run button review MP-07).
    /// </summary>
    public IReadOnlyList<Guid> RunsAStartReplaces()
    {
        if (_previous is not { CanResume: true })
        {
            return [];
        }

        var store = new StateStore(_store.Current.Output.Folder);
        var runs = store.FindResumableJobs([.. InputPaths], includeFinishedWithErrors: false);
        if (_entries.Count == 0)
        {
            return [.. runs.Select(j => j.JobId)];
        }

        var listed = _entries.Select(e => e.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return
        [
            .. runs.Where(job => job.Documents.All(id =>
                store.LoadDocument(job.JobId, id) is not { } document || document.IsDone()
                    || listed.Contains(Path.GetFullPath(document.SourcePath))))
                .Select(j => j.JobId),
        ];
    }

    /// <summary>
    /// "Start" and "Reconvert all" (FR-129): every file of the inputs is converted with the conditions on the screen. A file that was
    /// converted
    /// before goes to a new folder or into its earlier folder, as chosen beside the buttons (<see cref="SameFolder"/>).
    /// </summary>
    private Task StartAllAsync() => StartAsync(SameFolder ? RunKind.SameFolders : RunKind.New);

    private Task StartRunAsync(RunKind kind, IReadOnlyList<Guid> replaced)
    {
        RememberOutputs(onlyNew: kind == RunKind.ChangedOnly);
        return StartRunCoreAsync(kind, replaced);
    }

    /// <summary>
    /// Remembers the output folder of the inputs (FR-156): of all of them for "Start" and "Reconvert all"; of those not remembered yet for
    /// the
    /// runs that convert files for the first time ("Resume", "changed files").
    /// </summary>
    private void RememberOutputs(bool onlyNew, IReadOnlyCollection<string>? only = null)
    {
        var output = _store.Current.Output.Folder;
        if (string.IsNullOrWhiteSpace(output))
        {
            return;
        }

        var now = DateTimeOffset.Now;
        _store.Update(s =>
        {
            foreach (var input in InputPaths.Where(i => only is null || only.Contains(i)))
            {
                if (!onlyNew || s.History.OutputOf(input) is null)
                {
                    s.History.Remember(input, output, now);
                }
            }
        });
    }

    /// <summary>Forgets the output folders of the inputs (FR-156, "Clear history").</summary>
    public void ClearHistory() => _store.Update(s => s.History.Outputs.Clear());

    /// <summary>The output folders remembered for the inputs (FR-156), newest first: what the list of the history shows.</summary>
    public IReadOnlyList<Core.Settings.OutputMemory> OutputHistory => [.. _store.Current.History.Outputs];

    /// <summary>How an input of the history is now, for its list: what going back to it would find.</summary>
    public enum HistoryState
    {
        /// <summary>The input, the output folder and the records of the input there are there.</summary>
        Ready,

        /// <summary>The input (a file or a folder) is gone: it cannot be gone back to.</summary>
        InputGone,

        /// <summary>The output folder is gone: it cannot be gone back to.</summary>
        OutputGone,

        /// <summary>The output folder has no record of the input: going back puts in the input and the folder, not the
        /// conditions.</summary>
        NoRecord,
    }

    /// <summary>The history with the state of each input now. The records of each output folder are read once.</summary>
    public IReadOnlyList<(Core.Settings.OutputMemory Memory, HistoryState State)> OutputHistoryStates()
    {
        var records = new Dictionary<string, IReadOnlyDictionary<string, (JobState Job,
            DocumentRecord Document)>>(StringComparer.OrdinalIgnoreCase);
        return [.. OutputHistory.Select(o => (o, StateOf(o)))];

        HistoryState StateOf(Core.Settings.OutputMemory memory)
        {
            if (!(File.Exists(memory.Input) || Directory.Exists(memory.Input)))
            {
                return HistoryState.InputGone;
            }

            if (!Directory.Exists(memory.Output))
            {
                return HistoryState.OutputGone;
            }

            if (!records.TryGetValue(memory.Output, out var last))
            {
                try
                {
                    last = FileStates.LastRecords(memory.Output);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
                {
                    // A record that cannot be read: the row says the folder has no record of the input, and the list still opens.
                    last = new Dictionary<string, (JobState Job, DocumentRecord Document)>();
                }

                records[memory.Output] = last;
            }

            return FileStates.RecordsUnder(last, [memory.Input]).Count > 0 ? HistoryState.Ready : HistoryState.NoRecord;
        }
    }

    /// <summary>
    /// Puts the screen back to an input of the history (FR-156): the input alone in the list, and the output folder it was converted into.
    /// The list of files and the conditions then follow from the records there, as when inputs are chosen (FR-157, FR-158). False while a
    /// conversion runs, or when the input or the output folder is gone (nothing changes).
    /// </summary>
    public bool OpenFromHistory(string input, string output)
    {
        if (IsRunning || !(File.Exists(input) || Directory.Exists(input)) || !Directory.Exists(output))
        {
            return false;
        }

        _inputsReplaced++;
        _keepList = true;
        try
        {
            InputPaths.Clear();
            InputPaths.Add(input);
        }
        finally
        {
            _keepList = false;
        }

        SaveInputs();
        _restoreSuspended = false;
        _workSetName = null;
        _readFirstAgain = true; // the conditions are read from the records again (or put back when it has none), though its key is the same
        if (!string.Equals(output, _store.Current.Output.Folder, StringComparison.Ordinal))
        {
            _store.Update(s => s.Output.Folder = output);
            Raise(nameof(OutputFolder));
        }

        UpdateRunCommands();
        _ = RefreshPreviousAsync(showFiles: true, inputsChanged: true);
        return true;
    }

    /// <summary>Forgets the output folders remembered for these inputs (the results of the conversions stay).</summary>
    public void ForgetOutputs(IReadOnlyCollection<string> inputs) =>
        _store.Update(s => s.History.Outputs.RemoveAll(o => inputs.Contains(o.Input, StringComparer.OrdinalIgnoreCase)));

    private Task StartRunCoreAsync(RunKind kind, IReadOnlyList<Guid> replaced) => RunAsync(async (service, snapshot, token) =>
    {
        var found = InputEnumerator.Enumerate(snapshot.Input.Paths, snapshot.Input.Types, snapshot.Input.Recurse,
            snapshot.Output.FolderLayout);
        var elsewhere = RunElsewhere(snapshot);
        if (elsewhere.Count > 0)
        {
            found = found with { Inputs = [.. found.Inputs.Where(i => !elsewhere.Contains(Path.GetFullPath(i.Path)))] };
            if (found.Inputs.Count == 0)
            {
                throw new ConvertStartException(UiText.Get("Status_Files_Elsewhere", elsewhere.Count));
            }
        }

        if (found.Inputs.Count == 0)
        {
            var reasons = found.Warnings.Count > 0 ? " " + string.Join(" ", found.Warnings) : string.Empty;
            throw new ConvertStartException(UiText.Get("Status_NoDocuments", reasons));
        }

        var request = new ConvertRequest
        {
            Inputs = found.Inputs,
            GivenInputs = snapshot.Input.Paths,
            InputFolder = found.InputFolder,
            OutputFolder = snapshot.Output.Folder,
            Options = WithPages(ConvertRequest.OptionsFrom(snapshot)),
        };

        request = kind switch
        {
            RunKind.ChangedOnly => PreviousOutputs.Load(snapshot.Output.Folder, snapshot.Output.FolderLayout).ChangedOnly(request)
                ?? throw new ConvertStartException(UiText.Get("Status_NothingChanged", found.Inputs.Count)),
            RunKind.SameFolders => PreviousOutputs.Load(snapshot.Output.Folder, snapshot.Output.FolderLayout).SameFolders(request),
            _ => request,
        };

        return await service.RunAsync(request, token);
    }, outputFolder => new StateStore(outputFolder).Abandon(replaced));

    /// <summary>
    /// Converts the chosen files of the list again with the conditions on the screen (FR-127). Each goes back to the folder of its earlier
    /// conversion: its Markdown and page images are replaced, so the paths stay the same.
    /// </summary>
    public Task ReconvertAsync(IReadOnlyList<FileItemViewModel> items) =>
        ReconvertAsync([.. items.Select(i => i.Source).OfType<DocumentRecord>()]);

    /// <param name="documents">The earlier conversions of the files (their folders are written again).</param>
    public Task ReconvertAsync(IReadOnlyList<DocumentRecord> documents)
    {
        if (IsRunning || documents.Count == 0 || !ConfirmSending())
        {
            return Task.CompletedTask;
        }

        // Pages that wait to be read again by Step 3 (FR-138): the conversion starts from Step 1 with the settings on the screen, so the
        // marks are not used.
        var waiting = documents.Sum(d => RereadMarks.Count(d).Marked);
        var note = waiting > 0 ? UiText.Get("Confirm_ReconvertMarked", waiting) : string.Empty;
        if (Confirm is { } confirm && !confirm(UiText.Get("Confirm_Reconvert", documents.Count, note)))
        {
            return Task.CompletedTask;
        }

        return RunAsync((service, snapshot, token) =>
        {
            // A document whose job another process runs now is left out (FR-157).
            var locks = new StateStore(snapshot.Output.Folder);
            documents = [.. documents.Where(d => !locks.IsLocked(d.JobId))];
            if (documents.Count == 0)
            {
                throw new ConvertStartException(UiText.Get("Status_Files_Elsewhere", 1));
            }

            var previous = new Dictionary<string, PreviousOutput>(StringComparer.OrdinalIgnoreCase);
            foreach (var document in documents.Where(d => Directory.Exists(d.OutputFolder)))
            {
                previous[Path.GetFullPath(document.SourcePath)] = new PreviousOutput(document.OutputFolder,
                    document.DisplayName, document.SheetFiles);
            }

            var paths = documents.Select(d => d.SourcePath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return service.RunAsync(
                new ConvertRequest
                {
                    Inputs = [.. paths.Select(p => new PlannedInput(p))],
                    // The run is one of the inputs of the screen (FR-130), so that the list shows it when the screen is opened again.
                    GivenInputs = snapshot.Input.Paths.Count > 0 ? snapshot.Input.Paths : paths,
                    OutputFolder = snapshot.Output.Folder,
                    Options = ConvertRequest.OptionsFrom(snapshot),
                    Previous = previous,
                },
                token);
        });
    }

    /// <summary>Puts the page range in the options when it can be used (one file); otherwise it is left out.</summary>
    private OptionsSnapshot WithPages(OptionsSnapshot options)
    {
        options.Pages = !string.IsNullOrWhiteSpace(PageRangeText) && InputPaths.Count == 1 && !Directory.Exists(InputPaths[0])
            ? PageRangeText.Trim() : null;
        return options;
    }

    // The earlier run shown on the screen is the one to resume, whatever the input list holds (FR-013f).
    private Task ResumeAsync(ResumeMode mode)
    {
        if (!ConfirmSending())
        {
            return Task.CompletedTask;
        }

        var jobId = _previous?.Job.JobId;
        return RunAsync((service, snapshot, token) =>
        service.ResumeAsync(
            new ResumeRequest
            {
                OutputFolder = snapshot.Output.Folder,
                JobId = jobId,
                Mode = mode,
                Step2 = snapshot.Steps.Step2,
                Step3 = snapshot.Steps.Step3,
                VlmSeparate = snapshot.Steps.VlmSeparate,
                Step1Tables = snapshot.Steps.Step1Tables,
                PageImage = snapshot.Steps.PageImage,
                DropRepeatedTables = snapshot.Steps.DropRepeatedTables,
                Step3Mode = snapshot.Steps.Step3Mode,
                StructureNote = snapshot.Output.StructureNote,
                Chunks = snapshot.Output.Chunks,
                ChunkTokenBudget = snapshot.Output.ChunkTokenBudget,
                MathStyle = snapshot.Output.MathStyle,
                ExcelPerSheet = snapshot.Output.ExcelPerSheet,
                TableStyle = snapshot.Output.TableStyle,
            },
            token));
    }

    /// <summary>
    /// "Resume" per file (FR-157): the files of each earlier conversion (job) go on in turn, each from where it is (going on, retrying,
    /// adding a step); then the files not converted yet are converted as one new run with the conditions of the screen. The list is one
    /// for all of them. The states are looked for again just before, so that a file another process runs now is not taken.
    /// </summary>
    private async Task ResumeFilesAsync()
    {
        // The question before sending is about the files as they are now, not as the list showed them (a file may have changed since).
        var current = _store.Current;
        IReadOnlyList<string> inputs = [.. current.Input.Paths];
        IReadOnlyList<DocumentKind> types = [.. current.Input.Types];
        var (folder, recurse, layout, step2, step3) = (current.Output.Folder, current.Input.Recurse,
            current.Output.FolderLayout, current.Steps.Step2, current.Steps.Step3);
        IReadOnlyList<FileEntry> found = [];
        await WhileWaitingAsync(() => UiText.Get("Busy_ReadingFiles"), async ()
            => found = await Task.Run(() => FileStates.Find(folder, inputs, types, recurse, layout, step2, step3)));
        var planned = FileStates.ToResume(found);
        if (IsRunning)
        {
            return;
        }

        var reads3 = FileStates.ReadsStep3(planned, step3);
        if (!ConfirmSending(reads3))
        {
            return;
        }

        var asked = reads3 || !SendingNeedsQuestion();
        var notConverted = planned.Where(e => e.State == FileState.NotConverted).Select(e => e.Path).ToList();

        await RunAsync(async (service, snapshot, token) =>
        {
            var entries = FileStates.Find(
                snapshot.Output.Folder, snapshot.Input.Paths, snapshot.Input.Types, snapshot.Input.Recurse,
                    snapshot.Output.FolderLayout, snapshot.Steps.Step2, snapshot.Steps.Step3);
            var take = FileStates.ToResume(entries);
            if (take.Count == 0)
            {
                throw new ConvertStartException(UiText.Get("Status_Files_NothingToResume"));
            }

            if (!asked && FileStates.ReadsStep3(take, snapshot.Steps.Step3))
            {
                // A file changed after the question: it would now send pages that were not asked about.
                throw new ConvertStartException(UiText.Get("Status_Files_ChangedBeforeStart"));
            }

            var options = WithPages(ConvertRequest.OptionsFrom(snapshot));
            var documents = new List<DocumentRecord>();
            ConvertResult? last = null;
            foreach (var group in take.Where(e => e.Job is not null).GroupBy(e => e.Job!.JobId))
            {
                if (token.IsCancellationRequested)
                {
                    break;
                }

                var ids = group.Select(e => e.Document!.DocId).ToHashSet(StringComparer.Ordinal);
                last = await service.ResumeAsync(
                    new ResumeRequest
                    {
                        OutputFolder = snapshot.Output.Folder,
                        JobId = group.Key,
                        Mode = ResumeMode.Files,
                        DocumentIds = ids,
                        Step2 = snapshot.Steps.Step2,
                        Step3 = snapshot.Steps.Step3,
                        VlmSeparate = snapshot.Steps.VlmSeparate,
                        Step1Tables = snapshot.Steps.Step1Tables,
                        PageImage = snapshot.Steps.PageImage,
                        DropRepeatedTables = snapshot.Steps.DropRepeatedTables,
                        Step3Mode = snapshot.Steps.Step3Mode,
                        StructureNote = snapshot.Output.StructureNote,
                        Chunks = snapshot.Output.Chunks,
                        ChunkTokenBudget = snapshot.Output.ChunkTokenBudget,
                        MathStyle = snapshot.Output.MathStyle,
                        ExcelPerSheet = snapshot.Output.ExcelPerSheet,
                        TableStyle = snapshot.Output.TableStyle,
                        Connection = options.Connection,
                        PromptNames = options.PromptNames,
                    },
                    token);
                documents.AddRange(last.Documents.Where(d => ids.Contains(d.DocId)));
                if (token.IsCancellationRequested || last.Job.StopReason is not null)
                {
                    return new ConvertResult(last.Job, documents); // the jobs not started yet and the new files stay as they were
                }
            }

            var fresh = take.Where(e => e.State == FileState.NotConverted).Select(e => e.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (fresh.Count > 0 && !token.IsCancellationRequested)
            {
                var found = InputEnumerator.Enumerate(snapshot.Input.Paths, snapshot.Input.Types,
                    snapshot.Input.Recurse, snapshot.Output.FolderLayout);
                last = await service.RunAsync(
                    new ConvertRequest
                    {
                        Inputs = [.. found.Inputs.Where(i => fresh.Contains(Path.GetFullPath(i.Path)))],
                        GivenInputs = snapshot.Input.Paths,
                        InputFolder = found.InputFolder,
                        OutputFolder = snapshot.Output.Folder,
                        Options = options,
                    },
                    token);
                documents.AddRange(last.Documents);
            }

            return last is null ? throw new OperationCanceledException(token) : new ConvertResult(last.Job, documents);
        }, fill: false, readsStep3: reads3);

        // The inputs whose files were converted for the first time remember this output folder, when they had none (FR-156).
        var newInputs = InputPaths.Where(i => notConverted.Any(p => IsSameOrUnder(p, i))).ToList();
        RememberOutputs(onlyNew: true, only: newInputs);

        // The list shows the state of each file after the run (FR-157), with the summary of the run before it.
        await RefreshPreviousAsync(showFiles: true, appendToStatus: true);
    }

    /// <summary>
    /// The files of the inputs whose last record another process converts now (FR-157): no action takes them, so that two runs do not write
    /// the same folder. Looked for again just before the run.
    /// </summary>
    private static HashSet<string> RunElsewhere(AppSettings snapshot) =>
        [.. FileStates.Find(snapshot.Output.Folder, snapshot.Input.Paths, snapshot.Input.Types, snapshot.Input.Recurse,
            snapshot.Output.FolderLayout, snapshot.Steps.Step2, snapshot.Steps.Step3)
            .Where(e => e.State == FileState.RunningElsewhere)
            .Select(e => e.Path)];

    private static bool IsSameOrUnder(string path, string root)
    {
        var full = HistorySettings.Normalize(root);
        return string.Equals(HistorySettings.Normalize(path), full, StringComparison.OrdinalIgnoreCase)
            || HistorySettings.Normalize(path).StartsWith(full + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Step selection affects the resume plan, not which files exist. Keep the selection and the preview when possible.
    /// </summary>
    private void RefreshEntriesForSteps()
    {
        if (IsRunning || _entries.Count == 0)
        {
            return;
        }

        var next = _entries.Select(e => e.WithSteps(Step2, Step3)).ToList();
        if (Files.Count != next.Count || Files.Where((row, index) => row.Entry != _entries[index]).Any())
        {
            // The rows left by a conversion show live progress instead of the last scan.
            ShowEntries(next, false, [], false);
        }
        else if (!next.SequenceEqual(_entries))
        {
            for (var i = 0; i < next.Count; i++)
            {
                if (next[i] != _entries[i])
                {
                    Files[i].UpdateSteps(next[i]);
                }
            }

            ShowEntryCounts(next, false, [], false);
        }

        _entries = next;
        UpdateRunCommands();
    }

    private Task InterruptAsync()
    {
        SetStatus(() => UiText.Get("Status_Interrupting"));
        _cancellation?.Cancel();
        return Task.CompletedTask;
    }

    /// <param name="fill">The list is filled with the files of the run when it is planned; without it the rows of the list are updated
    /// (FR-157).</param>
    /// <param name="readsStep3">
    /// Whether the run reads pages with the VLM, when it is known better than by Step3 on the screen ("Resume" per file, FR-157): a run
    /// that
    /// reads none does not need a connection, though Step3 is on (its files have it done).
    /// </param>
    private async Task RunAsync(Func<ConvertService, AppSettings, CancellationToken, Task<ConvertResult>> run,
        Action<string>? afterPlanned = null, bool fill = true, bool? readsStep3 = null)
    {
        _store.KeepConditions();
        // The run uses a copy, so a change on the screen during the run does not change a run in progress.
        var snapshot = JsonDefaults.Deserialize<AppSettings>(JsonDefaults.Serialize(_store.Current))!;
        if (readsStep3 == false)
        {
            snapshot.Steps.Step3 = false; // nothing is read with the VLM: no connection is needed, and no step is added
        }

        if (!CanRun(snapshot, out var vlm))
        {
            return;
        }

        var engine = EngineFactory.Create(snapshot.Engine);
        var service = new ConvertService(engine, vlm: vlm, extractors: snapshot.Extractors);
        using var feed = new FileStatusFeed();
        feed.Updated += rows => _dispatcher.BeginInvoke(() => Apply(rows));
        service.Planned += documents =>
        {
            if (fill)
            {
                _dispatcher.Invoke(() => Fill(documents));
            }

            afterPlanned?.Invoke(snapshot.Output.Folder);
        };
        service.DocumentChanged += feed.Post;

        _cancellation = new CancellationTokenSource();
        _runFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _scanVersion++; // a search for the earlier run that is still going is out of date
        IsRunning = true;
        SetStatus(() => UiText.Get("Status_Running"));
        string? stoppedMessage = null;
        Guid? ranJob = null;
        try
        {
            var result = await Task.Run(() => run(service, snapshot, _cancellation.Token));
            ranJob = result.Job.JobId;
            feed.Flush();
            SetStatus(() => Summary(result));
            if (result.WasInterrupted && result.Job.StopReason is { } stopReason)
            {
                stoppedMessage = stopReason;
            }
        }
        catch (JobNotFoundException ex)
        {
            SetStatus(() => UiText.Get("Status_NothingToResume", ex.Message));
        }
        catch (ConvertStartException ex)
        {
            SetStatus(() => ex.Message);
            if (ex.Item == ConvertStartException.EngineItem)
            {
                OpenCondition("engine");
            }
            else if (snapshot.Steps.Step3)
            {
                stoppedMessage = ex.Message; // the check of the VLM connection (or the missing connection) is the reason
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetStatus(() => UiText.Get("Status_CouldNotStart", ex.Message));
        }
        finally
        {
            // Closing Office can take seconds (and much longer when it is stuck): not on the thread of the screen, so that the window
            // answers.
            await Task.Run(() =>
            {
                (engine as IDisposable)?.Dispose();
                vlm?.Dispose();
            }).ConfigureAwait(true);
            _cancellation.Dispose();
            _cancellation = null;
            IsRunning = false;
            _runFinished?.TrySetResult();
        }

        if (stoppedMessage is not null)
        {
            ShowStopped?.Invoke(stoppedMessage);
        }

        // What can be resumed has changed with this run (when it did not start, nothing has changed).
        if (ranJob is { } jobId)
        {
            await RefreshPreviousAsync(showFiles: false, jobId: jobId);
        }
    }

    /// <summary>
    /// Whether the run can start with these settings: when it cannot, the status says why (and the conditions open at the item, or a dialog
    /// tells the reason). <paramref name="vlm"/> is the VLM connection, made when one is chosen: step 3 may be on, or an earlier run may
    /// have used it.
    /// </summary>
    private bool CanRun(AppSettings snapshot, out VlmSetup? vlm)
    {
        vlm = null;
        var errors = snapshot.ValidateForRun();
        if (errors.Count > 0)
        {
            SetStatus(() => UiText.Get("Status_CheckSettings", string.Join(" / ", errors)));
            if (snapshot.Input.Types.Count == 0)
            {
                OpenCondition("types");
            }
            else if (snapshot.Images.Dpi is < SettingsLimits.MinDpi or > SettingsLimits.MaxDpi)
            {
                OpenCondition("dpi");
            }

            return false;
        }

        if (!string.IsNullOrWhiteSpace(snapshot.Vlm.Selected))
        {
            var (setup, setupError) = VlmSetupFactory.Create(snapshot);
            if (setup is null && snapshot.Steps.Step3)
            {
                var notReady = setupError ?? UiText.Get("Status_VlmNotReady");
                SetStatus(() => notReady);
                ShowStopped?.Invoke(notReady);
                return false;
            }

            vlm = setup;
        }

        return true;
    }

    private bool CanStart() =>
        !IsRunning
        && InputPaths.Count > 0
        && !string.IsNullOrWhiteSpace(_store.Current.Output.Folder)
        && _store.Current.Input.Types.Count > 0;

    private void UpdateRunCommands()
    {
        RefreshFilesCommand.RaiseCanExecuteChanged();
        RaiseEditState();
        StartCommand.RaiseCanExecuteChanged();
        StartChangedCommand.RaiseCanExecuteChanged();
        RedoAllCommand.RaiseCanExecuteChanged();
        ResumeCommand.RaiseCanExecuteChanged();
        RereadCommand.RaiseCanExecuteChanged();
        Raise(nameof(CanReread));
        RaiseRunTexts();
    }
}
