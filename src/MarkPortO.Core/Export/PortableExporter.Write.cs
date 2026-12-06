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

using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using MarkPortO.Core.Jobs;
using MarkPortO.Core.Localization;
using MarkPortO.Core.Markdown;

namespace MarkPortO.Core.Export;

public static partial class PortableExporter
{
    /// <summary>The conditions that the manifest keeps, from the record. Nothing else of the record goes in: not a path, not a connection,
    /// not a prompt, not an error message (FR-234).</summary>
    private static readonly string[] ConditionKeys =
    [
        "engine", "dpi", "step2", "step3", "step3Mode", "pageImage", "vlmSeparate", "step1Tables", "dropRepeatedTables", "structureNote",
        "chunks", "chunkTokenBudget", "excelPerSheet", "tableStyle", "mathStyle", "excelRange", "folderLayout", "markdownLanguage",
    ];

    private sealed record RecordData(IReadOnlyList<string> Markdown, IReadOnlyList<string> Vlm, IReadOnlyList<string> Chunks, string Status,
        string? SourceRelativePath, string? Kind, IReadOnlyDictionary<string, string> Conditions, int? Pages, int Warnings, int? FailedStep);

    [GeneratedRegex("^[A-Za-z0-9_.\\-]{1,40}$")]
    private static partial Regex PlainValue();

