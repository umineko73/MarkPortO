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

using System.Text.Json;
using MarkPortO.Core.Convert;
using MarkPortO.Core.Extraction;
using MarkPortO.Core.Jobs;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Settings;
using MarkPortO.Core.Tests.Fixtures;
using PdfPig = UglyToad.PdfPig;
using static MarkPortO.Core.Tests.Convert.ConvertTestHelper;

namespace MarkPortO.Core.Tests.Extraction;

/// <summary>FR-170 from the command to the chunks: a fake extractor writes a Markdown and a page file (or does not, or writes a wrong one).</summary>
public class ExtractorPagesConvertTests
{
    // The fake extractor: it writes out.md and, by its mode, pages.json. The first page of the Markdown is the heading and "Alpha"; the second
    // is "Beta". It is a script of Windows PowerShell, which every machine that these tests run on has.
    private const string Script = """
        param([string]$In, [string]$Out, [string]$Mode)
        $enc = New-Object System.Text.UTF8Encoding($false)
        $p1 = "# Report`n`nAlpha text on page one.`n`n"
        $p2 = "Beta text on page two.`n`nBeta again.`n"
        $md = $p1 + $p2
        [IO.File]::WriteAllText((Join-Path $Out 'out.md'), $md, $enc)
        if ($Mode -eq 'none') { exit 0 }
        $hash = ([BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($enc.GetBytes($md))) -replace '-','').ToLower()
        if ($Mode -eq 'wronghash') { $hash = ('0' * 64) }
        $v = 1
        if ($Mode -eq 'version2') { $v = 2 }
        if ($Mode -eq 'versionstr') { $v = '"1"' }
        $spans = '[{"start":0,"end":' + $p1.Length + ',"page":1},{"start":' + $p1.Length + ',"end":' + $md.Length + ',"page":2}]'
        if ($Mode -eq 'badpage') { $spans = '[{"start":0,"end":5,"page":9}]' }
        $json = '{"version":' + $v + ',"markdownSha256":"' + $hash + '","spans":' + $spans + '}'
        if ($Mode -eq 'badjson') { $json = '{ not json' }
        if ($Mode -eq 'huge') { $json = '{"version":1,"pad":"' + ('x' * 9000000) + '"}' }
        [IO.File]::WriteAllText((Join-Path $Out 'pages.json'), $json, $enc)
        if ($Mode -eq 'unreadable') { & icacls (Join-Path $Out 'pages.json') /deny ($env:USERNAME + ':(R)') | Out-Null }
        """;

