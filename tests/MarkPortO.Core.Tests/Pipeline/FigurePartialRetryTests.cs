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

using System.Drawing;
using System.Drawing.Imaging;
using Microsoft.Extensions.Logging.Abstractions;
using MarkPortO.Core.Engines;
using MarkPortO.Core.Jobs;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Markdown;
using MarkPortO.Core.Pipeline;
using MarkPortO.Core.Settings;
using MarkPortO.Core.Tests.Fixtures;
using MarkPortO.Core.Vlm;

namespace MarkPortO.Core.Tests.Pipeline;

/// <summary>FR-180..187: a picture that fails does not take the others of its page with it, and a retry sends only what failed.</summary>
public class FigurePartialRetryTests
{
    private const string FigurePrompt = "FIGURE-PROMPT {pagetext}";

    // The three pictures differ in width: the width tells the fake reader which one it is given (A 420, B 430, C 440).
    private static readonly string[] Files = ["pictures/a.png", "pictures/b.png", "pictures/c.png"];

    private sealed class ScriptedReader(Func<int, VlmResponse> read) : IVlmReader
    {
        public List<int> Widths { get; } = [];

        public Task<VlmResponse> ReadAsync(string prompt, byte[] png, CancellationToken cancellationToken)
        {
            using var bitmap = new Bitmap(new MemoryStream(png));
            Widths.Add(bitmap.Width);
            return Task.FromResult(read(bitmap.Width));
        }
    }

    private sealed class NoEngine : IDocumentEngine
    {
        public EngineKind Kind => EngineKind.LibreOffice;

        public EngineAvailability CheckAvailability() => throw new NotSupportedException();

        public Task ExportPdfAsync(PdfExportRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private static VlmResponse Ok(int width) => new("Reading of " + Name(width), new UsageInfo(10, 5, 15), CostUsd: 0.01);

    private static string Name(int width) => width switch { 420 => "A", 430 => "B", _ => "C" };

    private static VlmException Fail() => new("bad answer", kind: VlmFailureKind.BadOutput);

    private static void Save(string path, int width, int height)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var bitmap = new Bitmap(width, height);
        using var stream = File.Create(path);
        bitmap.Save(stream, ImageFormat.Png);
    }

    /// <summary>One run: a document of one page with the pictures A, B and C, and the context that reads them with a reader.</summary>
    private sealed class Run : IDisposable
    {
        private readonly TempDir _dir;

        public Run(IVlmReader reader, TempDir? dir = null, DocumentRecord? document = null, Step3Governor? governor = null, string model = "m1", string? identity = "conn1")
        {
            _dir = dir ?? new TempDir();
            var folder = _dir.Combine("out", "doc");
            var source = _dir.Combine("in", "a.docx");
            if (document is null)
            {
                // A document that is resumed has its files as they were (its input must not look changed).
                Save(Path.Combine(folder, "images", "page-001.png"), 100, 140);
                for (var i = 0; i < Files.Length; i++)
                {
                    Save(Path.Combine(folder, Files[i].Replace('/', Path.DirectorySeparatorChar)), 420 + (10 * i), 180);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(source)!);
                File.WriteAllText(source, "x");
            }

            Document = document ?? new DocumentRecord
            {
                DocId = "d0001",
                SourcePath = source,
                OutputFolder = folder,
                Kind = DocumentKind.Docx,
                MarkdownLanguage = "en",
                Fingerprint = StateStore.ComputeFingerprint(source),
                Step1 = StepStatus.Done,
                Step2 = StepStatus.Done,
                Step3 = StepStatus.Pending,
                Step3Mode = Step3Mode.Supplement,
                ExtractPictures = true,
                Pages = [new PageRecord { Index = 1, SourceLabel = "page 1", ImageFile = "images/page-001.png" }],
                Blocks = [.. Files.Select(f => new Block { Kind = BlockKind.Paragraph, Markdown = $"![x]({f})", PageIndex = 1 })],
            };
            Store = new StateStore(_dir.Combine("out"));
            Governor = governor ?? new Step3Governor();
            var job = new JobState { JobId = Guid.NewGuid(), Documents = [Document.DocId] };
            job.Step3Connection = new Step3ConnectionInfo("openai", null, null, model);
            Context = new JobContext(job, Store, new NoEngine(), NullLogger.Instance, TimeSpan.FromSeconds(1))
            {
                Vlm = reader,
                Prompts = new PromptSettings { Docx = "PAGE", Pdf = "PAGE", Figure = FigurePrompt },
                Governor = Governor,
                VlmIdentity = identity,
            };
        }

