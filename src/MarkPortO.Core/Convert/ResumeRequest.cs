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

using MarkPortO.Core.Jobs;
using MarkPortO.Core.Jobs.Models;

namespace MarkPortO.Core.Convert;

/// <summary>What to resume (the input of <see cref="ConvertService.ResumeAsync"/>).</summary>
public sealed class ResumeRequest
{
    /// <summary>The output folder of the earlier run (<c>--out</c>); the job's state is kept inside it.</summary>
    public required string OutputFolder { get; init; }

    /// <summary>The job to resume. If not given, the newest resumable job whose inputs match is used.</summary>
    public Guid? JobId { get; init; }

    /// <summary>The inputs the user names now; used to pick the job (empty: any job in the output folder).</summary>
    public IReadOnlyList<string> GivenInputs { get; init; } = [];

    public ResumeMode Mode { get; init; } = ResumeMode.Unfinished;

    /// <summary>The step selection of this run. <c>null</c>: as in the earlier run.</summary>
    public bool? Step2 { get; init; }

    public bool? Step3 { get; init; }

    public bool? VlmSeparate { get; init; }

    public Step1TablesMode? Step1Tables { get; init; }

    public PageImageStyle? PageImage { get; init; }

    public bool? DropRepeatedTables { get; init; }

    /// <summary>How Step3 uses the VLM in this run (FR-150). <c>null</c>: as in the earlier run.</summary>
    public Step3Mode? Step3Mode { get; init; }

    /// <summary>Write the description of the structure at the top of the Markdown (FR-151). <c>null</c>: as in the earlier run.</summary>
    public bool? StructureNote { get; init; }

    /// <summary>Write the chunks for retrieval next to the Markdown (FR-152). <c>null</c>: as in the earlier run.</summary>
    public bool? Chunks { get; init; }

    /// <summary>The token budget of the chunks (FR-190). <c>null</c>: as in the earlier run.</summary>
    public int? ChunkTokenBudget { get; init; }

    /// <summary>Write an xlsx as one Markdown for each sheet (FR-153). <c>null</c>: as in the earlier run.</summary>
    public bool? ExcelPerSheet { get; init; }

    /// <summary>How the tables are written (FR-160). <c>null</c>: as in the earlier run.</summary>
    public TableStyle? TableStyle { get; init; }

    /// <summary>How the equations are written (FR-200). <c>null</c>: as in the earlier run.</summary>
    public MathStyle? MathStyle { get; init; }

    public string? Connection { get; init; }

    /// <summary>The prompts of this run, by name (FR-139: a re-reading uses the choice on the screen). <c>null</c>: as in the earlier
    /// run.</summary>
    public Settings.PromptNames? PromptNames { get; init; }

    /// <summary>With <see cref="ResumeMode.Files"/>: the documents of the job to go on with (FR-157).</summary>
    public IReadOnlyCollection<string>? DocumentIds { get; init; }
}
