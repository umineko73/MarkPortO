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


using MarkPortO.Core.Convert;
using MarkPortO.Core.Engines;
using MarkPortO.Core.Jobs;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Markdown;
using MarkPortO.Core.Settings;
using MarkPortO.Core.Tests.Fixtures;
using MarkPortO.Core.Vlm;

namespace MarkPortO.Core.Tests.Convert;

public class ReviewResumeTests
{
    private sealed class Engine : IDocumentEngine
    {
        public EngineKind Kind => EngineKind.LibreOffice;
        public Action? Checking { get; init; }
        public EngineAvailability CheckAvailability() { Checking?.Invoke(); return EngineAvailability.Available; }
        public Task ExportPdfAsync(PdfExportRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private static (StateStore Store, JobState Job) Saved(TempDir dir, DocumentKind kind)
    {
        var source = dir.Combine("source." + kind.ToString().ToLowerInvariant());
        File.WriteAllText(source, "unchanged");
        var store = new StateStore(dir.Combine("out"));
        var document = new DocumentRecord { DocId = "d1", SourcePath = source, Kind = kind,
            OutputFolder = dir.Combine("out", "doc"), Fingerprint = StateStore.ComputeFingerprint(source),
            Step1 = StepStatus.Done, Step2 = StepStatus.NotApplicable, Step3 = StepStatus.NotApplicable };
        var job = new JobState { JobId = Guid.NewGuid(), Status = JobStatus.Interrupted, Documents = ["d1"],
            Options = new OptionsSnapshot { Step2 = false, Step3 = false } };
        store.SaveJob(job);
        store.SaveDocument(job.JobId, document);
        return (store, job);
    }

    [Fact]
    public async Task PdfResume_DoesNotRequireAnOfficeEngine()
    {
        using var dir = new TempDir();
        var (store, job) = Saved(dir, DocumentKind.Pdf);
        var service = new ConvertService(new UnavailableEngine(EngineKind.Office, "not installed"));
        var result = await service.ResumeAsync(new ResumeRequest { OutputFolder = store.OutRoot, JobId = job.JobId });
        Assert.Equal(JobStatus.Completed, result.Job.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Resume_RejectsMissingOrRevokedExtractor(bool removed)
    {
        using var dir = new TempDir();
        var (store, job) = Saved(dir, DocumentKind.Docx);
        job.Options.Extractors.Docx = "external";
        store.SaveJob(job);
        var profile = new ExtractorProfile { Name = "external", Command = Environment.ProcessPath!,
            Args = ["{input}"], Output = ExtractorOutput.Stdout, SendsExternally = true };
        ExternalConsent.Grant(profile, DateTimeOffset.UtcNow);
        ExternalConsent.Revoke(profile);
        var service = new ConvertService(new Engine(), extractors: removed ? [] : [profile]);
        await Assert.ThrowsAsync<ConvertStartException>(() => service.ResumeAsync(new ResumeRequest { OutputFolder = store.OutRoot, JobId = job.JobId }));
        Assert.Equal(JobStatus.Interrupted, store.LoadJob(job.JobId)!.Status);
    }

    [Fact]
    public async Task Resume_HoldsLockBeforeCheckingEngineOrChangingDocuments()
    {
        using var dir = new TempDir();
        var (store, job) = Saved(dir, DocumentKind.Docx);
        var checkedLock = false;
        var engine = new Engine { Checking = () => { checkedLock = true; Assert.True(store.IsLocked(job.JobId)); } };
        await new ConvertService(engine).ResumeAsync(new ResumeRequest { OutputFolder = store.OutRoot, JobId = job.JobId });
        Assert.True(checkedLock);
        Assert.False(store.IsLocked(job.JobId));
    }

    // FR-160: a job from before the setting is resumed as it was written; the style chosen again rewrites the Markdown.
    private static (StateStore Store, JobState Job, string Markdown) SavedWithMergedTable(TempDir dir)
    {
        var (store, job) = Saved(dir, DocumentKind.Pdf);
        var document = store.LoadDocument(job.JobId, "d1")!;
        document.MarkdownLanguage = "en";
        document.Pages = [new PageRecord { Index = 1, SourceLabel = "page 1" }];
        document.Blocks =
        [
            new Block
            {
                Kind = BlockKind.Table,
                PageIndex = 1,
                Markdown = MarkdownText.Table([["H1", "H2"], ["a", MarkdownText.MergedLeft], [MarkdownText.MergedUp, MarkdownText.MergedUp]]),
            },
        ];
        store.SaveDocument(job.JobId, document);
        return (store, job, Path.Combine(document.OutputFolder, "source.md"));
    }

    [Fact]
    public async Task Resume_KeepsTheStyleOfTheEarlierRun_AndAnotherStyleRewritesTheMarkdown()
    {
        using var dir = new TempDir();
        var (store, job, _) = SavedWithMergedTable(dir);
        var service = new ConvertService(new UnavailableEngine(EngineKind.Office, "not installed"));
        string Markdown() => Assert.Single(Directory.GetFiles(dir.Path, "*.md", SearchOption.AllDirectories));
        Task Resume(TableStyle? style = null)
        {
            var saved = store.LoadJob(job.JobId)!;
            saved.Status = JobStatus.Interrupted; // a finished job cannot be resumed: as if the run had been stopped
            store.SaveJob(saved);
            return service.ResumeAsync(new ResumeRequest { OutputFolder = store.OutRoot, JobId = job.JobId, TableStyle = style });
        }

        await Resume(); // nothing is asked: the job as it was (the notePM style, nothing to write again)
        Assert.Empty(Directory.GetFiles(dir.Path, "*.md", SearchOption.AllDirectories));
        Assert.Equal(TableStyle.NotePm, store.LoadJob(job.JobId)!.Options.TableStyle);
        Assert.Equal(TableStyle.NotePm, store.LoadDocument(job.JobId, "d1")!.TableStyle);

        await Resume(TableStyle.Html);
        Assert.Contains("<td rowspan=\"2\" colspan=\"2\">a</td>", File.ReadAllText(Markdown()));
        Assert.Equal(TableStyle.Html, store.LoadJob(job.JobId)!.Options.TableStyle);
        Assert.Equal(TableStyle.Html, store.LoadDocument(job.JobId, "d1")!.TableStyle);

        await Resume(); // no choice: the last one stays
        Assert.Contains("<table>", File.ReadAllText(Markdown()));
        Assert.Equal(TableStyle.Html, store.LoadJob(job.JobId)!.Options.TableStyle);

        await Resume(TableStyle.Pipe);
        Assert.Contains("| a | a |" + (char)10 + "| a | a |", File.ReadAllText(Markdown()));
        using (var record = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(Markdown())!, "conversion.json"))))
        {
            Assert.Equal("pipe", record.RootElement.GetProperty("conditions").GetProperty("tableStyle").GetString());
        }

        await Resume(TableStyle.NotePm); // back to the default: the text as every earlier version wrote it
        Assert.Contains("| a | < |" + (char)10 + "| ^ | ^ |", File.ReadAllText(Markdown()));
    }