        public TempDir Dir => _dir;

        public DocumentRecord Document { get; }

        public StateStore Store { get; }

        public Step3Governor Governor { get; }

        public JobContext Context { get; }

        public PageRecord Page => Document.Pages[0];

        public Task ProcessAsync(CancellationToken cancellationToken = default) =>
            new Step3Worker().ProcessAsync(new DocumentWork(Document, Context), cancellationToken);

        /// <summary>The next run after this one, from the state as it was saved and loaded (a resume), with the planner of the resume.</summary>
        public Run Resume(IVlmReader reader, ResumeMode mode = ResumeMode.RetryFailed, string model = "m1", string? identity = "conn1")
        {
            Store.SaveDocument(Context.Job.JobId, Document);
            var loaded = Store.LoadDocument(Context.Job.JobId, Document.DocId)!;
            // A resume has a governor of its own, with the counts that the job saved (a stop does not last).
            var next = new Run(reader, _dir, loaded, new Step3Governor(pagesRead: Governor.PagesRead, costUsd: Governor.CostUsd), model, identity);
            var decision = Assert.Single(ResumePlanner.Plan([loaded], mode, true, true));
            Assert.Equal(ResumeAction.Run, decision.Action);
            return next;
        }

        public void Dispose() => _dir.Dispose();
    }

    [Fact]
    public async Task OneFailedPicture_KeepsTheOthers_AndTheirUsageAndCost()
    {
        var reader = new ScriptedReader(w => w == 430 ? throw Fail() : Ok(w));
        using var run = new Run(reader);

        await run.ProcessAsync();

        Assert.Equal([420, 430, 440], reader.Widths);
        Assert.Equal(PageStep3Status.Failed, run.Page.Step3); // not shown as a complete success
        Assert.Equal(PageReading.Pictures, run.Page.ReadAs);
        Assert.Equal(["Reading of A", "", "Reading of C"], run.Page.Figures!.Select(f => f.Text));
        var failed = Assert.Single(run.Page.Figures!, f => !f.IsRead);
        Assert.Equal(Files[1], failed.File); // told apart by its file, not by its place
        Assert.Contains(Files[1], run.Page.Error, StringComparison.Ordinal); // the reason names the picture
        Assert.Contains("bad answer", run.Page.Error, StringComparison.Ordinal);
        Assert.Equal(30, run.Page.Usage!.TotalTokens);
        Assert.Equal(0.02, run.Page.CostUsd!.Value, 6);
        Assert.Equal(0.02, run.Governor.CostUsd, 6); // the pictures that were read were paid for
        Assert.Equal(0, run.Governor.PagesRead);
        var warning = Assert.Single(run.Document.Warnings, w => w.Code == "VlmPageFailed");
        Assert.Contains(Files[1], warning.Message, StringComparison.Ordinal);
        Assert.Equal(30, run.Document.UsageTotal!.TotalTokens);
    }

