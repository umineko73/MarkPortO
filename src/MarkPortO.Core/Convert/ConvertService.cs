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

using MarkPortO.Core.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MarkPortO.Core.Engines;
using MarkPortO.Core.Extraction;
using MarkPortO.Core.Jobs;
using MarkPortO.Core.Settings;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Ooxml;
using MarkPortO.Core.Pipeline;
using MarkPortO.Core.Vlm;

namespace MarkPortO.Core.Convert;

/// <summary>
/// Runs a conversion: plans the job and the output folders, runs the steps as a pipeline, and keeps the state
/// that lets an interrupted run be resumed. The screen and the command line both call this class (constitution II).
/// </summary>
public sealed class ConvertService
{
    private readonly IDocumentEngine _engine;
    private readonly ILogger _logger;
    private readonly TimeSpan _engineTimeout;
    private readonly VlmSetup? _vlm;
    private readonly IReadOnlyList<ExtractorProfile> _extractors;

    /// <param name="vlm">The VLM connection, needed when step 3 is on. It is not disposed by this class.</param>
    /// <param name="extractors">The external commands that can write Markdown (FR-110).</param>
    public ConvertService(IDocumentEngine engine, ILogger? logger = null, TimeSpan? engineTimeout = null,
        VlmSetup? vlm = null, IReadOnlyList<ExtractorProfile>? extractors = null)
    {
        _vlm = vlm;
        _extractors = extractors ?? [];
        _engine = engine;
        _logger = logger ?? NullLogger.Instance;
        _engineTimeout = engineTimeout ?? PdfExportRequest.DefaultTimeout;
    }

    /// <summary>Raised from worker threads whenever a document changes (a step starts, ends, or fails).</summary>
    public event Action<DocumentRecord>? DocumentChanged;

    /// <summary>Raised on a resume for each document that is not run again (finished, or failed and not retried).</summary>
    public event Action<DocumentRecord>? DocumentSkipped;

    /// <summary>
    /// Raised once, before the steps start, with every document of the run in its starting state. A screen uses it
    /// to fill the file list, so files that have not started yet are shown as waiting.
    /// </summary>
    public event Action<IReadOnlyList<DocumentRecord>>? Planned;