    // FR-200: the equations are written as the style says; a document read with the marks changes style without being read again, and one
    // read before them says so.
    [Fact]
    public async Task Resume_WritesTheEquationsInTheStyleChosen_AndAnOldDocumentSaysItMustBeReadAgain()
    {
        using var dir = new TempDir();
        var (store, job) = Saved(dir, DocumentKind.Docx);
        var document = store.LoadDocument(job.JobId, "d1")!;
        document.MarkdownLanguage = "en";
        document.MathRead = true;
        document.Pages = [new PageRecord { Index = 1, SourceLabel = "page 1" }];
        document.Blocks =
        [
            new Block { Kind = BlockKind.Paragraph, PageIndex = 1,
                Markdown = "cost " + MathText.Dollar("$5") + " " + MathText.Wrap("\\frac{a}{b}", "a/b", display: false) + " and "
                    + MathText.Wrap(null, "x?y", display: false) },
        ];
        store.SaveDocument(job.JobId, document);
        var service = new ConvertService(new Engine());
        string Markdown() => File.ReadAllText(Assert.Single(Directory.GetFiles(dir.Path, "*.md", SearchOption.AllDirectories)));
        Task Resume(MathStyle? style)
        {
            var saved = store.LoadJob(job.JobId)!;
            saved.Status = JobStatus.Interrupted;
            store.SaveJob(saved);
            return service.ResumeAsync(new ResumeRequest { OutputFolder = store.OutRoot, JobId = job.JobId, MathStyle = style });
        }

        await Resume(MathStyle.Latex);
        Assert.Contains("cost \\$5 $\\frac{a}{b}$ and x?y", Markdown());
        Assert.Equal(MathStyle.Latex, store.LoadJob(job.JobId)!.Options.MathStyle);
        Assert.Equal(MathStyle.Latex, store.LoadDocument(job.JobId, "d1")!.MathStyle);
        Assert.Contains(store.LoadDocument(job.JobId, "d1")!.Warnings, w => w.Code == MarkdownRenderer.MathFallbackWarning);

        await Resume(null); // no choice: the last one stays
        Assert.Contains("$\\frac{a}{b}$", Markdown());

        await Resume(MathStyle.Text); // back: what every earlier version wrote
        Assert.Contains("cost $5 a/b and x?y", Markdown());
        Assert.DoesNotContain(store.LoadDocument(job.JobId, "d1")!.Warnings, w => w.Code == MarkdownRenderer.MathFallbackWarning);

        // a document read before the marks cannot be written as LaTeX: the text, and a warning that says why
        var old = store.LoadDocument(job.JobId, "d1")!;
        old.MathRead = false;
        old.Blocks[0].Markdown = "cost $5 a/b";
        store.SaveDocument(job.JobId, old);
        await Resume(MathStyle.Latex);
        Assert.Contains("cost $5 a/b", Markdown());
        Assert.Contains(store.LoadDocument(job.JobId, "d1")!.Warnings, w => w.Code == MarkdownRenderer.MathNeedsReadWarning);
    }
}