    [Fact]
    public async Task WhatWasReadOfAPartlyFailedPage_IsInTheMarkdownAndInTheChunks_AndTheFailureIsNamed()
    {
        using var run = new Run(new ScriptedReader(w => w == 430 ? throw Fail() : Ok(w)));

        await run.ProcessAsync();

        var markdown = MarkdownRenderer.Render(run.Document);
        Assert.Contains("Reading of A", markdown, StringComparison.Ordinal);
        Assert.Contains("Reading of C", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("Reading of B", markdown, StringComparison.Ordinal);
        run.Document.Chunks = true;
        var chunks = string.Join('\n', ChunkBuilder.Build(run.Document).Select(c => c.Text));
        Assert.Contains("Reading of A", chunks, StringComparison.Ordinal);
        Assert.Contains("Reading of C", chunks, StringComparison.Ordinal);
        var issues = DocumentReview.Build(run.Document);
        var issue = Assert.Single(issues, i => i.Code == "VlmPageFailed");
        Assert.Contains(Files[1], issue.Message, StringComparison.Ordinal);
        Assert.Equal(1, issue.PageIndex);
    }

    [Fact]
    public async Task ARetry_SendsOnlyTheFailedPicture_AndKeepsTheRest_OnceInTheUsageAndTheCost()
    {
        var first = new ScriptedReader(w => w == 430 ? throw Fail() : Ok(w));
        using var run = new Run(first);
        await run.ProcessAsync();

        var second = new ScriptedReader(Ok);
        using var again = run.Resume(second);
        await again.ProcessAsync();

        Assert.Equal([430], second.Widths); // A and C are not sent again
        Assert.Equal(PageStep3Status.Done, again.Page.Step3);
        Assert.Null(again.Page.Error);
        Assert.Equal(["Reading of A", "Reading of B", "Reading of C"], again.Page.Figures!.Select(f => f.Text));
        Assert.All(again.Page.Figures!, f => Assert.True(f.IsRead));
        Assert.Equal(45, again.Page.Usage!.TotalTokens); // three readings, each once
        Assert.Equal(0.03, again.Page.CostUsd!.Value, 6);
        Assert.Equal(0.03, again.Governor.CostUsd, 6); // not 0.05
        Assert.Equal(1, again.Governor.PagesRead);
        Assert.DoesNotContain(again.Document.Warnings, w => w.Code == "VlmPageFailed"); // the failure is past
        var markdown = MarkdownRenderer.Render(again.Document);
        Assert.Equal(1, CountOf(markdown, "Reading of A"));
        Assert.Equal(1, CountOf(markdown, "Reading of B"));
        Assert.Equal(1, CountOf(markdown, "Reading of C"));
    }

    [Fact]
    public async Task ARetryThatFailsAgain_KeepsTheEarlierPictures_AndHasOneWarning()
    {
        using var run = new Run(new ScriptedReader(w => w == 430 ? throw Fail() : Ok(w)));
        await run.ProcessAsync();

        var second = new ScriptedReader(w => w == 430 ? throw Fail() : Ok(w));
        using var again = run.Resume(second);
        await again.ProcessAsync();

        Assert.Equal([430], second.Widths);
        Assert.Equal(PageStep3Status.Failed, again.Page.Step3);
        Assert.Equal(["Reading of A", "", "Reading of C"], again.Page.Figures!.Select(f => f.Text));
        Assert.Equal(30, again.Page.Usage!.TotalTokens);
        Assert.Equal(0.02, again.Governor.CostUsd, 6);
        Assert.Single(again.Document.Warnings, w => w.Code == "VlmPageFailed");
    }

    [Fact]
    public async Task EveryPictureFailing_FailsThePage_WithNothingToKeep_AndARetryReadsAll()
    {
        var first = new ScriptedReader(_ => throw Fail());
        using var run = new Run(first);
        await run.ProcessAsync();

        Assert.Equal(3, first.Widths.Count);
        Assert.Equal(PageStep3Status.Failed, run.Page.Step3);
        Assert.All(run.Page.Figures!, f => Assert.False(f.IsRead));
        Assert.Null(run.Page.Usage);
        Assert.Null(run.Page.CostUsd);
        Assert.Equal(0, run.Governor.CostUsd);

        var second = new ScriptedReader(Ok);
        using var again = run.Resume(second);
        await again.ProcessAsync();

        Assert.Equal([420, 430, 440], second.Widths);
        Assert.Equal(PageStep3Status.Done, again.Page.Step3);
    }

    [Fact]
    public async Task EveryPictureRead_IsAsBefore()
    {
        var reader = new ScriptedReader(Ok);
        using var run = new Run(reader);

        await run.ProcessAsync();

        Assert.Equal(PageStep3Status.Done, run.Page.Step3);
        Assert.Equal(45, run.Page.Usage!.TotalTokens);
        Assert.Equal(0.03, run.Governor.CostUsd, 6);
        Assert.Equal(1, run.Governor.PagesRead);
        Assert.Empty(run.Document.Warnings);
    }

    [Fact]
    public async Task ALoginFailure_StopsTheRun_KeepsWhatWasRead_AndDoesNotMakeUpFailuresForThePicturesNotReached()
    {
        var reader = new ScriptedReader(w => w == 430 ? throw new VlmException("not logged in", kind: VlmFailureKind.NotLoggedIn) : Ok(w));
        using var run = new Run(reader);

        await run.ProcessAsync();

        Assert.Equal([420, 430], reader.Widths); // C was not tried
        Assert.Equal(PageStep3Status.Pending, run.Page.Step3); // a resume reads it
        Assert.Null(run.Page.Error);
        Assert.Equal(["Reading of A"], run.Page.Figures!.Select(f => f.Text)); // B and C are not recorded as failed
        Assert.Equal(Step3Stop.NotLoggedIn, run.Governor.Stop);
        Assert.Equal(0.01, run.Governor.CostUsd, 6);
        Assert.DoesNotContain(run.Document.Warnings, w => w.Code == "VlmPageFailed");

        var second = new ScriptedReader(Ok);
        using var again = run.Resume(second, ResumeMode.Unfinished);
        await again.ProcessAsync();

        Assert.Equal([430, 440], second.Widths); // A is kept
        Assert.Equal(PageStep3Status.Done, again.Page.Step3);
        Assert.Equal(45, again.Page.Usage!.TotalTokens);
    }

    [Fact]
    public async Task ACancellation_KeepsThePicturesThatWereRead_AndTheyAreNotSentAgain()
    {
        using var cancel = new CancellationTokenSource();
        var reader = new ScriptedReader(w =>
        {
            if (w == 430)
            {
                cancel.Cancel();
                throw new OperationCanceledException(cancel.Token);
            }

            return Ok(w);
        });
        using var run = new Run(reader);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.ProcessAsync(cancel.Token));

        Assert.Equal(StepStatus.Interrupted, run.Document.Step3);
        Assert.Equal(PageStep3Status.Pending, run.Page.Step3);
        Assert.Equal(["Reading of A"], run.Page.Figures!.Select(f => f.Text));
        Assert.Equal(0.01, run.Governor.CostUsd, 6);

        var second = new ScriptedReader(Ok);
        using var again = run.Resume(second, ResumeMode.Unfinished);
        await again.ProcessAsync();

        Assert.Equal([430, 440], second.Widths);
        Assert.Equal(0.03, again.Governor.CostUsd, 6);
    }