    /// <summary>Converts the documents of the request.</summary>
    /// <exception cref="ConvertStartException">The run cannot start; nothing has been written.</exception>
    public async Task<ConvertResult> RunAsync(ConvertRequest request, CancellationToken cancellationToken = default)
    {
        CheckCanStart(request);
        await PreflightAsync(request.Options.Step3, cancellationToken).ConfigureAwait(false);

        var store = new StateStore(request.OutputFolder);
        var (job, documents) = Plan(request, store);
        using var jobLock = store.TryAcquireLock(job.JobId)
            ?? throw new ConvertStartException(Loc.T("This job is already running in another process."));
        store.SaveJob(job);
        foreach (var document in documents)
        {
            store.SaveDocument(job.JobId, document);
        }

        Planned?.Invoke(documents);

        // Documents that already failed (for example the file was not found) are not run.
        var toRun = documents.Where(d => !d.IsDone() && !d.IsFailed()).ToList();
        return await ExecuteAsync(job, documents, toRun, store, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Resumes an interrupted job, or retries its failed files (FR-015). Finished files and pages are not done again;
    /// a file whose input changed starts over. The output goes to the same folders as before.
    /// </summary>
    /// <exception cref="ConvertStartException">There is no job to resume, or the engine cannot be used.</exception>
    public async Task<ConvertResult> ResumeAsync(ResumeRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.OutputFolder) || !Directory.Exists(request.OutputFolder))
        {
            throw new JobNotFoundException(Loc.T("The output folder was not found: {0}", request.OutputFolder));
        }

        var store = new StateStore(request.OutputFolder);
        var retry = request.Mode == ResumeMode.RetryFailed;
        var reread = request.Mode == ResumeMode.Reread;
        // FR-157: the chosen documents of a job, whatever its state (a finished job too: a step is added, failed pages are read again).
        var files = request.Mode == ResumeMode.Files;
        JobState job;
        if ((reread || files) && request.JobId is null)
        {
            throw new JobNotFoundException(Loc.T("There is no job to read again in {0}.", request.OutputFolder));
        }

        if (request.JobId is { } id)
        {
            job = store.LoadJob(id) ?? throw new JobNotFoundException(Loc.T("The job {0} was not found in {1}.", id, request.OutputFolder));
            if (!reread && !files && !store.IsResumable(job, includeFinishedWithErrors: retry, includeAbandoned: true))
            {
                throw new JobNotFoundException(
                    retry
                    ? Loc.T("The job {0} cannot be resumed (it is running, or finished without failures).", id)
                    : Loc.T("The job {0} cannot be resumed (it is running, or finished).", id));
            }
        }
        else
        {
            job = store.FindResumableJobs(request.GivenInputs, includeFinishedWithErrors: retry).FirstOrDefault()
                ?? throw new JobNotFoundException(Loc.T("There is no job to resume in {0}.", request.OutputFolder));
        }

        using var jobLock = store.TryAcquireLock(job.JobId)
            ?? throw new ConvertStartException(Loc.T("This job is already running in another process."));
        // Another process may have finished after the initial search. Read the state again under the lock.
        job = store.LoadJob(job.JobId) ?? throw new JobNotFoundException(Loc.T("The job {0} was not found in {1}.",
            job.JobId, request.OutputFolder));
        if (!reread
            && !files
            && job.Status is not (JobStatus.Interrupted or JobStatus.Running)
            && !(retry && job.Status == JobStatus.CompletedWithErrors)
            && !(request.JobId is not null && job.Status == JobStatus.Abandoned))
        {
            throw new JobNotFoundException(Loc.T("The job {0} cannot be resumed (it is running, or finished).", job.JobId));
        }

        var documents = new List<DocumentRecord>();
        foreach (var docId in job.Documents)
        {
            documents.Add(store.LoadDocument(job.JobId, docId)
                ?? throw new ConvertStartException(Loc.T("The saved state of {0} is missing; the job cannot be resumed.", docId)));
        }

        // The output folder may have been moved with its ".markporto": the documents are written where they are now.
        job.OutputRoot = Jobs.PastOutputs.OutputRootInRoot(store.OutRoot, job, documents);
        foreach (var document in documents)
        {
            document.OutputFolder = Jobs.PastOutputs.WriteFolderInRoot(store.OutRoot, document);
        }

        CheckExtractors(job.Options.Extractors);
        var availability = reread || documents.All(d => d.Kind == DocumentKind.Pdf) ? EngineAvailability.Available
            : _engine.CheckAvailability();
        if (!availability.IsAvailable)
        {
            throw new ConvertStartException(availability.Reason
                ?? Loc.T("The conversion engine is not available.")) { Item = ConvertStartException.EngineItem };
        }

        if (files)
        {
            return await ResumeFilesAsync(request, store, job, documents, cancellationToken).ConfigureAwait(false);
        }

        // The step selection may differ from the earlier run; the other options stay as they were.
        var step2Before = job.Options.Step2;
        var step3Before = job.Options.Step3;
        var separateBefore = job.Options.VlmSeparate;
        var tablesBefore = job.Options.Step1Tables;
        var pageImageBefore = job.Options.PageImage;
        var repeatedBefore = job.Options.DropRepeatedTables;
        var noteBefore = job.Options.StructureNote;
        var chunksBefore = job.Options.Chunks;
        var budgetBefore = job.Options.ChunkTokenBudget;
        var perSheetBefore = job.Options.ExcelPerSheet;
        var tableStyleBefore = job.Options.TableStyle;
        var mathStyleBefore = job.Options.MathStyle;
        job.Options.Step2 = request.Step2 ?? job.Options.Step2;
        job.Options.Step3 = reread || (request.Step3 ?? job.Options.Step3);
        if (reread && request.PromptNames is { } promptNames)
        {
            job.Options.PromptNames = promptNames; // a re-reading uses the prompts that are chosen now (FR-139)
        }
        job.Options.VlmSeparate = request.VlmSeparate ?? job.Options.VlmSeparate;
        job.Options.Step1Tables = request.Step1Tables ?? job.Options.Step1Tables;
        job.Options.PageImage = request.PageImage ?? job.Options.PageImage;
        job.Options.DropRepeatedTables = request.DropRepeatedTables ?? job.Options.DropRepeatedTables;
        job.Options.Step3Mode = request.Step3Mode ?? job.Options.Step3Mode;
        job.Options.StructureNote = request.StructureNote ?? job.Options.StructureNote;
        job.Options.Chunks = request.Chunks ?? job.Options.Chunks;
        job.Options.ChunkTokenBudget = request.ChunkTokenBudget ?? job.Options.ChunkTokenBudget;
        job.Options.ExcelPerSheet = request.ExcelPerSheet ?? job.Options.ExcelPerSheet;
        job.Options.TableStyle = request.TableStyle ?? job.Options.TableStyle;
        job.Options.MathStyle = request.MathStyle ?? job.Options.MathStyle;
        foreach (var document in documents)
        {
            document.VlmSeparate = job.Options.VlmSeparate;
            document.Step1Tables = job.Options.Step1Tables;
            document.PageImage = job.Options.PageImage;
            document.DropRepeatedTables = job.Options.DropRepeatedTables;
            document.Step3Mode = job.Options.Step3Mode;
            document.StructureNote = job.Options.StructureNote;
            document.Chunks = job.Options.Chunks;
            document.ChunkTokenBudget = job.Options.ChunkTokenBudget;
            document.ExcelPerSheet = job.Options.ExcelPerSheet;
            document.TableStyle = job.Options.TableStyle;
            document.MathStyle = job.Options.MathStyle;
        }

        job.Options.Connection = request.Connection ?? job.Options.Connection;

        // Step 3 needs a working VLM connection; it is checked before any step starts, also on a resume (FR-019c).
        await PreflightAsync(job.Options.Step3, cancellationToken).ConfigureAwait(false);

        var decisions = ResumePlanner.Plan(documents, request.Mode, job.Options.Step2, job.Options.Step3);
        if (reread && decisions.All(d => d.Action != ResumeAction.Run))
        {
            throw new ConvertStartException(Loc.T("No page is marked to be read again."));
        }
        Planned?.Invoke(documents);
        var toRun = new List<DocumentRecord>();
        foreach (var decision in decisions)
        {
            store.SaveDocument(job.JobId, decision.Document);
            if (decision.Action is ResumeAction.Run or ResumeAction.Restart)
            {
                toRun.Add(decision.Document);
            }
            else
            {
                DocumentSkipped?.Invoke(decision.Document);
            }
        }

        // A step switched off or on changes the Markdown of finished files (image references, VLM results).
        if (step2Before != job.Options.Step2
            || step3Before != job.Options.Step3
            || separateBefore != job.Options.VlmSeparate
            || tablesBefore != job.Options.Step1Tables
            || pageImageBefore != job.Options.PageImage
            || repeatedBefore != job.Options.DropRepeatedTables
            || noteBefore != job.Options.StructureNote
            || chunksBefore != job.Options.Chunks
            || budgetBefore != job.Options.ChunkTokenBudget
            || perSheetBefore != job.Options.ExcelPerSheet
            || tableStyleBefore != job.Options.TableStyle
            || mathStyleBefore != job.Options.MathStyle)
        {
            foreach (var document in documents.Where(d => d.Step1 == StepStatus.Done && !toRun.Contains(d)))
            {
                Markdown.MarkdownRenderer.Write(document);
                Markdown.ConversionRecord.Write(job, document); // its conditions changed (FR-155)
                store.SaveDocument(job.JobId, document); // the warnings of writing (FR-200) are kept
            }
        }

        return await ExecuteAsync(job, documents, toRun, store, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// <see cref="ResumeMode.Files"/> (FR-157): only the chosen documents go on, each with its own conditions; the options of the job
    /// stay as they were, so that its other documents are not changed. The conditions of writing (sheets, VLM file, tables, chunks, the
    /// note) are those of the request (the screen) for the chosen documents, as their Markdown is written again. A step is added when it
    /// is on in the request; for the run, the job has the steps that its chosen documents need, and its own selection again afterwards.
    /// </summary>
    private async Task<ConvertResult> ResumeFilesAsync(
        ResumeRequest request,
        StateStore store,
        JobState job,
        IReadOnlyList<DocumentRecord> documents,
        CancellationToken cancellationToken)
    {
        var chosen = request.DocumentIds ?? [];
        foreach (var document in documents.Where(d => chosen.Contains(d.DocId)))
        {
            document.VlmSeparate = request.VlmSeparate ?? document.VlmSeparate;
            document.Step1Tables = request.Step1Tables ?? document.Step1Tables;
            document.PageImage = request.PageImage ?? document.PageImage;
            document.DropRepeatedTables = request.DropRepeatedTables ?? document.DropRepeatedTables;
            document.StructureNote = request.StructureNote ?? document.StructureNote;
            document.Chunks = request.Chunks ?? document.Chunks;
            document.ChunkTokenBudget = request.ChunkTokenBudget ?? document.ChunkTokenBudget;
            document.ExcelPerSheet = request.ExcelPerSheet ?? document.ExcelPerSheet;
            document.TableStyle = request.TableStyle ?? document.TableStyle;
            document.MathStyle = request.MathStyle ?? document.MathStyle;
            if (request.Step3 == true && document.Step3 == StepStatus.NotApplicable)
            {
                document.Step3Mode = request.Step3Mode ?? document.Step3Mode; // the step added takes the way of the screen
            }
        }

        // Step3 is added to a chosen document that was converted without it (before the planner turns it on).
        var adds3 = request.Step3 == true && documents.Any(d => chosen.Contains(d.DocId) && d.Step3 == StepStatus.NotApplicable);

        // Whether Step3 reads a page, known before the plan: the plan discards the output of a changed file, which must stay when the
        // VLM cannot be used (the check of the connection comes first). A resume that reads nothing with the VLM does not need it.
        var reads3 = documents.Where(d => chosen.Contains(d.DocId)).Any(d =>
            (request.Step3 == true || d.Step3 != StepStatus.NotApplicable)
            && File.Exists(d.SourcePath)
            && (StateStore.HasChanged(d.Fingerprint, d.SourcePath)
                || d.Step3 != StepStatus.Done
                || d.Pages.Any(p => p.Step3 == PageStep3Status.Failed)));
        await PreflightAsync(reads3, cancellationToken).ConfigureAwait(false);

        var decisions = ResumePlanner.Plan(documents, ResumeMode.Files, request.Step2 ?? false, request.Step3 ?? false, chosen);
        var toRun = decisions.Where(d => d.Action is ResumeAction.Run or ResumeAction.Restart).Select(d => d.Document).ToList();
        var step2Before = job.Options.Step2;
        var step3Before = job.Options.Step3;
        var connectionBefore = job.Options.Connection;
        var promptsBefore = job.Options.PromptNames;
        job.Options.Step2 = step2Before || toRun.Any(d => d.Step2 != StepStatus.NotApplicable);
        job.Options.Step3 = reads3; // the steps of this run: what its documents need
        if (adds3)
        {
            // A step that is added reads with the connection and the prompts of the screen (FR-157); going on uses those recorded (FR-139).
            job.Options.Connection = request.Connection ?? job.Options.Connection;
            job.Options.PromptNames = request.PromptNames ?? job.Options.PromptNames;
        }

        Planned?.Invoke([.. toRun]);
        foreach (var decision in decisions.Where(d => chosen.Contains(d.Document.DocId)))
        {
            store.SaveDocument(job.JobId, decision.Document);
            if (decision.Action is not (ResumeAction.Run or ResumeAction.Restart))
            {
                DocumentSkipped?.Invoke(decision.Document);
            }
        }

        try
        {
            return await ExecuteAsync(job, documents, toRun, store, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // The job keeps its own selection: the steps added belong to the chosen documents (their records), not to the others.
            job.Options.Step2 = step2Before;
            job.Options.Step3 = step3Before;
            job.Options.Connection = connectionBefore;
            job.Options.PromptNames = promptsBefore;
            store.SaveJob(job, touch: false);
        }
    }

    /// <summary>Runs the steps for planned documents (the common part of a new run and of a resumed run).</summary>
    private async Task<ConvertResult> ExecuteAsync(
        JobState job,
        IReadOnlyList<DocumentRecord> documents,
        IReadOnlyList<DocumentRecord> toRun,
        StateStore store,
        CancellationToken cancellationToken)
    {
        // The limits count over the whole job, also over a resume (FR-057).
        var governor = new Step3Governor(_vlm?.MaxPages, _vlm?.MaxCostUsd, job.Step3Totals.Pages, job.Step3Totals.CostUsd);
        if (job.Options.Step3 && _vlm is { } used)
        {
            job.Step3Connection = DescribeConnection(used);
        }

        job.StopReason = null;
        var context = new JobContext(job, store, _engine, _logger, _engineTimeout)
        {
            // Every saved change of a document is reported, so a screen or a log can follow each step.
            Changed = document => DocumentChanged?.Invoke(document),
            Vlm = _vlm?.Reader,
            VlmIdentity = _vlm?.Identity,
            Prompts = _vlm?.Prompts,
            MaxLinesPerRead = _vlm?.MaxLinesPerRead ?? 0,
            MaxImageSide = _vlm?.MaxImageSide ?? 0,
            Governor = governor,
            Step3Parallel = _vlm?.Parallel ?? 1,
            Extractors = _extractors,
        };
        var works = toRun.Select(d => new DocumentWork(d, context)).ToList();

        var host = new PipelineHost<DocumentWork>(BuildSteps(job.Options.Step3));
        host.EventRaised += e => DocumentChanged?.Invoke(e.Item.Document);

        job.Status = JobStatus.Running;
        store.SaveJob(job);
        await host.RunAsync(works, cancellationToken).ConfigureAwait(false);

        job.Status = Finish(documents, toRun, cancellationToken.IsCancellationRequested || governor.Stop != Step3Stop.None);
        job.StopReason = job.Status == JobStatus.Interrupted && !cancellationToken.IsCancellationRequested ? governor.Reason : null;
        store.SaveJob(job);
        return new ConvertResult(job, documents);
    }

    /// <summary>What the job records about the connection of Step 3 (FR-055): not the key, not the path of the command.</summary>
    private static Step3ConnectionInfo? DescribeConnection(VlmSetup vlm) =>
        vlm.Connection is { } c
            ? new Step3ConnectionInfo(c.Kind.ToString().ToLowerInvariant(), c.Command?.ToString().ToLowerInvariant(),
                vlm.CommandVersion, string.IsNullOrWhiteSpace(c.Model) ? null : c.Model)
            : null;

    /// <summary>The extractors that are chosen must be there, be complete, have a program that is found, and have the consent when they
    /// send documents outside (FR-110, FR-111).</summary>
    private void CheckExtractors(ExtractorChoice choice)
    {
        foreach (var kind in new[] { DocumentKind.Docx, DocumentKind.Xlsx, DocumentKind.Pptx, DocumentKind.Pdf })
        {
            var name = choice.For(kind);
            if (name.Length == 0)
            {
                continue;
            }

            var profile = _extractors.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? throw new ConvertStartException(Loc.T("The extractor '{0}' is not in the settings.",
                    name)) { Item = ConvertStartException.ExtractorItem };
            var problem = ExtractorRunner.Validate(profile)
                ?? (ExtractorRunner.FindProgram(profile.Command) is null
                    ? Loc.T("The command '{0}' of the extractor '{1}' was not found.", profile.Command, profile.Name) : null)
                ?? (ExternalConsent.StateOf(profile) is ConsentState.Missing or ConsentState.Outdated
                    ? Loc.T(
                        "The extractor '{0}' sends documents outside; it needs your consent first (markporto-cli consent {0}).",
                        profile.Name)
                    : null);
            if (problem is not null)
            {
                throw new ConvertStartException(problem) { Item = ConvertStartException.ExtractorItem };
            }
        }
    }

    private IReadOnlyList<IPipelineStep<DocumentWork>> BuildSteps(bool step3)
    {
        var parallel = _engine is LibreOfficeEngine libre ? libre.MaxParallel : 1;
        var steps = new List<IPipelineStep<DocumentWork>>
        {
            new Step1Worker { Concurrency = parallel },
            new Step2Worker(),
        };
        if (step3)
        {
            steps.Add(new Step3Worker());
        }

        return steps;
    }

    /// <summary>
    /// The check that runs before step 1 when step 3 is on: the VLM connection must work. If it does not, nothing
    /// is started and nothing is written (FR-019c). The image check is not run here; the user runs it.
    /// </summary>
    private async Task PreflightAsync(bool step3, CancellationToken cancellationToken)
    {
        if (!step3)
        {
            return;
        }

        if (_vlm is null)
        {
            throw new ConvertStartException(Loc.T("Step3 is on, but no VLM connection is set up."));
        }

        CheckResult result;
        try
        {
            result = await _vlm.Preflight(cancellationToken).ConfigureAwait(false);
        }
        catch (VlmException ex)
        {
            result = new CheckResult(false, ex.Message);
        }

        if (!result.Ok)
        {
            throw new ConvertStartException(Loc.T("The VLM connection check failed, so the conversion was not started. {0}",
                result.Message));
        }
    }

    private static JobStatus Finish(IReadOnlyList<DocumentRecord> documents, IReadOnlyList<DocumentRecord> ran, bool cancelled)
    {
        var unfinished = documents.Any(d => !d.IsDone() && !d.IsFailed());
        if (cancelled && unfinished)
        {
            return JobStatus.Interrupted;
        }

        // A file that this run left alone and that is not finished (a re-reading runs only the marked files) keeps the job interrupted,
        // so "Resume" can still finish it. Otherwise the job would look completed while a step of the file is still waiting.
        if (documents.Any(d => !ran.Contains(d) && !d.IsDone() && !d.IsFailed()))
        {
            return JobStatus.Interrupted;
        }

        return documents.Any(d => d.IsFailed() || d.HasFailedPages()) ? JobStatus.CompletedWithErrors : JobStatus.Completed;
    }

    private void CheckCanStart(ConvertRequest request)
    {
        CheckExtractors(request.Options.Extractors);
        if (request.Inputs.Count == 0)
        {
            throw new ConvertStartException(Loc.T("There are no documents to convert."));
        }

        if (string.IsNullOrWhiteSpace(request.OutputFolder))
        {
            throw new ConvertStartException(Loc.T("Choose an output folder."));
        }

        if (!string.IsNullOrWhiteSpace(request.Options.Pages))
        {
            // The page range is for one file (FR-097).
            if (request.Inputs.Count != 1 || request.InputFolder is not null)
            {
                throw new ConvertStartException(Loc.T("A page range can be used only when one file is converted."));
            }

            try
            {
                PageRange.Parse(request.Options.Pages);
            }
            catch (FormatException ex)
            {
                throw new ConvertStartException(ex.Message);
            }
        }

        foreach (var input in request.Inputs)
        {
            if (OoxmlPackage.KindOf(input.Path) is null)
            {
                throw new ConvertStartException(Loc.T("'{0}' is not a .docx, .xlsx, .pptx or .pdf file.", input.Path));
            }
        }

        // A PDF is read as it is: no Office or LibreOffice is needed for a run that has only PDF files.
        var availability = request.Inputs.All(i => OoxmlPackage.KindOf(i.Path) == DocumentKind.Pdf)
            ? EngineAvailability.Available : _engine.CheckAvailability();
        if (!availability.IsAvailable)
        {
            throw new ConvertStartException(availability.Reason
                ?? Loc.T("The conversion engine is not available.")) { Item = ConvertStartException.EngineItem };
        }
    }

    /// <summary>
    /// Decides the job: the output folders (with " (2)" where a name is taken) and the starting state of every document.
    /// Names are decided once, here, and saved, so a resumed run writes to the same places.
    /// </summary>
    public static (JobState Job, List<DocumentRecord> Documents) Plan(ConvertRequest request, StateStore store)
    {
        var outRoot = Path.GetFullPath(request.OutputFolder);
        Directory.CreateDirectory(outRoot);

        var allocator = new OutputNamer.Allocator();
        var outputRoot = request.InputFolder is { } inputFolder
            ? request.OutputRootFolder is { } earlierRoot && Directory.Exists(earlierRoot)
                ? Path.GetFullPath(earlierRoot)
                : allocator.Allocate(outRoot, ConvertRequest.FolderName(inputFolder))
            : outRoot;

        var options = request.Options;
        var documents = new List<DocumentRecord>();
        var ordered = request.Inputs
            .OrderBy(i => i.RelativeDirectory, StringComparer.Ordinal)
            .ThenBy(i => i.Path, StringComparer.Ordinal)
            .ToList();

        for (var i = 0; i < ordered.Count; i++)
        {
            var input = ordered[i];
            var parent = input.RelativeDirectory.Length == 0
                ? outputRoot
                : Path.Combine([outputRoot, .. input.RelativeDirectory.Split(['\\', '/'],
                    StringSplitOptions.RemoveEmptyEntries).Select(OutputNamer.Sanitize)]);

            // A document converted again goes to the folder of its earlier conversion (FR-126, FR-127).
            PreviousOutput? previous = null;
            request.Previous?.TryGetValue(Path.GetFullPath(input.Path), out previous);

            var record = new DocumentRecord
            {
                DocId = $"d{i + 1:0000}",
                SourcePath = Path.GetFullPath(input.Path),
                MarkdownLanguage = options.MarkdownLanguage,
                DisplayName = previous?.DisplayName is { Length: > 0 } earlierName
                    ? earlierName
                    : input.RelativeDirectory.Length == 0
                        ? Path.GetFileName(input.Path)
                        : Path.Combine(input.RelativeDirectory.Replace('/', '\\'), Path.GetFileName(input.Path)),
                Kind = OoxmlPackage.KindOf(input.Path)!.Value,
                OutputFolder = previous is not null
                    ? Path.GetFullPath(previous.OutputFolder)
                    : allocator.Allocate(parent, Path.GetFileNameWithoutExtension(input.Path)),
                Step2 = options.Step2 ? StepStatus.Pending : StepStatus.NotApplicable,
                Step3 = options.Step3 ? StepStatus.Pending : StepStatus.NotApplicable,
                VlmSeparate = options.VlmSeparate,
                Step1Tables = options.Step1Tables,
                PageImage = options.PageImage,
                DropRepeatedTables = options.DropRepeatedTables,
                Step3Mode = options.Step3Mode,
                StructureNote = options.StructureNote,
                Chunks = options.Chunks,
                ChunkTokenBudget = options.ChunkTokenBudget,
                ExcelPerSheet = options.ExcelPerSheet,
                TableStyle = options.TableStyle,
                MathStyle = options.MathStyle,
                Preset = options.Preset,
            };

            record.OutputFolderRel = Path.GetRelativePath(outRoot, record.OutputFolder);
            if (previous is not null)
            {
                // The files of the sheets of the earlier conversion go with its other output (FR-153).
                record.SheetFiles = previous.SheetFiles is { Count: > 0 } sheets ? [.. sheets] : null;
                ResumePlanner.DeleteOwnOutput(record); // the pages of the earlier result are not left beside the new ones
            }

            try
            {
                record.Fingerprint = StateStore.ComputeFingerprint(record.SourcePath);
            }
            catch (FileNotFoundException)
            {
                record.Step1 = StepStatus.Failed;
                record.Error = new DocumentError(1, Loc.T("The input file was not found."));
            }

            documents.Add(record);
        }

        SeparateSameDisplayNames(documents);

        var given = request.GivenInputs.Count > 0 ? request.GivenInputs : request.Inputs.Select(i => i.Path).ToList();
        var now = DateTime.UtcNow;
        var job = new JobState
        {
            JobId = Guid.NewGuid(),
            CreatedAt = now,
            UpdatedAt = now,
            Status = JobStatus.Running,
            Inputs = [.. StateStore.NormalizeInputs(given)],
            InputRoot = request.InputFolder is { } folder ? Path.GetFullPath(folder) : string.Empty,
            OutputRoot = outputRoot,
            Options = options,
            Documents = [.. documents.Select(d => d.DocId)],
        };

        return (job, documents);
    }

    /// <summary>
    /// Files that were named one by one (no folder part in the display name) and show the same text get the name of their
    /// parent folder in front, so the list tells them apart (FR-013a).
    /// </summary>
    private static void SeparateSameDisplayNames(List<DocumentRecord> documents)
    {
        foreach (var group in documents.GroupBy(d => d.DisplayName, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            foreach (var document in group.Where(d => !d.DisplayName.Contains('\\') && !d.DisplayName.Contains('/')))
            {
                var parent = Path.GetFileName(Path.GetDirectoryName(document.SourcePath)?.TrimEnd('\\', '/'));
                if (!string.IsNullOrEmpty(parent))
                {
                    document.DisplayName = Path.Combine(parent, document.DisplayName);
                }
            }
        }
    }
}
