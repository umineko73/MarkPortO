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
using MarkPortO.Core.Jobs;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Markdown;
using MarkPortO.Core.Settings;
using MarkPortO.Core.Tests.Fixtures;
using PdfPig = UglyToad.PdfPig;
using static MarkPortO.Core.Tests.Convert.ConvertTestHelper;

namespace MarkPortO.Core.Tests.Convert;

/// <summary>FR-190 from the options to the file: the budget is written to the record, kept by the job, changed by a resume.</summary>
public class ChunkBudgetConvertTests
{
    private static JsonElement Line(string folder) =>
        JsonDocument.Parse(Assert.Single(File.ReadAllLines(Path.Combine(folder, "a_chunks.jsonl")))).RootElement;

    [Fact]
    public async Task TheBudget_IsInTheRecordAndTheFile_AndAResumeChangesAndRemovesIt()
    {
        using var dir = new TempDir();
        var source = PdfFactory.Create(dir.Combine("in", "a.pdf"), PdfPig.Content.PageSize.A4, "Alpha text");
        var options = Options();
        options.Types = [DocumentKind.Pdf];
        options.Chunks = true;
        using var engine = Engine(dir);

        var result = await new ConvertService(engine).RunAsync(Request(dir.Combine("out"), options, source));
        var document = Assert.Single(result.Documents);
        var folder = document.OutputFolder;
        Assert.False(Line(folder).TryGetProperty("searchText", out _)); // no budget: as before
        using (var record = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, ConversionRecord.FileName))))
        {
            Assert.False(record.RootElement.GetProperty("conditions").TryGetProperty("chunkTokenBudget", out _));
        }

        var store = new StateStore(dir.Combine("out"));
        async Task ResumeAsync(int budget)
        {
            var job = store.LoadJob(result.Job.JobId)!;
            job.Status = JobStatus.Interrupted;
            store.SaveJob(job);
            await new ConvertService(engine).ResumeAsync(new ResumeRequest
            {
                OutputFolder = dir.Combine("out"),
                JobId = job.JobId,
                ChunkTokenBudget = budget,
            });
        }

        await ResumeAsync(128);
        Assert.Equal(128, Line(folder).GetProperty("tokenBudget").GetInt32());
        Assert.Contains("Alpha text", Line(folder).GetProperty("searchText").GetString(), StringComparison.Ordinal);
        Assert.Equal(128, store.LoadDocument(result.Job.JobId, document.DocId)!.ChunkTokenBudget);
        Assert.Equal(128, store.LoadJob(result.Job.JobId)!.Options.ChunkTokenBudget);
        using (var record = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, ConversionRecord.FileName))))
        {
            Assert.Equal(128, record.RootElement.GetProperty("conditions").GetProperty("chunkTokenBudget").GetInt32());
        }

        await ResumeAsync(0);
        Assert.False(Line(folder).TryGetProperty("searchText", out _));
        Assert.Equal(0, store.LoadDocument(result.Job.JobId, document.DocId)!.ChunkTokenBudget);
    }
}