    private static RecordData? ReadRecord(string path, string rel, List<ExportIssue> issues)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            var r = json.RootElement;
            if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("schemaVersion", out var version)
                || version.ValueKind != JsonValueKind.Number || version.GetInt32() > ConversionRecord.SchemaVersion)
            {
                issues.Add(new ExportIssue(ExportSeverity.Notice, "RecordNotUsed",
                    Loc.T("The record of the conversion is from a newer version, or is not a record; the files were found by their names."), rel));
                return null;
            }

            static List<string> Names(JsonElement parent, string property) =>
                parent.TryGetProperty(property, out var array) && array.ValueKind == JsonValueKind.Array
                    ? [.. array.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!)]
                    : [];

            var markdown = new List<string>();
            var vlm = new List<string>();
            var chunks = new List<string>();
            if (r.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Object)
            {
                markdown.AddRange(Names(files, "markdown"));
                vlm.AddRange(Names(files, "vlm"));
                chunks.AddRange(Names(files, "chunks"));
            }

            string? Text(JsonElement parent, string property) =>
                parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String
                    ? v.GetString() : null;

            var source = r.TryGetProperty("source", out var s) ? s : default;
            var relative = Text(source, "relativePath");
            if (relative is not null && (Path.IsPathRooted(relative) || relative.Split('/', '\\').Contains("..")))
            {
                relative = null; // a path from the root of a drive is never kept
            }

            var conditions = new Dictionary<string, string>();
            if (r.TryGetProperty("conditions", out var c) && c.ValueKind == JsonValueKind.Object)
            {
                foreach (var key in ConditionKeys)
                {
                    if (!c.TryGetProperty(key, out var v))
                    {
                        continue;
                    }

                    // Only plain words and numbers: a value that could hold a path or a message cannot get in.
                    var value = v.ValueKind switch
                    {
                        JsonValueKind.True => "true",
                        JsonValueKind.False => "false",
                        JsonValueKind.Number => v.GetRawText(),
                        JsonValueKind.String => v.GetString(),
                        _ => null,
                    };
                    if (value is not null && PlainValue().IsMatch(value))
                    {
                        conditions[key] = value;
                    }
                }
            }

            int? pages = r.TryGetProperty("pages", out var p) && p.TryGetProperty("total", out var t) && t.TryGetInt32(out var total)
                ? total : null;
            var warnings = r.TryGetProperty("warnings", out var w) && w.TryGetInt32(out var count) ? count : 0;
            int? failedStep = null;
            if (r.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object && Text(e, "step") is { } step
                && step.StartsWith("step", StringComparison.Ordinal) && int.TryParse(step.AsSpan(4), CultureInfo.InvariantCulture, out var n))
            {
                failedStep = n;
            }

            var kind = Text(source, "kind");
            return new RecordData(markdown, vlm, chunks, Text(r, "status") ?? "unknown", relative,
                kind is not null && PlainValue().IsMatch(kind) ? kind : null, conditions, pages, warnings, failedStep);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException
            or FormatException)
        {
            issues.Add(new ExportIssue(ExportSeverity.Notice, "RecordNotUsed",
                Loc.T("The record of the conversion could not be read; the files were found by their names."), rel));
            return null;
        }
    }

    // ---- the writing ----

    /// <summary>
    /// Writes what the plan says. The files are written to a name of its own beside the destination and moved to the destination only when
    /// every file is there and checked, so a stop, a failure or a full disk leaves nothing that looks like a finished export. The output
    /// and its state are never written.
    /// </summary>
    public static ExportResult Execute(ExportPlan plan, IProgress<ExportProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!plan.CanExecute)
        {
            return new ExportResult(false, null, 0, 0, plan.IsBlocked || plan.Files.Count == 0
                ? Loc.T("The export cannot run: see the problems of the plan.")
                : Loc.T("The export would be incomplete. Allow it, or correct the problems first."), plan.Issues);
        }

        // The plan that the user was shown is made again just before the writing. It has to be the same one: the same files, sizes, times,
        // hashes of the text, the same problems, the same destination. When the output changed since then (a reference, a file, a link, a
        // new problem), nothing is written and the check has to be made again (FR-238).
        var recheck = Plan(plan.Request with { Destination = plan.ResolvedDestination });
        if (recheck.IsBlocked)
        {
            return new ExportResult(false, null, 0, 0, Loc.T("The export cannot run: see the problems of the plan."), recheck.Issues);
        }

        if (!string.Equals(recheck.ResolvedDestination, plan.ResolvedDestination, StringComparison.Ordinal))
        {
            return new ExportResult(false, null, 0, 0, Loc.T("The destination has been taken since the check. Check again."), recheck.Issues);
        }

        if (recheck.Signature != plan.Signature)
        {
            return new ExportResult(false, null, 0, 0, Loc.T("The output changed after it was checked. Check again."), recheck.Issues);
        }

        var final = plan.ResolvedDestination;
        var parent = Path.GetDirectoryName(final)!;
        var staging = Path.Combine(parent, $".{Path.GetFileName(final)}.{Guid.NewGuid():N}{IO.AtomicFile.TempSuffix}");
        try
        {
            var entries = plan.Files.ToList();
            var hashes = new Dictionary<string, (string Hash, long Size)>(StringComparer.Ordinal);
            string manifest;
            var topName = Path.GetFileNameWithoutExtension(final);

            if (plan.Request.AsZip)
            {
                using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
                {
                    var done = 0;
                    foreach (var file in entries)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var entry = zip.CreateEntry(topName + "/" + file.Path, CompressionLevel.Optimal);
                        using var target = entry.Open();
                        hashes[file.Path] = CopyHashed(plan.SourceRoot, file, target, cancellationToken);
                        progress?.Report(new ExportProgress(++done, entries.Count, file.Path));
                    }

                    manifest = ManifestJson(plan, hashes);
                    var manifestEntry = zip.CreateEntry(topName + "/" + ManifestFileName, CompressionLevel.Optimal);
                    using var manifestTarget = manifestEntry.Open();
                    manifestTarget.Write(IO.AtomicFile.Utf8NoBom.GetBytes(manifest));
                }

                VerifyZip(staging, topName, hashes, cancellationToken);
                File.Move(staging, final, overwrite: false);
            }
            else
            {
                Directory.CreateDirectory(staging);
                var done = 0;
                foreach (var file in entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var target = Path.Combine(staging, file.Path.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    using (var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        hashes[file.Path] = CopyHashed(plan.SourceRoot, file, stream, cancellationToken);
                        stream.Flush(flushToDisk: true);
                    }

                    progress?.Report(new ExportProgress(++done, entries.Count, file.Path));
                }

                manifest = ManifestJson(plan, hashes);
                File.WriteAllText(Path.Combine(staging, ManifestFileName), manifest, IO.AtomicFile.Utf8NoBom);
                VerifyFolder(staging, hashes, cancellationToken);
                Directory.Move(staging, final); // fails when the name has been taken: nothing is replaced
            }

            return new ExportResult(true, final, entries.Count, hashes.Values.Sum(h => h.Size), null, plan.Issues);
        }
        catch (OperationCanceledException)
        {
            return new ExportResult(false, null, 0, 0, Loc.T("The export was stopped.") + " " + Remains(staging), plan.Issues, Cancelled: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException
            or ArgumentException)
        {
            return new ExportResult(false, null, 0, 0, Loc.T("The export failed: {0}", ex.Message) + " " + Remains(staging), plan.Issues);
        }
    }

    /// <summary>Removes what the writing left, and says what is true: that nothing is left, or that something is and where.</summary>
    private static string Remains(string staging)
    {
        if (!Discard(staging))
        {
            return Loc.T("A temporary item could not be removed and remains; it can be deleted by hand: {0}", staging);
        }

        return Loc.T("Nothing was left.");
    }

    /// <summary>Only the one that this call made, under a name of its own. False when it is still there.</summary>
    private static bool Discard(string staging)
    {
        try
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }
            else if (File.Exists(staging))
            {
                File.Delete(staging);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return !Directory.Exists(staging) && !File.Exists(staging);
    }

    /// <summary>
    /// Copies a file that is still what the plan said, and gives its hash and size. Just before: it is not a link, nothing between it and the
    /// output folder is a link, and its size and time are those of the plan. After: the same again, and the text has the hash that was read
    /// for its references. A file that is not what was planned is not a copy of what was checked. (A file that is swapped for a link in
    /// the moment between the check and the opening cannot be ruled out by this; that is a limit of reading a folder that other programs
    /// can write.)
    /// </summary>
    private static (string Hash, long Size) CopyHashed(string root, ExportFile file, Stream target, CancellationToken cancellationToken)
    {
        void Unchanged()
        {
            var info = new FileInfo(file.SourceFullPath);
            if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint) || HasLinkBetween(root, file.SourceFullPath)
                || !SameOrInside(root, Path.GetFullPath(file.SourceFullPath)) || info.Length != file.Size
                || (file.ModifiedTicks != 0 && info.LastWriteTimeUtc.Ticks != file.ModifiedTicks))
            {
                throw new IOException(Loc.T("A file changed after it was checked: {0}", file.Path));
            }
        }

        Unchanged();
        using var source = new FileStream(file.SourceFullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var sha = SHA256.Create();
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sha.TransformBlock(buffer, 0, read, null, 0);
            target.Write(buffer, 0, read);
            total += read;
        }

        sha.TransformFinalBlock([], 0, 0);
        var hash = System.Convert.ToHexString(sha.Hash!).ToLowerInvariant();
        Unchanged();
        if (total != file.Size || (file.ContentHash is not null && file.ContentHash != hash))
        {
            throw new IOException(Loc.T("A file changed while it was exported: {0}", file.Path));
        }

        return (hash, total);
    }

    private static string HashOf(Stream stream, CancellationToken cancellationToken)
    {
        using var sha = SHA256.Create();
        var buffer = new byte[81920];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sha.TransformBlock(buffer, 0, read, null, 0);
        }

        sha.TransformFinalBlock([], 0, 0);
        return System.Convert.ToHexString(sha.Hash!).ToLowerInvariant();
    }

    private static void VerifyFolder(string staging, Dictionary<string, (string Hash, long Size)> hashes, CancellationToken cancellationToken)
    {
        // The files that are there are the files that the manifest lists, no more and no fewer.
        var present = Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(staging, f).Replace('\\', '/')).Where(f => f != ManifestFileName).ToHashSet(StringComparer.Ordinal);
        if (!present.SetEquals(hashes.Keys))
        {
            throw new InvalidDataException(Loc.T("The files written are not the files that the manifest lists."));
        }

        foreach (var (path, expected) in hashes)
        {
            using var stream = File.OpenRead(Path.Combine(staging, path.Replace('/', Path.DirectorySeparatorChar)));
            if (stream.Length != expected.Size || HashOf(stream, cancellationToken) != expected.Hash)
            {
                throw new InvalidDataException(Loc.T("A copied file does not match the original: {0}", path));
            }
        }
    }

    private static void VerifyZip(string zipPath, string top, Dictionary<string, (string Hash, long Size)> hashes, CancellationToken cancellationToken)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var inside = zip.Entries.Select(e => e.FullName).Where(n => n != top + "/" + ManifestFileName).ToHashSet(StringComparer.Ordinal);
        if (!inside.SetEquals(hashes.Keys.Select(k => top + "/" + k)))
        {
            throw new InvalidDataException(Loc.T("The files written are not the files that the manifest lists."));
        }

        foreach (var (path, expected) in hashes)
        {
            var entry = zip.GetEntry(top + "/" + path) ?? throw new InvalidDataException(Loc.T("A copied file is missing: {0}", path));
            using var stream = entry.Open();
            if (entry.Length != expected.Size || HashOf(stream, cancellationToken) != expected.Hash)
            {
                throw new InvalidDataException(Loc.T("A copied file does not match the original: {0}", path));
            }
        }

        if (zip.GetEntry(top + "/" + ManifestFileName) is null)
        {
            throw new InvalidDataException(Loc.T("A copied file is missing: {0}", ManifestFileName));
        }
    }

    // ---- the manifest ----

    private static readonly JsonWriterOptions ManifestOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Indented = true,
        IndentSize = 2,
        NewLine = "\n",
    };

    /// <summary>
    /// The record for the people who receive the export (FR-234). It is written from a list of allowed items, not made from
    /// <c>conversion.json</c>: no path of this PC, no job, no connection, no error message. It is not the state to resume from.
    /// </summary>
    internal static string ManifestJson(ExportPlan plan, IReadOnlyDictionary<string, (string Hash, long Size)> hashes)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, ManifestOptions))
        {
            w.WriteStartObject();
            w.WriteNumber("schemaVersion", ManifestSchemaVersion);
            w.WriteString("kind", "markporto-portable-export");
            w.WriteString("app", "MarkPortO " + AppVersion.Current);
            w.WriteString("exportedAt", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
            w.WriteBoolean("complete", !plan.IsIncomplete);
            w.WriteBoolean("canResume", false); // there is no .markporto here: the conversion cannot be continued from this copy
            w.WriteString("note", "The text of the documents is copied as it is. It is not anonymized.");

            w.WriteStartArray("documents");
            foreach (var doc in plan.Documents)
            {
                w.WriteStartObject();
                w.WriteString("folder", doc.Folder);
                if (doc.SourceRelativePath is not null)
                {
                    w.WriteString("source", doc.SourceRelativePath);
                }

                if (doc.Kind is not null)
                {
                    w.WriteString("kind", doc.Kind);
                }

                w.WriteString("status", doc.Status);
                w.WriteBoolean("hadRecord", doc.HasRecord);
                if (doc.PageCount is { } pages)
                {
                    w.WriteNumber("pages", pages);
                }

                w.WriteNumber("warnings", doc.WarningCount);
                if (doc.FailedStep is { } step)
                {
                    w.WriteString("failedStep", "step" + step.ToString(CultureInfo.InvariantCulture));
                }

                w.WriteStartObject("conditions");
                foreach (var (key, value) in doc.Conditions)
                {
                    if (value is "true" or "false")
                    {
                        w.WriteBoolean(key, value == "true");
                    }
                    else if (long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                    {
                        w.WriteNumber(key, number);
                    }
                    else
                    {
                        w.WriteString(key, value);
                    }
                }

                w.WriteEndObject();

                w.WriteStartArray("files");
                foreach (var file in plan.Files.Where(f => doc.Files.Contains(f.Path)))
                {
                    if (!hashes.TryGetValue(file.Path, out var hash))
                    {
                        continue;
                    }

                    w.WriteStartObject();
                    w.WriteString("path", file.Path);
                    w.WriteString("role", file.Role);
                    w.WriteNumber("size", hash.Size);
                    w.WriteString("sha256", hash.Hash);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteEndObject();
            }

            w.WriteEndArray();

            w.WriteStartArray("problems");
            foreach (var issue in plan.Issues.Where(i => i.Severity != ExportSeverity.Notice))
            {
                w.WriteStartObject();
                w.WriteString("code", issue.Code);
                if (issue.File is not null)
                {
                    w.WriteString("file", issue.File);
                }

                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }
}
