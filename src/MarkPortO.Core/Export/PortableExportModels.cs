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

namespace MarkPortO.Core.Export;

/// <summary>What is asked of the export of a finished output to a new folder or ZIP (FR-230).</summary>
/// <param name="SourceRoot">The output folder (with or without <c>.markporto</c>). It is only read.</param>
/// <param name="Destination">A folder, or a <c>.zip</c> file when <paramref name="AsZip"/>. It must be new: a name that is taken gets
/// <c> (2)</c>, <c> (3)</c> ... as every output of MarkPortO does.</param>
/// <param name="IncludeChunks">The <c>_chunks.jsonl</c> files.</param>
/// <param name="IncludeVlm">The <c>_vlm.md</c> files.</param>
/// <param name="AllowIncomplete">Go on although a document is not finished or an asset that the Markdown needs is missing. The manifest then
/// says so.</param>
public sealed record PortableExportRequest(string SourceRoot, string Destination, bool AsZip = false, bool IncludeChunks = true,
    bool IncludeVlm = true, bool AllowIncomplete = false);

public enum ExportSeverity
{
    /// <summary>Worth knowing; the export is complete.</summary>
    Notice,

    /// <summary>The export would be incomplete. It does not run unless <see cref="PortableExportRequest.AllowIncomplete"/> is set.</summary>
    Incomplete,

    /// <summary>The export cannot run (the destination is inside the output, a conversion is running ...).</summary>
    Blocked,
}

/// <param name="Code">A stable name (<c>ReferenceMissing</c>, <c>DestinationInsideSource</c> ...).</param>
/// <param name="File">Where, relative to the output folder; never a full path.</param>
public sealed record ExportIssue(ExportSeverity Severity, string Code, string Message, string? File = null);

/// <summary>One file that goes into the export.</summary>
/// <param name="Role"><c>markdown</c>, <c>vlm</c>, <c>chunks</c> or <c>image</c>.</param>
/// <param name="Path">Relative to the export, with <c>/</c>.</param>
/// <param name="ModifiedTicks">The time of the last write when the plan was made; a file that has another one at the copy was changed.</param>
/// <param name="ContentHash">SHA-256 of the text that was read to find its references (Markdown and chunks); <c>null</c> for a picture.</param>
public sealed record ExportFile(string SourceFullPath, string Path, string Role, long Size, long ModifiedTicks = 0, string? ContentHash = null);

/// <param name="Folder">The folder of the document, relative to the output folder, with <c>/</c>; empty for the output folder
/// itself.</param>
/// <param name="HasRecord">It has a <c>conversion.json</c>. An older output has none: its files are found by their names.</param>
public sealed record ExportDocument(string Folder, string? SourceRelativePath, string? Kind, string Status, bool HasRecord,
    IReadOnlyList<string> Files, IReadOnlyDictionary<string, string> Conditions, int? PageCount, int WarningCount, int? FailedStep);

/// <summary>What would be exported and what would not, before anything is written (FR-231).</summary>
public sealed class ExportPlan
{
    public required PortableExportRequest Request { get; init; }

    /// <summary>The output folder as a full path; the copy takes nothing from outside it.</summary>
    public required string SourceRoot { get; init; }

    /// <summary>The folder or ZIP that will be made (after the numbering for a name that is taken).</summary>
    public required string ResolvedDestination { get; init; }

    public required IReadOnlyList<ExportDocument> Documents { get; init; }

    public required IReadOnlyList<ExportFile> Files { get; init; }

    public required IReadOnlyList<ExportIssue> Issues { get; init; }

    /// <summary>Files of the output that are left out on purpose (the state, logs, the record, the originals, unused pictures).</summary>
    public required int LeftOut { get; init; }

    public long TotalBytes => Files.Sum(f => f.Size);

    /// <summary>What the plan stands for (the files with their sizes, times and hashes of the text, the problems, the destination). The
    /// export runs only when a new plan made just before it has the same one: what the user was shown is what is written.</summary>
    public string Signature
    {
        get
        {
            var text = new System.Text.StringBuilder();
            text.Append(ResolvedDestination).Append('|').Append(Request.AsZip).Append(Request.IncludeChunks).Append(Request.IncludeVlm)
                .Append(Request.AllowIncomplete).Append('\n');
            foreach (var f in Files)
            {
                text.Append(f.Path).Append('|').Append(f.Role).Append('|').Append(f.Size).Append('|').Append(f.ModifiedTicks).Append('|')
                    .Append(f.ContentHash).Append('\n');
            }

            foreach (var i in Issues)
            {
                text.Append(i.Severity).Append('|').Append(i.Code).Append('|').Append(i.File).Append('\n');
            }

            foreach (var d in Documents)
            {
                text.Append(d.Folder).Append('|').Append(d.Status).Append('|').Append(d.HasRecord).Append('\n');
            }

            return System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text.ToString())));
        }
    }

    public bool IsBlocked => Issues.Any(i => i.Severity == ExportSeverity.Blocked);

    public bool IsIncomplete => Issues.Any(i => i.Severity == ExportSeverity.Incomplete);

    /// <summary>It can be written: not blocked, and complete or the incomplete one was allowed.</summary>
    public bool CanExecute => !IsBlocked && Files.Count > 0 && (!IsIncomplete || Request.AllowIncomplete);
}

public sealed record ExportProgress(int Done, int Total, string Path);

public sealed record ExportResult(bool Success, string? Destination, int FileCount, long Bytes, string? Error,
    IReadOnlyList<ExportIssue> Issues, bool Cancelled = false);