    [Fact]
    public async Task ThreeFailuresInARow_StillStopTheRun_AsPages()
    {
        // The governor counts a page that failed once, whatever the number of its pictures that failed.
        var reader = new ScriptedReader(_ => throw Fail());
        using var run = new Run(reader);

        await run.ProcessAsync();

        Assert.Equal(Step3Stop.None, run.Governor.Stop); // one page failed, not three
        for (var i = 0; i < Step3Governor.FailuresInARowToStop; i++)
        {
            run.Governor.Failed(VlmFailureKind.BadOutput, "x");
        }

        Assert.Equal(Step3Stop.RepeatedFailures, run.Governor.Stop);
    }

    [Fact]
    public async Task APictureThatChanged_OrAChangedModel_IsReadAgain_NotTakenFromTheEarlierReading()
    {
        using var run = new Run(new ScriptedReader(w => w == 430 ? throw Fail() : Ok(w)));
        await run.ProcessAsync();

        // The model of the next run differs: what was read with the other model is not used.
        var second = new ScriptedReader(Ok);
        using var other = run.Resume(second, model: "m2");
        other.Document.VlmModel = null; // set again by the run from the connection of the job
        await other.ProcessAsync();

        Assert.Equal([420, 430, 440], second.Widths);
    }

    [Fact]
    public async Task AnImageThatChanged_IsReadAgain()
    {
        using var run = new Run(new ScriptedReader(w => w == 430 ? throw Fail() : Ok(w)));
        await run.ProcessAsync();
        run.Document.Pages[0].Step3 = PageStep3Status.Failed;

        var second = new ScriptedReader(w => new VlmResponse("Reading of " + w, new UsageInfo(1, 1, 2)));
        using var again = run.Resume(second);
        Save(Path.Combine(again.Document.OutputFolder, "pictures", "a.png"), 421, 180); // A is another image now
        await again.ProcessAsync();

        Assert.Equal([421, 430], second.Widths); // A again, B, and not C
    }