    private static ExtractorProfile Profile(TempDir dir, string mode, string? pagesFile = "pages.json")
    {
        var script = dir.Combine("tools", "fake-extractor.ps1");
        Directory.CreateDirectory(Path.GetDirectoryName(script)!);
        File.WriteAllText(script, Script);
        return new ExtractorProfile
        {
            Name = "fake",
            Command = "powershell.exe",
            Args = ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "{input}", "{outdir}", mode],
            Output = ExtractorOutput.File,
            TimeoutSeconds = 60,
            PagesFile = pagesFile,
        };
    }

    private static async Task<(ConvertResult Result, DocumentRecord Document, string Folder)> ConvertAsync(TempDir dir, ExtractorProfile profile)
    {
        var source = PdfFactory.Create(dir.Combine("in", "a.pdf"), PdfPig.Content.PageSize.A4, "First page", "Second page");
        var options = Options();
        options.Types = [DocumentKind.Pdf];
        options.Extractors.Pdf = "fake";
        options.Chunks = true;
        using var engine = Engine(dir);
        var result = await new ConvertService(engine, extractors: [profile]).RunAsync(Request(dir.Combine("out"), options, source));
        var document = Assert.Single(result.Documents);
        Assert.True(document.IsDone(), document.Error?.Message);
        return (result, document, document.OutputFolder);
    }

    private static List<JsonElement> Chunks(string folder) =>
        [.. File.ReadAllLines(Path.Combine(folder, "a_chunks.jsonl")).Where(l => l.Length > 0).Select(l => JsonDocument.Parse(l).RootElement)];

    private static JsonElement ChunkWith(string folder, string text) =>
        Chunks(folder).Single(c => c.GetProperty("text").GetString()!.Contains(text, StringComparison.Ordinal));

    private static int[]? PagesOrNull(JsonElement chunk) =>
        chunk.GetProperty("pages").ValueKind == JsonValueKind.Null ? null : [.. chunk.GetProperty("pages").EnumerateArray().Select(e => e.GetInt32())];

    [Fact]
    public async Task AnExtractorThatGivesThePages_GivesThemToTheChunks_AndToTheRecord()
    {
        using var dir = new TempDir();

        var (_, document, folder) = await ConvertAsync(dir, Profile(dir, "ok"));

        Assert.Equal(ExtractorPagesState.Used, document.ExtractorPagesState);
        Assert.Empty(document.Warnings);
        // The short text of both pages is one chunk: it has the pages of all its parts.
        Assert.Equal([1, 2], PagesOrNull(ChunkWith(folder, "Alpha text"))!);
        Assert.Equal(["images/page-001.png", "images/page-002.png"], ChunkWith(folder, "Beta text").GetProperty("pageImages").EnumerateArray().Select(e => e.GetString()));
        using var record = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, MarkPortO.Core.Markdown.ConversionRecord.FileName)));
        Assert.Equal("used", record.RootElement.GetProperty("conditions").GetProperty("extractorPages").GetString());
        // The page file was read, not kept: no file of the command's that is only an input of MarkPortO is left in the output.
        Assert.False(File.Exists(Path.Combine(folder, "pages.json")));
        // The Markdown is the one of the extractor, unchanged by the pages.
        Assert.Contains("Alpha text on page one.", File.ReadAllText(Path.Combine(folder, "a.md")));
    }

    [Fact]
    public async Task TheSavedState_KeepsThePages_AndAResumeWritesTheSameChunks()
    {
        using var dir = new TempDir();
        var (result, document, folder) = await ConvertAsync(dir, Profile(dir, "ok"));
        var store = new StateStore(dir.Combine("out"));
        var saved = store.LoadDocument(result.Job.JobId, document.DocId)!;

        Assert.Equal(ExtractorPagesState.Used, saved.ExtractorPagesState);
        Assert.Equal(2, saved.ExtractorPages!.Spans.Count);
        var before = File.ReadAllText(Path.Combine(folder, "a_chunks.jsonl"));

        // The run is taken for an interrupted one, and the chunks are written again from what is saved (nothing is read again).
        File.Delete(Path.Combine(folder, "a_chunks.jsonl"));
        var job = store.LoadJob(result.Job.JobId)!;
        job.Status = JobStatus.Interrupted;
        store.SaveJob(job);
        using var engine = Engine(dir);
        await new ConvertService(engine, extractors: [Profile(dir, "none")])
            .ResumeAsync(new ResumeRequest { OutputFolder = dir.Combine("out"), JobId = job.JobId, Chunks = false });
        job = store.LoadJob(job.JobId)!;
        job.Status = JobStatus.Interrupted;
        store.SaveJob(job);
        await new ConvertService(engine, extractors: [Profile(dir, "none")])
            .ResumeAsync(new ResumeRequest { OutputFolder = dir.Combine("out"), JobId = job.JobId, Chunks = true });

        Assert.Equal(before, File.ReadAllText(Path.Combine(folder, "a_chunks.jsonl")));
        Assert.Equal(ExtractorPagesState.Used, store.LoadDocument(job.JobId, document.DocId)!.ExtractorPagesState);
    }

    [Fact]
    public async Task AnExtractorWithoutAPageFileSetting_IsAsBefore_EvenIfItWritesOne()
    {
        using var dir = new TempDir();

        var (_, document, folder) = await ConvertAsync(dir, Profile(dir, "ok", pagesFile: null));

        Assert.Equal(ExtractorPagesState.Off, document.ExtractorPagesState);
        Assert.Null(document.ExtractorPages);
        Assert.Empty(document.Warnings);
        Assert.All(Chunks(folder), c => Assert.Null(PagesOrNull(c)));
        using var record = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, MarkPortO.Core.Markdown.ConversionRecord.FileName)));
        Assert.False(record.RootElement.GetProperty("conditions").TryGetProperty("extractorPages", out _));
    }

    [Fact]
    public async Task APageFileThatIsNotThere_LeavesTheTextAndTheWarning_AndNoPages()
    {
        using var dir = new TempDir();

        var (_, document, folder) = await ConvertAsync(dir, Profile(dir, "none"));

        Assert.Equal(ExtractorPagesState.Missing, document.ExtractorPagesState);
        Assert.Contains(document.Warnings, w => w.Code == "ExtractorPagesMissing" && w.Message.Contains("pages.json", StringComparison.Ordinal));
        Assert.Contains("Alpha text on page one.", File.ReadAllText(Path.Combine(folder, "a.md")));
        Assert.All(Chunks(folder), c => Assert.Null(PagesOrNull(c)));
        using var record = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, MarkPortO.Core.Markdown.ConversionRecord.FileName)));
        Assert.Equal("missing", record.RootElement.GetProperty("conditions").GetProperty("extractorPages").GetString());
    }

    [Theory]
    [InlineData("badjson", "not valid JSON")]
    [InlineData("version2", "version 2 is not supported")]
    [InlineData("versionstr", "no integer 'version'")]
    [InlineData("wronghash", "hash differs")]
    [InlineData("badpage", "not pages of the document")]
    [InlineData("huge", "larger than 8 MiB")]
    public async Task APageFileThatCannotBeUsed_LeavesTheText_TheExactWarning_AndNoPages(string mode, string reason)
    {
        using var dir = new TempDir();

        var (_, document, folder) = await ConvertAsync(dir, Profile(dir, mode));

        Assert.Equal(ExtractorPagesState.Rejected, document.ExtractorPagesState);
        Assert.Null(document.ExtractorPages);
        var warning = Assert.Single(document.Warnings, w => w.Code == "ExtractorPagesInvalid");
        Assert.Contains(reason, warning.Message, StringComparison.Ordinal);
        Assert.Contains("Beta text on page two.", File.ReadAllText(Path.Combine(folder, "a.md")));
        Assert.All(Chunks(folder), c => Assert.Null(PagesOrNull(c)));
        using var record = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, MarkPortO.Core.Markdown.ConversionRecord.FileName)));
        Assert.Equal("rejected", record.RootElement.GetProperty("conditions").GetProperty("extractorPages").GetString());
    }

    [Fact]
    public async Task APageFileOfAnEarlierRun_IsNotTakenForTheResultOfThisOne()
    {
        using var dir = new TempDir();
        var work = dir.Combine("work");
        var good = Profile(dir, "ok");
        var silent = Profile(dir, "none");

        var first = await ExtractorRunner.RunAsync(good, dir.Combine("in", "x.pdf"), work, CancellationToken.None);
        var second = await ExtractorRunner.RunAsync(silent, dir.Combine("in", "x.pdf"), work, CancellationToken.None);

        Assert.NotNull(first.PagesJson);
        Assert.Null(second.PagesJson);
        Assert.True(second.PagesMissing);
    }

    [Fact]
    public async Task APageFileThatCannotBeRead_LeavesTheText_AndIsRejectedWithTheReason()
    {
        using var dir = new TempDir();

        var (_, document, folder) = await ConvertAsync(dir, Profile(dir, "unreadable"));

        Assert.Equal(ExtractorPagesState.Rejected, document.ExtractorPagesState);
        var warning = Assert.Single(document.Warnings, w => w.Code == "ExtractorPagesInvalid");
        Assert.Contains("cannot be read", warning.Message, StringComparison.Ordinal);
        Assert.Contains("Beta text on page two.", File.ReadAllText(Path.Combine(folder, "a.md")));
        Assert.All(Chunks(folder), c => Assert.Null(PagesOrNull(c)));
    }

    [Fact]
    public async Task ACancelledRead_IsNotSwallowed()
    {
        using var dir = new TempDir();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ExtractorRunner.RunAsync(Profile(dir, "ok"), dir.Combine("in", "x.pdf"), dir.Combine("work"), cancelled.Token));
    }

    [Fact]
    public async Task WhatAnEarlierRunLeft_IsKept_AndIsNotTakenForTheResult()
    {
        using var dir = new TempDir();
        var work = dir.Combine("work");
        Directory.CreateDirectory(Path.Combine(work, "out"));
        File.WriteAllText(Path.Combine(work, "out", "pages.json"), "stale");
        File.WriteAllText(Path.Combine(work, "out", "out.md"), "# stale");

        var result = await ExtractorRunner.RunAsync(Profile(dir, "none"), dir.Combine("in", "x.pdf"), work, CancellationToken.None);

        Assert.True(result.PagesMissing);
        Assert.DoesNotContain("stale", result.Markdown, StringComparison.Ordinal);
        Assert.Equal("stale", File.ReadAllText(Path.Combine(work, "out", "pages.json")));
        Assert.Equal("# stale", File.ReadAllText(Path.Combine(work, "out", "out.md")));
        Assert.NotEqual(Path.Combine(work, "out"), result.OutputFolder);
    }

    [Fact]
    public async Task ALinkInTheWorkFolder_IsNeverFollowedOrEmptied()
    {
        using var dir = new TempDir();
        var work = dir.Combine("work");
        var outside = dir.Combine("outside");
        Directory.CreateDirectory(work);
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "precious.txt"), "keep");
        var made = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(work, "out")}\" \"{outside}\"")
        { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        await made.WaitForExitAsync();

        var result = await ExtractorRunner.RunAsync(Profile(dir, "ok"), dir.Combine("in", "x.pdf"), work, CancellationToken.None);

        Assert.Equal("keep", File.ReadAllText(Path.Combine(outside, "precious.txt")));
        Assert.NotNull(result.PagesJson);
        Assert.Equal(["precious.txt"], Directory.GetFiles(outside).Select(Path.GetFileName));
    }

    [Fact]
    public async Task APageFileThatIsALink_IsNotRead()
    {
        using var dir = new TempDir();
        var target = dir.Combine("secret.json");
        File.WriteAllText(target, "{}");
        var command = "Set-Content -LiteralPath '{output}' -Value '# x'; "
            + "try { New-Item -ItemType SymbolicLink -Path '{pages}' -Target '" + target + "' -ErrorAction Stop | Out-Null } catch { }; exit 0";
        var link = new ExtractorProfile
        {
            Name = "fake", Command = "powershell.exe", TimeoutSeconds = 60, PagesFile = "pages.json", Output = ExtractorOutput.File,
            Args = ["-NoProfile", "-Command", command + " # {input}"],
        };

        var result = await ExtractorRunner.RunAsync(link, dir.Combine("in", "x.pdf"), dir.Combine("work"), CancellationToken.None);

        // Where a link cannot be made (no right to), the file is simply not there; where it can, it is not followed.
        Assert.Null(result.PagesJson);
        Assert.True(result.PagesMissing || result.PagesProblem == "it is a link");
    }

    [Fact]
    public async Task APageFileThatNamesAFolder_IsRefusedBeforeTheCommandRuns()
    {
        using var dir = new TempDir();
        var profile = Profile(dir, "ok", pagesFile: "..\\pages.json");
        var options = Options();
        options.Types = [DocumentKind.Pdf];
        options.Extractors.Pdf = "fake";
        var source = PdfFactory.Create(dir.Combine("in", "a.pdf"), PdfPig.Content.PageSize.A4, "First page");
        using var engine = Engine(dir);

        var ex = await Assert.ThrowsAsync<ConvertStartException>(() =>
            new ConvertService(engine, extractors: [profile]).RunAsync(Request(dir.Combine("out"), options, source)));

        Assert.Equal(ConvertStartException.ExtractorItem, ex.Item);
        Assert.Contains("plain file name", ex.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(dir.Combine("pages.json")));
    }

    [Fact]
    public async Task APageFileOfAnEarlierConversion_IsForgotten_WhenTheNextRunGivesNone()
    {
        using var dir = new TempDir();
        var first = await ConvertAsync(dir, Profile(dir, "ok"));
        Assert.Equal(ExtractorPagesState.Used, first.Document.ExtractorPagesState);

        // The same input again with a page file that is not written: the new record must not keep the old pages.
        var options = Options();
        options.Types = [DocumentKind.Pdf];
        options.Extractors.Pdf = "fake";
        options.Chunks = true;
        using var engine = Engine(dir);
        var again = await new ConvertService(engine, extractors: [Profile(dir, "none")])
            .RunAsync(Request(dir.Combine("out"), options, dir.Combine("in", "a.pdf")));

        var document = Assert.Single(again.Documents);
        Assert.Equal(ExtractorPagesState.Missing, document.ExtractorPagesState);
        Assert.Null(document.ExtractorPages);
        Assert.All(Chunks(document.OutputFolder), c => Assert.Null(PagesOrNull(c)));
    }
}
