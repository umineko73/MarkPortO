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

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MarkPortO.Core.Jobs;
using MarkPortO.Core.Localization;
using MarkPortO.Core.Markdown;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace MarkPortO.Core.Export;

/// <summary>
/// Copies the finished output (Markdown, the pictures it needs, the chunks) to a new folder or ZIP that can be taken to another PC
/// (FR-230..FR-240). The output and its <c>.markporto</c> are only read. What goes in is a list of allowed kinds of file, found by what
/// the record or the names of the files say; what the Markdown refers to is checked, so that a copy that lacks something is told, not
/// called a success.
/// </summary>
public static partial class PortableExporter
{
    public const string ManifestFileName = "markporto-export.json";

    public const int ManifestSchemaVersion = 1;

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp",
    };

    /// <summary>Folders of a document that hold pictures: only the pictures that the Markdown or the chunks refer to are copied.</summary>
    private static readonly string[] PictureFolders = ["images", "pictures"];

    private const int MaxScannedBytes = 64 * 1024 * 1024;

    /// <summary>Looks at the output and says what would be written. Writes nothing.</summary>
    public static ExportPlan Plan(PortableExportRequest request)
    {
        var issues = new List<ExportIssue>();
        var files = new List<ExportFile>();
        var documents = new List<ExportDocument>();
        var leftOut = 0;

        string root;
        try
        {
            root = Path.GetFullPath(request.SourceRoot);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Failed(request, issues, "SourceMissing", Loc.T("The output folder is not a valid path."));
        }

        if (!Directory.Exists(root))
        {
            return Failed(request, issues, "SourceMissing", Loc.T("The output folder does not exist."));
        }

        var destination = ResolveDestination(request, root, issues);
        if (issues.Any(i => i.Severity == ExportSeverity.Blocked))
        {
            return Build(request, destination ?? request.Destination, documents, files, issues, leftOut);
        }

        CheckRunning(root, issues);

        foreach (var folder in FindDocumentFolders(root, issues))
        {
            var doc = PlanDocument(request, root, folder, files, issues, ref leftOut);
            if (doc is not null)
            {
                documents.Add(doc);
            }
        }

        if (documents.Count == 0 && !issues.Any(i => i.Severity == ExportSeverity.Blocked))
        {
            issues.Add(new ExportIssue(ExportSeverity.Blocked, "NothingToExport",
                Loc.T("No converted document was found in this folder.")));
        }

        return Build(request, destination!, documents, files, issues, leftOut);
    }

    private static string SafeFull(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    private static ExportPlan Failed(PortableExportRequest request, List<ExportIssue> issues, string code, string message)
    {
        issues.Add(new ExportIssue(ExportSeverity.Blocked, code, message));
        return Build(request, request.Destination, [], [], issues, 0);
    }

    private static ExportPlan Build(PortableExportRequest request, string destination, List<ExportDocument> documents,
        List<ExportFile> files, List<ExportIssue> issues, int leftOut) =>
        new()
        {
            Request = request,
            SourceRoot = SafeFull(request.SourceRoot),
            ResolvedDestination = destination,
            Documents = documents,
            Files = [.. files.OrderBy(f => f.Path, StringComparer.Ordinal)],
            Issues = issues,
            LeftOut = leftOut,
        };

    // ---- the destination ----

    /// <summary>The place to write, or <c>null</c> (with a blocking issue) when it cannot be used.</summary>
    private static string? ResolveDestination(PortableExportRequest request, string root, List<ExportIssue> issues)
    {
        string wanted;
        try
        {
            wanted = Path.GetFullPath(request.Destination);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            issues.Add(new ExportIssue(ExportSeverity.Blocked, "DestinationInvalid", Loc.T("The destination is not a valid path.")));
            return null;
        }

        if (request.AsZip && !wanted.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            wanted += ".zip";
        }

        var parent = Path.GetDirectoryName(wanted);
        if (parent is null || !Directory.Exists(parent))
        {
            issues.Add(new ExportIssue(ExportSeverity.Blocked, "DestinationParentMissing",
                Loc.T("The folder that is to hold the export does not exist.")));
            return null;
        }

        // The place that was asked for: inside the output or around it, or the output itself. A number is not a way round it.
        var realRoot = RealPath(root);
        if (Overlaps(realRoot, RealPath(wanted)))
        {
            issues.Add(new ExportIssue(ExportSeverity.Blocked, "DestinationOverlapsSource",
                Loc.T("The destination is the output folder, inside it, or a folder that holds it. Choose another place.")));
            return null;
        }

        // A name that is taken gets a number; nothing that exists is replaced (Constitution I).
        var resolved = wanted;
        var stem = request.AsZip ? wanted[..^4] : wanted;
        var extension = request.AsZip ? ".zip" : string.Empty;
        for (var n = 2; File.Exists(resolved) || Directory.Exists(resolved); n++)
        {
            resolved = $"{stem} ({n}){extension}";
        }

        if (Overlaps(realRoot, RealPath(resolved)))
        {
            issues.Add(new ExportIssue(ExportSeverity.Blocked, "DestinationOverlapsSource",
                Loc.T("The destination is the output folder, inside it, or a folder that holds it. Choose another place.")));
            return null;
        }

        return resolved;
    }

    private static bool Overlaps(string root, string destination) => SameOrInside(root, destination) || SameOrInside(destination, root);

    private static bool SameOrInside(string parent, string child)
    {
        var p = parent.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var c = child.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return c.StartsWith(p, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The path with every folder link (junction, symbolic link) on the way replaced by where it leads. A part that does not exist
    /// yet is kept as it is.</summary>
    internal static string RealPath(string path)
    {
        var full = Path.GetFullPath(path);
        var rootPart = Path.GetPathRoot(full) ?? string.Empty;
        var current = rootPart;
        foreach (var part in full[rootPart.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            try
            {
                var info = new DirectoryInfo(current);
                if (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint)
                    && info.ResolveLinkTarget(returnFinalTarget: true) is { } target)
                {
                    current = target.FullName.TrimEnd(Path.DirectorySeparatorChar);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // not readable: kept as it is
            }
        }

        return current;
    }

    private static void CheckRunning(string root, List<ExportIssue> issues)
    {
        try
        {
            var store = new StateStore(root);
            if (store.ListJobs().Any(job => store.IsLocked(job.JobId)))
            {
                issues.Add(new ExportIssue(ExportSeverity.Blocked, "ConversionRunning",
                    Loc.T("A conversion into this folder is running. Wait until it finishes, then export.")));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            issues.Add(new ExportIssue(ExportSeverity.Blocked, "StateUnreadable",
                Loc.T("It could not be checked whether a conversion is running here.")));
        }
    }

    // ---- the documents ----

    private static IEnumerable<string> FindDocumentFolders(string root, List<ExportIssue> issues)
    {
        var found = new List<string>();
        void Walk(string folder)
        {
            IEnumerable<string> names;
            try
            {
                // The root of an output (it has .markporto) holds the folders of the documents, whatever else lies in it.
                var isOutputRoot = folder == root && Directory.Exists(Path.Combine(folder, StateStore.StateFolderName));
                if (!isOutputRoot && (File.Exists(Path.Combine(folder, ConversionRecord.FileName))
                    || Directory.EnumerateFiles(folder, "*.md").Any()))
                {
                    found.Add(folder);
                    return; // the folders below are its pictures
                }

                names = Directory.EnumerateDirectories(folder).Order(StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                issues.Add(new ExportIssue(ExportSeverity.Incomplete, "FolderUnreadable", Loc.T("A folder could not be read."),
                    Relative(root, folder)));
                return;
            }

            foreach (var sub in names)
            {
                var name = Path.GetFileName(sub);
                if (string.Equals(name, StateStore.StateFolderName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (IsLink(sub))
                {
                    issues.Add(new ExportIssue(ExportSeverity.Notice, "LinkSkipped",
                        Loc.T("A link to a folder was not followed."), Relative(root, sub)));
                    continue;
                }

                Walk(sub);
            }
        }

        Walk(root);
        return found;
    }

    private static bool IsLink(string path)
    {
        try
        {
            return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static string Relative(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
        return relative == "." ? string.Empty : relative;
    }

    private static ExportDocument? PlanDocument(PortableExportRequest request, string root, string folder, List<ExportFile> files,
        List<ExportIssue> issues, ref int leftOut)
    {
        var rel = Relative(root, folder);
        var firstFile = files.Count;
        var record = ReadRecord(Path.Combine(folder, ConversionRecord.FileName), rel, issues);

        var markdown = new List<string>();
        var vlm = new List<string>();
        var chunks = new List<string>();
        if (record is not null)
        {
            foreach (var name in record.Markdown)
            {
                AddNamed(folder, rel, name, "markdown", markdown, issues);
            }

            foreach (var name in record.Vlm)
            {
                AddNamed(folder, rel, name, "vlm", vlm, issues);
            }

            foreach (var name in record.Chunks)
            {
                AddNamed(folder, rel, name, "chunks", chunks, issues);
            }
        }
        else
        {
            // An output from before the record (or a folder that was put together by hand): the files are found by their names.
            foreach (var file in Directory.EnumerateFiles(folder).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal))
            {
                if (file.EndsWith("_vlm.md", StringComparison.OrdinalIgnoreCase))
                {
                    vlm.Add(file);
                }
                else if (file.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                {
                    markdown.Add(file);
                }
                else if (file.EndsWith("_chunks.jsonl", StringComparison.OrdinalIgnoreCase))
                {
                    chunks.Add(file);
                }
            }
        }

        var status = record?.Status ?? "unknown";
        if (record is not null && record.Status != "completed")
        {
            issues.Add(new ExportIssue(ExportSeverity.Incomplete, "DocumentNotFinished",
                Loc.T("This document is not finished ({0}).", record.Status), rel));
        }

        var chosen = new List<string>();
        var included = new List<(string Name, string Role)>();
        included.AddRange(markdown.Select(n => (n, "markdown")));
        if (request.IncludeVlm)
        {
            included.AddRange(vlm.Select(n => (n, "vlm")));
        }

        if (request.IncludeChunks)
        {
            included.AddRange(chunks.Select(n => (n, "chunks")));
        }

        var needed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // full path -> relative to the document
        var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // what was read, for the chunks
        foreach (var (name, role) in included)
        {
            var path = Path.Combine(folder, name);
            if (!File.Exists(path) || IsLink(path) || HasLinkBetween(root, path))
            {
                issues.Add(new ExportIssue(ExportSeverity.Incomplete, "FileMissing", Loc.T("A file of the document is missing."),
                    Join(rel, name)));
                continue;
            }

            // The text is read once: what is scanned for references is what is hashed, and the copy has to be the same bytes.
            string? hash = null;
            string? text = null;
            try
            {
                if (new FileInfo(path).Length > MaxScannedBytes)
                {
                    issues.Add(new ExportIssue(ExportSeverity.Incomplete, "TooLargeToScan",
                        Loc.T("A file is too large to check what it refers to."), Join(rel, name)));
                }
                else
                {
                    var bytes = File.ReadAllBytes(path);
                    hash = System.Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                    text = Encoding.UTF8.GetString(bytes);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                issues.Add(new ExportIssue(ExportSeverity.Incomplete, "FileUnreadable", Loc.T("A file could not be read."), Join(rel, name)));
            }

            AddFile(files, path, Join(rel, name), role, hash);
            chosen.Add(name);
            if (text is null)
            {
                continue;
            }

            texts[name] = text;
            if (role != "chunks")
            {
                ScanReferences(folder, root, rel, name, text, needed, issues);
            }

            ScanForLocalPaths(root, rel, name, text, issues);
        }

        if (request.IncludeChunks)
        {
            foreach (var name in chunks.Where(chosen.Contains))
            {
                if (texts.TryGetValue(name, out var chunkText))
                {
                    CheckChunks(folder, rel, name, chunkText, markdown, needed, issues);
                }
            }
        }

        foreach (var (full, relative) in needed.Select(p => (p.Key, p.Value)).OrderBy(p => p.Value, StringComparer.Ordinal))
        {
            AddFile(files, full, Join(rel, relative), "image");
        }

        // What is left out: the other files of the folder, and the pictures that nothing refers to.
        leftOut += CountLeftOut(folder, files.Select(f => f.SourceFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase));

        return new ExportDocument(rel, record?.SourceRelativePath, record?.Kind, status, record is not null,
            [.. files.Skip(firstFile).Select(f => f.Path)], record?.Conditions
            ?? new Dictionary<string, string>(), record?.Pages, record?.Warnings ?? 0, record?.FailedStep);
    }

    /// <summary>The ending that a file of each role must have. A record is not trusted: a settings file, a log or an original document
    /// that it names is not a Markdown file, whatever the record says.</summary>
    private static bool RoleFits(string role, string name) => role switch
    {
        "markdown" => name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && !name.EndsWith("_vlm.md", StringComparison.OrdinalIgnoreCase),
        "vlm" => name.EndsWith("_vlm.md", StringComparison.OrdinalIgnoreCase),
        "chunks" => name.EndsWith("_chunks.jsonl", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    private static void AddNamed(string folder, string rel, string name, string role, List<string> into, List<ExportIssue> issues)
    {
        // A name in a record that someone edited must be a plain file name of this folder, never a way out of it, and of the kind of the
        // role (FR-232).
        if (name.Length == 0 || name != Path.GetFileName(name) || name.Contains(':') || name is "." or ".." || !RoleFits(role, name))
        {
            issues.Add(new ExportIssue(ExportSeverity.Incomplete, "RecordNameInvalid",
                Loc.T("The record names a file that is not in the folder of the document; it was not used."), rel));
            return;
        }

        into.Add(name);
    }

    private static string Join(string rel, string name) => rel.Length == 0 ? name : rel + "/" + name;

    private static void AddFile(List<ExportFile> files, string full, string path, string role, string? hash = null)
    {
        if (files.Any(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        try
        {
            var info = new FileInfo(full);
            files.Add(new ExportFile(full, path, role, info.Length, info.LastWriteTimeUtc.Ticks, hash));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            files.Add(new ExportFile(full, path, role, 0, 0, hash));
        }
    }

    private static int CountLeftOut(string folder, HashSet<string> taken)
    {
        var count = 0;
        void Walk(string current)
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(current))
                {
                    if (!taken.Contains(file))
                    {
                        count++;
                    }
                }

                // A link to a folder is one thing that is left out; what is behind it is not looked at.
                foreach (var sub in Directory.EnumerateDirectories(current))
                {
                    if (IsLink(sub))
                    {
                        count++;
                    }
                    else
                    {
                        Walk(sub);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        Walk(folder);
        return count;
    }

    // ---- what the Markdown refers to ----

    [GeneratedRegex("""^[A-Za-z][A-Za-z0-9+.\-]*:""")]
    private static partial Regex Scheme();

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UsePipeTables().Build();

    [GeneratedRegex("""\b(?:src|href|poster|data)\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s>"']+))|<!--\s*page-image:\s*(\S+?)\s*-->""",
        RegexOptions.IgnoreCase)]
    private static partial Regex HtmlReference();

    /// <summary>
    /// What the Markdown refers to, as Markdig reads it: the links and the pictures (inline, by a reference, in a table, with an angle
    /// bracket, an escape or a space), and the addresses in HTML (<c>src</c> and <c>href</c> with either quote, and the comment of the
    /// page image). Code, in a block or in a line, is not a reference. A definition that nothing uses is not one either.
    /// </summary>
    internal static IReadOnlyList<string> ReferencesOf(string markdown)
    {
        var found = new List<string>();
        void FromHtml(string html)
        {
            foreach (Match m in HtmlReference().Matches(html))
            {
                for (var i = 1; i <= 4; i++)
                {
                    if (m.Groups[i].Success)
                    {
                        found.Add(System.Net.WebUtility.HtmlDecode(m.Groups[i].Value));
                    }
                }
            }
        }

        foreach (var node in Markdig.Syntax.MarkdownObjectExtensions.Descendants(Markdig.Markdown.Parse(markdown, Pipeline)))
        {
            switch (node)
            {
                case LinkInline { Url: { Length: > 0 } url }:
                    found.Add(url);
                    break;
                case HtmlInline html:
                    FromHtml(html.Tag);
                    break;
                case HtmlBlock block:
                    FromHtml(block.Lines.ToString());
                    break;
            }
        }

        return found;
    }

    private static void ScanReferences(string folder, string root, string rel, string name, string text,
        Dictionary<string, string> needed, List<ExportIssue> issues)
    {
        foreach (var raw in ReferencesOf(text).Distinct(StringComparer.Ordinal))
        {
            Classify(folder, root, rel, Join(rel, name), raw, needed, issues);
        }
    }

    private static void Classify(string folder, string root, string rel, string from, string raw, Dictionary<string, string> needed,
        List<ExportIssue> issues)
    {
        var target = raw.Trim().Trim('<', '>');
        var cut = target.IndexOfAny(['#', '?']);
        if (cut >= 0)
        {
            target = target[..cut];
        }

        if (target.Length == 0)
        {
            return; // a place in the same file
        }

        try
        {
            target = Uri.UnescapeDataString(target);
        }
        catch (UriFormatException)
        {
        }

        var scheme = Scheme().Match(target);
        if (scheme.Success && scheme.Length > 2 && !target.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            return; // http, https, mailto ...: a link to the outside. It is not fetched and not copied.
        }

        if (scheme.Success || target.StartsWith('/') || target.StartsWith('\\') || Path.IsPathRooted(target))
        {
            issues.Add(new ExportIssue(ExportSeverity.Incomplete, "ReferenceAbsolute",
                Loc.T("The Markdown refers to a file by a full path or a file: address; it will not be found on another PC."), from));
            return;
        }

        string full;
        try
        {
            full = Path.GetFullPath(Path.Combine(folder, target));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            issues.Add(new ExportIssue(ExportSeverity.Incomplete, "ReferenceInvalid", Loc.T("A reference is not a valid path."), from));
            return;
        }

        if (!SameOrInside(folder, full))
        {
            issues.Add(new ExportIssue(ExportSeverity.Incomplete, "ReferenceOutside",
                Loc.T("The Markdown refers to a file outside the folder of the document; it is not copied."), from));
            return;
        }

        if (!File.Exists(full))
        {
            issues.Add(new ExportIssue(ExportSeverity.Incomplete, "ReferenceMissing",
                Loc.T("The Markdown refers to a file that is not there: {0}", target.Replace('\\', '/')), from));
            return;
        }

        if (HasLinkBetween(folder, full))
        {
            issues.Add(new ExportIssue(ExportSeverity.Incomplete, "ReferenceLink",
                Loc.T("The Markdown refers to a file through a link, which is not followed: {0}", target.Replace('\\', '/')), from));
            return;
        }

        if (ImageExtensions.Contains(Path.GetExtension(full)))
        {
            needed[full] = Path.GetRelativePath(folder, full).Replace('\\', '/');
        }
        else if (!full.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            // The original Office or PDF file, for example. It is never copied: the link is left, and said.
            issues.Add(new ExportIssue(ExportSeverity.Notice, "ReferenceNotCopied",
                Loc.T("A link to a file that is not copied (only the Markdown, its pictures and the chunks are): {0}",
                    target.Replace('\\', '/')), from));
        }
    }

    private static bool HasLinkBetween(string folder, string full)
    {
        var current = full;
        while (current.Length > folder.Length && SameOrInside(folder, current))
        {
            if (IsLink(current))
            {
                return true;
            }

            current = Path.GetDirectoryName(current) ?? folder;
        }

        return false;
    }

    // ---- the chunks ----

    private static void CheckChunks(string folder, string rel, string name, string content, List<string> markdown,
        Dictionary<string, string> needed, List<ExportIssue> issues)
    {
        var line = 0;
        try
        {
            foreach (var text in content.Split('\n'))
            {
                line++;
                if (text.Trim().Length == 0)
                {
                    continue;
                }

                using var json = JsonDocument.Parse(text);
                var chunk = json.RootElement;
                if (chunk.ValueKind != JsonValueKind.Object)
                {
                    throw new JsonException();
                }

                if (chunk.TryGetProperty("markdown", out var md) && md.ValueKind == JsonValueKind.String
                    && !markdown.Contains(md.GetString() ?? string.Empty, StringComparer.OrdinalIgnoreCase))
                {
                    issues.Add(new ExportIssue(ExportSeverity.Incomplete, "ChunksMarkdownMismatch",
                        Loc.T("A chunk names a Markdown file that is not in the export."), Join(rel, name)));
                    return;
                }

                if (chunk.TryGetProperty("path", out var source) && source.ValueKind == JsonValueKind.String
                    && (Path.IsPathRooted(source.GetString() ?? string.Empty) || (source.GetString() ?? string.Empty).Contains("..")))
                {
                    issues.Add(new ExportIssue(ExportSeverity.Incomplete, "ChunksPathNotRelative",
                        Loc.T("A chunk holds a path that is not relative."), Join(rel, name)));
                    return;
                }

                if (chunk.TryGetProperty("pageImages", out var images) && images.ValueKind == JsonValueKind.Array)
                {
                    foreach (var image in images.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String))
                    {
                        Classify(folder, folder, rel, Join(rel, name), image.GetString() ?? string.Empty, needed, issues);
                    }
                }
            }
        }
        catch (JsonException)
        {
            issues.Add(new ExportIssue(ExportSeverity.Incomplete, "ChunksUnreadable",
                Loc.T("A line of the chunks is not valid JSON (line {0}).", line), Join(rel, name)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            issues.Add(new ExportIssue(ExportSeverity.Incomplete, "FileUnreadable", Loc.T("A file could not be read."), Join(rel, name)));
        }
    }

    // ---- local paths in the text ----

    /// <summary>Warns when the text that is copied holds the path of the output folder or of the user's folder. The text itself is
    /// copied as it is: this is not an anonymization.</summary>
    private static void ScanForLocalPaths(string root, string rel, string name, string text, List<ExportIssue> issues)
    {
        {
            var needles = new List<string> { root, root.Replace("\\", "\\\\", StringComparison.Ordinal), root.Replace('\\', '/') };
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (profile.Length > 3)
            {
                needles.Add(profile);
                needles.Add(profile.Replace("\\", "\\\\", StringComparison.Ordinal));
                needles.Add(profile.Replace('\\', '/'));
            }

            if (needles.Any(n => text.Contains(n, StringComparison.OrdinalIgnoreCase)))
            {
                issues.Add(new ExportIssue(ExportSeverity.Notice, "LocalPathInContent",
                    Loc.T("The text holds a path of this PC. The text is copied as it is."), Join(rel, name)));
            }
        }
    }
}