    [Fact]
    public async Task APageMarkedToBeReadAgainOnPurpose_ReadsEveryPictureAgain_AndKeepsTheOldTextIfItFails()
    {
        using var run = new Run(new ScriptedReader(Ok));
        await run.ProcessAsync();
        Assert.Equal(PageStep3Status.Done, run.Page.Step3);
        run.Page.RereadMark = true;

        var second = new ScriptedReader(w => w == 440 ? throw Fail() : new VlmResponse("New " + Name(w), new UsageInfo(10, 5, 15)));
        using var again = run.Resume(second, ResumeMode.Reread);
        await again.ProcessAsync();

        Assert.Equal([420, 430, 440], second.Widths); // nothing of the earlier reading is used
        Assert.Equal(PageStep3Status.Failed, again.Page.Step3);
        Assert.Equal(["New A", "New B", "Reading of C"], again.Page.Figures!.Select(f => f.Text)); // C keeps its old text for now
    }

    [Fact]
    public async Task APageThatFailedAndIsMarked_IsReadAgainOnlyForWhatFailed()
    {
        using var run = new Run(new ScriptedReader(w => w == 430 ? throw Fail() : Ok(w)));
        await run.ProcessAsync();
        run.Page.RereadMark = true; // "mark the pages that failed"

        var second = new ScriptedReader(Ok);
        using var again = run.Resume(second, ResumeMode.Reread);
        await again.ProcessAsync();

        Assert.Equal([430], second.Widths);
        Assert.Equal(PageStep3Status.Done, again.Page.Step3);
    }

    [Fact]
    public async Task AFailedReread_DoesNotChargeTheRetainedOldAnswerAgain()
    {
        using var run = new Run(new ScriptedReader(Ok));
        await run.ProcessAsync();
        run.Page.RereadMark = true;

        using var again = run.Resume(new ScriptedReader(w => w == 440 ? throw Fail() : Ok(w)), ResumeMode.Reread);
        await again.ProcessAsync();

        Assert.Equal(0.05, again.Governor.CostUsd, 6); // three original answers plus two new answers
    }

    [Fact]
    public async Task RepeatedFailedRereads_KeepTheLastSuccessfulText()
    {
        using var run = new Run(new ScriptedReader(Ok));
        await run.ProcessAsync();
        run.Page.RereadMark = true;

        using var again = run.Resume(new ScriptedReader(w => w == 440 ? throw Fail() : Ok(w)), ResumeMode.Reread);
        await again.ProcessAsync();
        using var third = again.Resume(new ScriptedReader(w => w == 440 ? throw Fail() : Ok(w)));
        await third.ProcessAsync();

        Assert.Equal("Reading of C", Assert.Single(third.Page.Figures!, f => f.File == Files[2]).Text);
        Assert.Contains("Reading of C", MarkdownRenderer.Render(third.Document));
    }

    [Fact]
    public async Task ASameModelOnAnotherConnection_IsNotTakenForTheSameReader()
    {
        using var run = new Run(new ScriptedReader(w => w == 430 ? throw Fail() : Ok(w)));
        await run.ProcessAsync();

        var second = new ScriptedReader(Ok);
        using var again = run.Resume(second, identity: "another-connection");
        await again.ProcessAsync();

        Assert.Equal([420, 430, 440], second.Widths);
    }

    [Fact]
    public async Task AReaderThatCannotBeToldApart_IsNeverUsedAgain_ButTheSameKnownOneIs()
    {
        using var run = new Run(new ScriptedReader(w => w == 430 ? throw Fail() : Ok(w)), identity: null);
        await run.ProcessAsync();
        Assert.All(run.Page.Figures!, f => Assert.Null(f.Key));

        var second = new ScriptedReader(Ok);
        using var again = run.Resume(second, identity: null);
        await again.ProcessAsync();

        Assert.Equal([420, 430, 440], second.Widths); // nobody can say who read A and C: they are read again
    }

    [Fact]
    public void TheIdentityOfAConnection_ChangesWithTheAddressAndModel_AndHoldsNoSecret()
    {
        static string? Id(Action<ConnectionProfile> set, string? version = null)
        {
            var c = new ConnectionProfile { Kind = ConnectionKind.OpenAi, BaseUrl = "http://localhost:1234/v1", Model = "m" };
            set(c);
            using var setup = new VlmSetup(new ScriptedReader(Ok), new PromptSettings(), "c", _ => Task.FromResult(new CheckResult(true, "")))
            {
                Connection = c,
                CommandVersion = version,
            };
            return setup.Identity;
        }

        var baseId = Id(_ => { });
        Assert.NotNull(baseId);
        Assert.Equal(baseId, Id(c => c.ApiKey = "secret-1")); // a key is not part of it
        Assert.Equal(baseId, Id(c => c.BaseUrl = "http://user:pw@LOCALHOST:1234/v1/")); // spelling and a user name do not matter
        Assert.NotEqual(baseId, Id(c => c.BaseUrl = "http://localhost:5678/v1"));
        Assert.NotEqual(baseId, Id(c => c.Model = "other"));
        Assert.NotEqual(baseId, Id(_ => { }, version: "2"));
        Assert.Null(Id(c => c.Model = " ")); // no model named: not told apart
        Assert.DoesNotContain("1234", baseId, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AStateFromBefore_WithOnlyFileAndText_IsReadAndShown_AndIsNotUsedAgain()
    {
        using var run = new Run(new ScriptedReader(Ok));
        run.Page.Step3 = PageStep3Status.Done;
        run.Page.ReadAs = PageReading.Pictures;
        run.Page.Figures = [new FigureReading(Files[0], "Old A"), new FigureReading(Files[1], "Old B"), new FigureReading(Files[2], "Old C")];
        run.Document.Step3 = StepStatus.Done;

        var json = JsonDefaults.Serialize(run.Document);
        Assert.DoesNotContain("\"key\"", json, StringComparison.Ordinal);
        var loaded = JsonDefaults.Deserialize<DocumentRecord>(json)!;

        Assert.Equal(["Old A", "Old B", "Old C"], loaded.Pages[0].Figures!.Select(f => f.Text));
        Assert.All(loaded.Pages[0].Figures!, f => Assert.True(f.IsRead));
        Assert.Contains("Old B", MarkdownRenderer.Render(loaded), StringComparison.Ordinal);

        // Marked to be read again: without a key nothing is taken from the old state.
        loaded.Pages[0].RereadMark = true;
        var reader = new ScriptedReader(Ok);
        var decision = Assert.Single(ResumePlanner.Plan([loaded], ResumeMode.Reread, true, true));
        Assert.Equal(ResumeAction.Run, decision.Action);
        using var again = new Run(reader, run.Dir, loaded, run.Governor);
        await again.ProcessAsync();
        Assert.Equal(3, reader.Widths.Count);
    }

    [Fact]
    public async Task ADeletedPage_IsNotRead()
    {
        var reader = new ScriptedReader(Ok);
        using var run = new Run(reader);
        run.Page.IsDeleted = true;

        await run.ProcessAsync();

        Assert.Empty(reader.Widths);
        Assert.Equal(PageStep3Status.Skipped, run.Page.Step3);
    }

    [Fact]
    public async Task TheSavedState_HasTheFiguresWithTheirKeys_AndLoadsTheSame()
    {
        using var run = new Run(new ScriptedReader(w => w == 430 ? throw Fail() : Ok(w)));
        await run.ProcessAsync();

        run.Store.SaveDocument(run.Context.Job.JobId, run.Document);
        var loaded = run.Store.LoadDocument(run.Context.Job.JobId, run.Document.DocId)!;

        var figures = loaded.Pages[0].Figures!;
        Assert.Equal(Files, figures.Select(f => f.File));
        Assert.NotNull(figures[0].Key);
        Assert.Null(figures[1].Key);
        Assert.NotNull(figures[1].Error);
        Assert.Equal(15, figures[2].Usage!.TotalTokens);
        Assert.Equal(0.01, figures[2].CostUsd!.Value, 6);
        Assert.Equal(PageStep3Status.Failed, loaded.Pages[0].Step3);
    }

    private static int CountOf(string text, string part)
    {
        var count = 0;
        for (var i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + part.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
