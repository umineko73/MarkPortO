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

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using MarkPortO.Core.Export;
using MarkPortO.Core.Jobs;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Tests.Fixtures;

namespace MarkPortO.Core.Tests.Export;

/// <summary>The export of a finished output to a new folder or ZIP (FR-230..FR-240).</summary>
public sealed class PortableExporterTests : IDisposable
{
    private readonly TempDir _dir = new("export");

    public void Dispose() => _dir.Dispose();

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    private static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private string Out => _dir.Combine("out");

    /// <summary>An output as the conversion makes it: the state, a log, the record with full paths, the Markdown, the pictures, the chunks.</summary>
    private string MakeDocument(string name = "設計書 (案)", string[]? extra = null, string status = "completed", string? folder = null,
        string markdownText = "")
    {
        var docFolder = folder ?? Path.Combine(Out, name);
        Directory.CreateDirectory(Path.Combine(docFolder, "images"));
        Directory.CreateDirectory(Path.Combine(docFolder, "pictures"));
        File.WriteAllBytes(Path.Combine(docFolder, "images", "page-001.png"), Png);
        File.WriteAllBytes(Path.Combine(docFolder, "images", "page-002.png"), [.. Png, 9]);
        File.WriteAllBytes(Path.Combine(docFolder, "pictures", "page-001-1.png"), [.. Png, 7]);
        File.WriteAllBytes(Path.Combine(docFolder, "pictures", "unused.png"), [.. Png, 8]);
        var md = $"# {name}\n\n![図](pictures/page-001-1.png)\n\n<!-- page-image: images/page-001.png -->\n\n"
            + "[web](https://example.com/a.png) と `![x](nothing.png)` と\n\n```\n![y](also-nothing.png)\n```\n\n"
            + "$\\{x\\}$ <table><tr><td>a</td></tr></table>\n" + markdownText;
        File.WriteAllText(Path.Combine(docFolder, name + ".md"), md);
        File.WriteAllText(Path.Combine(docFolder, name + "_vlm.md"), "vlm text\n");
        File.WriteAllText(Path.Combine(docFolder, name + ".log"), "C:\\Users\\someone\\secret.docx\n");
        File.WriteAllText(Path.Combine(docFolder, name + "_chunks.jsonl"),
            JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["schemaVersion"] = 1, ["id"] = "c0001", ["source"] = name + ".docx", ["path"] = name + ".docx",
                ["markdown"] = name + ".md", ["pageImages"] = new[] { "images/page-001.png" }, ["text"] = "a",
            }) + "\n");
        File.WriteAllText(Path.Combine(docFolder, "notes.txt"), "not a product of the conversion");
        foreach (var file in extra ?? [])
        {
            File.WriteAllText(Path.Combine(docFolder, file), "x");
        }

        var record = new Dictionary<string, object?>
        {
            ["schemaVersion"] = 1,
            ["app"] = "MarkPortO 0.4.14",
            ["source"] = new Dictionary<string, object?>
            {
                ["path"] = @"C:\Users\someone\Documents\" + name + ".docx", ["relativePath"] = name + ".docx", ["kind"] = "docx",
                ["size"] = 100, ["lastWriteTime"] = "2026-01-01T00:00:00Z",
            },
            ["outputRoot"] = Out, ["jobId"] = Guid.NewGuid().ToString("D"), ["docId"] = "d0001",
            ["status"] = status, ["steps"] = new { step1 = "done" }, ["pages"] = new { total = 2 },
            ["error"] = status == "failed" ? new { step = "step1", message = @"cannot open C:\Users\someone\a.docx key=sk-123" } : null,
            ["warnings"] = 1,
            ["files"] = new Dictionary<string, object?>
            {
                ["markdown"] = new[] { name + ".md" }, ["vlm"] = new[] { name + "_vlm.md" }, ["chunks"] = new[] { name + "_chunks.jsonl" },
                ["log"] = name + ".log", ["sheets"] = null,
            },
            ["conditions"] = new Dictionary<string, object?>
            {
                ["engine"] = "libreoffice", ["dpi"] = 150, ["step3"] = false, ["chunks"] = true, ["tableStyle"] = "html",
                ["mathStyle"] = "latex", ["chunkTokenBudget"] = 100, ["extractor"] = @"my tool",
                ["promptNames"] = new { docx = "private prompt name" },
                ["step3Connection"] = new { kind = "openai", model = "m" },
                ["markdownLanguage"] = @"C:\Users\someone\lang",
            },
        };
        File.WriteAllText(Path.Combine(docFolder, "conversion.json"), JsonSerializer.Serialize(record, Json));

        Directory.CreateDirectory(Path.Combine(Out, ".markporto", "jobs"));
        File.WriteAllText(Path.Combine(Out, ".markporto", "state-secret.txt"), "state");
        return docFolder;
    }

    private static PortableExportRequest Request(string source, string destination, bool zip = false, bool allow = false) =>
        new(source, destination, zip, AllowIncomplete: allow);

    private string Dest(string name = "copy") => _dir.Combine(name);

    [Fact]
    public void AChangedReferenceAfterPlanning_IsNotExportedAsComplete()
    {
        var folder = MakeDocument("sample");
        var plan = PortableExporter.Plan(Request(Out, Dest()));
        Assert.True(plan.CanExecute);
        var markdown = Path.Combine(folder, "sample.md");
        File.WriteAllText(markdown, File.ReadAllText(markdown).Replace("page-001-1.png", "page-999-9.png", StringComparison.Ordinal));

        var result = PortableExporter.Execute(plan);

        Assert.False(result.Success);
        Assert.False(Directory.Exists(Dest()));
    }

    [Fact]
    public void ARecordCannotDesignateAnOriginalDocumentAsMarkdown()
    {
        var folder = MakeDocument("sample", extra: ["private.docx"]);
        var record = Path.Combine(folder, "conversion.json");
        File.WriteAllText(record, File.ReadAllText(record).Replace("\"markdown\":[\"sample.md\"]",
            "\"markdown\":[\"sample.md\",\"private.docx\"]", StringComparison.Ordinal));

        var plan = PortableExporter.Plan(Request(Out, Dest()));

        Assert.DoesNotContain(plan.Files, f => f.Path.EndsWith("private.docx", StringComparison.Ordinal));
        Assert.True(plan.IsIncomplete || plan.IsBlocked);
    }

    [Fact]
    public void AReferenceStyleImage_IsIncludedInTheExportPlan()
    {
        var folder = MakeDocument("sample", markdownText: "\n![extra][asset]\n\n[asset]: pictures/reference.png\n");
        File.WriteAllBytes(Path.Combine(folder, "pictures", "reference.png"), Png);

        var plan = PortableExporter.Plan(Request(Out, Dest()));

        Assert.True(plan.CanExecute);
        Assert.Contains(plan.Files, f => f.Path.EndsWith("pictures/reference.png", StringComparison.Ordinal));
    }

    private static Dictionary<string, string> HashTree(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).ToDictionary(
            f => Path.GetRelativePath(root, f).Replace('\\', '/'),
            f => System.Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))) + "|" + File.GetLastWriteTimeUtc(f).Ticks);

    [Fact]
    public void ThePlan_ListsTheAllowedKinds_AndLeavesTheRestOut()
    {
        MakeDocument();

        var plan = PortableExporter.Plan(Request(Out, Dest()));

        Assert.True(plan.CanExecute);
        var paths = plan.Files.Select(f => f.Path).ToList();
        Assert.Equal(
            ["設計書 (案)/images/page-001.png", "設計書 (案)/pictures/page-001-1.png", "設計書 (案)/設計書 (案).md",
                "設計書 (案)/設計書 (案)_chunks.jsonl", "設計書 (案)/設計書 (案)_vlm.md"],
            paths.Order(StringComparer.Ordinal).ToList());
        Assert.DoesNotContain(paths, p => p.EndsWith(".log") || p.EndsWith("conversion.json") || p.Contains(".markporto") || p.EndsWith("notes.txt"));
        Assert.DoesNotContain(paths, p => p.EndsWith("unused.png") || p.EndsWith("page-002.png"));
        Assert.Equal(5, plan.LeftOut); // the log, the record, notes, page-002 and the picture that nothing refers to
    }

    [Fact]
    public void AnExport_CopiesTheFilesAsTheyAre_AndLeavesTheOutputAndItsStateUntouched()
    {
        MakeDocument();
        var before = HashTree(Out);
        var plan = PortableExporter.Plan(Request(Out, Dest()));

        var result = PortableExporter.Execute(plan);

        Assert.True(result.Success, result.Error);
        Assert.Equal(before, HashTree(Out));
        foreach (var file in plan.Files)
        {
            var copied = Path.Combine(result.Destination!, file.Path.Replace('/', Path.DirectorySeparatorChar));
            Assert.Equal(File.ReadAllBytes(file.SourceFullPath), File.ReadAllBytes(copied));
        }

        Assert.Equal(plan.Files.Count + 1, Directory.EnumerateFiles(result.Destination!, "*", SearchOption.AllDirectories).Count());
        NothingOfTheWritingIsLeft();
        NothingOfTheWritingIsLeft();
    }

    [Fact]
    public void TheRelativeReferences_AndTheChunks_StillFitInTheCopy()
    {
        MakeDocument();
        var result = PortableExporter.Execute(PortableExporter.Plan(Request(Out, Dest())));
        Assert.True(result.Success, result.Error);

        var folder = Path.Combine(result.Destination!, "設計書 (案)");
        Assert.True(File.Exists(Path.Combine(folder, "pictures", "page-001-1.png")));
        Assert.True(File.Exists(Path.Combine(folder, "images", "page-001.png")));
        foreach (var line in File.ReadLines(Path.Combine(folder, "設計書 (案)_chunks.jsonl")))
        {
            using var json = JsonDocument.Parse(line);
            Assert.True(File.Exists(Path.Combine(folder, json.RootElement.GetProperty("markdown").GetString()!)));
            foreach (var image in json.RootElement.GetProperty("pageImages").EnumerateArray())
            {
                Assert.True(File.Exists(Path.Combine(folder, image.GetString()!)));
            }
        }

        // the manifest and the files agree: every file listed is there with its size and hash, and nothing else is there
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(result.Destination!, PortableExporter.ManifestFileName)));
        var listed = new List<string>();
        foreach (var document in manifest.RootElement.GetProperty("documents").EnumerateArray())
        {
            foreach (var file in document.GetProperty("files").EnumerateArray())
            {
                var path = file.GetProperty("path").GetString()!;
                listed.Add(path);
                var bytes = File.ReadAllBytes(Path.Combine(result.Destination!, path));
                Assert.Equal(bytes.Length, file.GetProperty("size").GetInt64());
                Assert.Equal(System.Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), file.GetProperty("sha256").GetString());
            }
        }

        var present = Directory.EnumerateFiles(result.Destination!, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(result.Destination!, f).Replace('\\', '/')).Where(f => f != PortableExporter.ManifestFileName);
        Assert.Equal(present.Order(StringComparer.Ordinal), listed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void TheManifest_HoldsOnlyAllowedItems_NoPathOfThisPc_NoKey_NoMessage()
    {
        MakeDocument(status: "failed");
        var plan = PortableExporter.Plan(Request(Out, Dest(), allow: true));
        var result = PortableExporter.Execute(plan);
        Assert.True(result.Success, result.Error);

        var text = File.ReadAllText(Path.Combine(result.Destination!, PortableExporter.ManifestFileName));
        Assert.DoesNotContain("someone", text);
        Assert.DoesNotContain(@"C:\", text);
        Assert.DoesNotContain("C:/", text);
        Assert.DoesNotContain("sk-123", text);
        Assert.DoesNotContain(_dir.Path, text.Replace("\\\\", "\\"));
        Assert.DoesNotContain(Environment.UserName, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("private prompt name", text);
        Assert.DoesNotContain("my tool", text);
        Assert.DoesNotContain("jobId", text);
        Assert.DoesNotContain("outputRoot", text);

        using var json = JsonDocument.Parse(text);
        var allowed = new HashSet<string>
        {
            "schemaVersion", "kind", "app", "exportedAt", "complete", "canResume", "note", "documents", "problems", "folder", "source", "status",
            "hadRecord", "pages", "warnings", "failedStep", "conditions", "files", "path", "role", "size", "sha256", "code", "file",
            "engine", "dpi", "step3", "chunks", "tableStyle", "mathStyle", "chunkTokenBudget",
        };
        var keys = new HashSet<string>();
        void Walk(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in e.EnumerateObject())
                {
                    keys.Add(property.Name);
                    Walk(property.Value);
                }
            }
            else if (e.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in e.EnumerateArray())
                {
                    Walk(item);
                }
            }
        }

        Walk(json.RootElement);
        Assert.Empty(keys.Except(allowed));
        Assert.False(json.RootElement.GetProperty("complete").GetBoolean());
        Assert.False(json.RootElement.GetProperty("canResume").GetBoolean());
        Assert.Equal("failed", json.RootElement.GetProperty("documents")[0].GetProperty("status").GetString());
        Assert.Equal("step1", json.RootElement.GetProperty("documents")[0].GetProperty("failedStep").GetString());
        Assert.Equal("latex", json.RootElement.GetProperty("documents")[0].GetProperty("conditions").GetProperty("mathStyle").GetString());
    }

    [Fact]
    public void ADestinationThatExists_IsNeverReplaced_ItGetsANumber()
    {
        MakeDocument();
        Directory.CreateDirectory(Dest());
        File.WriteAllText(Path.Combine(Dest(), "mine.txt"), "mine");

        var result = PortableExporter.Execute(PortableExporter.Plan(Request(Out, Dest())));

        Assert.True(result.Success, result.Error);
        Assert.Equal(Dest() + " (2)", result.Destination);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(Dest(), "mine.txt")));
        Assert.Single(Directory.EnumerateFiles(Dest()));
    }

    [Fact]
    public void AZip_HasTheSameFiles_AndAnExistingZipIsKept()
    {
        MakeDocument();
        var zip = _dir.Combine("out.zip");
        File.WriteAllText(zip, "an earlier one");

        var plan = PortableExporter.Plan(Request(Out, zip, zip: true));
        var result = PortableExporter.Execute(plan);

        Assert.True(result.Success, result.Error);
        Assert.Equal("an earlier one", File.ReadAllText(zip));
        Assert.Equal(_dir.Combine("out (2).zip"), result.Destination);
        using var archive = ZipFile.OpenRead(result.Destination!);
        var names = archive.Entries.Select(e => e.FullName).ToList();
        Assert.All(names, n => Assert.StartsWith("out (2)/", n));
        Assert.Contains("out (2)/" + PortableExporter.ManifestFileName, names);
        foreach (var file in plan.Files)
        {
            using var stream = archive.GetEntry("out (2)/" + file.Path)!.Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            Assert.Equal(File.ReadAllBytes(file.SourceFullPath), memory.ToArray());
        }
    }

    [Theory]
    [InlineData("inside")]
    [InlineData("same")]
    [InlineData("parent")]
    public void ADestinationInsideTheOutput_OrAroundIt_IsBlocked(string where)
    {
        MakeDocument();
        var destination = where switch
        {
            "inside" => Path.Combine(Out, "backup"),
            "same" => Out,
            _ => _dir.Path,
        };

        var plan = PortableExporter.Plan(Request(Out, destination));

        Assert.True(plan.IsBlocked);
        Assert.Contains(plan.Issues, i => i.Code == "DestinationOverlapsSource");
        Assert.False(plan.CanExecute);
        Assert.False(Directory.Exists(Path.Combine(Out, "backup")));
    }

    [Fact]
    public void ADestinationThatReachesTheOutputThroughAJunction_IsBlocked()
    {
        MakeDocument();
        var junction = _dir.Combine("link");
        if (!TryJunction(junction, Out))
        {
            return; // junctions cannot be made here
        }

        var plan = PortableExporter.Plan(Request(Out, Path.Combine(junction, "copy")));

        Assert.True(plan.IsBlocked);
        Assert.Contains(plan.Issues, i => i.Code == "DestinationOverlapsSource");
    }

    [Fact]
    public void ALinkInTheOutput_IsNotFollowed_AndAPictureReachedThroughItIsReported()
    {
        var folder = MakeDocument(markdownText: "\n![l](linked/x.png)\n");
        var outside = _dir.Combine("elsewhere");
        Directory.CreateDirectory(outside);
        File.WriteAllBytes(Path.Combine(outside, "x.png"), Png);
        if (!TryJunction(Path.Combine(folder, "linked"), outside))
        {
            return;
        }

        var plan = PortableExporter.Plan(Request(Out, Dest()));

        Assert.Contains(plan.Issues, i => i.Code == "ReferenceLink");
        Assert.DoesNotContain(plan.Files, f => f.Path.Contains("linked"));
        Assert.False(plan.CanExecute);
    }

    [Fact]
    public void ALinkedFolderOutsideTheDocuments_IsLeftOut()
    {
        MakeDocument();
        var outside = _dir.Combine("elsewhere");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "other.md"), "# other");
        if (!TryJunction(Path.Combine(Out, "linked"), outside))
        {
            return;
        }

        var plan = PortableExporter.Plan(Request(Out, Dest()));

        Assert.DoesNotContain(plan.Files, f => f.Path.Contains("other.md"));
        Assert.Contains(plan.Issues, i => i.Code == "LinkSkipped");
        Assert.True(plan.CanExecute);
    }

    [Fact]
    public void AMissingPicture_IsAnIncompleteExport_NotASuccess()
    {
        var folder = MakeDocument();
        File.Delete(Path.Combine(folder, "pictures", "page-001-1.png"));

        var plan = PortableExporter.Plan(Request(Out, Dest()));

        Assert.Contains(plan.Issues, i => i.Code == "ReferenceMissing" && i.Severity == ExportSeverity.Incomplete);
        Assert.False(plan.CanExecute);
        var refused = PortableExporter.Execute(plan);
        Assert.False(refused.Success);
        Assert.False(Directory.Exists(Dest()));

        var allowed = PortableExporter.Execute(PortableExporter.Plan(Request(Out, Dest(), allow: true)));
        Assert.True(allowed.Success, allowed.Error);
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(allowed.Destination!, PortableExporter.ManifestFileName)));
        Assert.False(manifest.RootElement.GetProperty("complete").GetBoolean());
        Assert.Contains(manifest.RootElement.GetProperty("problems").EnumerateArray(), p => p.GetProperty("code").GetString() == "ReferenceMissing");
    }

    [Theory]
    [InlineData("![a](C:\\Users\\x\\a.png)", "ReferenceAbsolute")]
    [InlineData("![a](file:///C:/Users/x/a.png)", "ReferenceAbsolute")]
    [InlineData("![a](/etc/a.png)", "ReferenceAbsolute")]
    [InlineData("![a](../other/a.png)", "ReferenceOutside")]
    [InlineData("![a](images/../../a.png)", "ReferenceOutside")]
    [InlineData("<img src=\"nope.png\">", "ReferenceMissing")]
    public void AReferenceThatDoesNotStayInTheDocument_IsReported(string markdown, string code)
    {
        MakeDocument(markdownText: "\n" + markdown + "\n");

        var plan = PortableExporter.Plan(Request(Out, Dest()));

        Assert.Contains(plan.Issues, i => i.Code == code);
        Assert.False(plan.CanExecute);
    }

    [Fact]
    public void ALinkToTheOutside_AndToTheOriginal_AreNotFetchedAndNotCopied()
    {
        var folder = MakeDocument(markdownText: "\n[原本](設計書.docx) [web](http://example.com/x.png) [mail](mailto:a@b) [here](#top)\n");
        File.WriteAllBytes(Path.Combine(folder, "設計書.docx"), [1, 2, 3]);

        var plan = PortableExporter.Plan(Request(Out, Dest()));

        Assert.True(plan.CanExecute);
        Assert.DoesNotContain(plan.Files, f => f.Path.EndsWith(".docx"));
        Assert.Contains(plan.Issues, i => i.Code == "ReferenceNotCopied");
    }

    [Fact]
    public void ANameInTheRecordThatLeavesTheFolder_IsNotUsed()
    {
        var folder = MakeDocument();
        File.WriteAllText(Path.Combine(_dir.Path, "secret.md"), "do not take");
        var path = Path.Combine(folder, "conversion.json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"markdown\":[\"設計書 (案).md\"]", "\"markdown\":[\"../../secret.md\",\"設計書 (案).md\"]"));

        var plan = PortableExporter.Plan(Request(Out, Dest()));

        Assert.Contains(plan.Issues, i => i.Code == "RecordNameInvalid");
        Assert.DoesNotContain(plan.Files, f => f.Path.Contains("secret"));
        Assert.DoesNotContain(plan.Files, f => f.SourceFullPath.EndsWith("secret.md"));
    }

    [Fact]
    public void AStop_LeavesNothingThatLooksLikeAnExport_AndTheOutputIsKept()
    {
        MakeDocument();
        var before = HashTree(Out);
        using var cts = new CancellationTokenSource();
        var plan = PortableExporter.Plan(Request(Out, Dest()));

        var result = PortableExporter.Execute(plan, new Progress1(() => cts.Cancel()), cts.Token);

        Assert.False(result.Success);
        Assert.True(result.Cancelled);
        Assert.False(Directory.Exists(Dest()));
        NothingOfTheWritingIsLeft();
        Assert.Equal(before, HashTree(Out));
    }

    [Fact]
    public void AFileThatCannotBeRead_FailsTheExport_AndLeavesNothing()
    {
        var folder = MakeDocument();
        var before = HashTree(Out);
        using var hold = new FileStream(Path.Combine(folder, "images", "page-001.png"), FileMode.Open, FileAccess.Read, FileShare.None);
        var plan = PortableExporter.Plan(Request(Out, Dest()));

        var result = PortableExporter.Execute(plan);

        Assert.False(result.Success);
        Assert.False(Directory.Exists(Dest()));
        NothingOfTheWritingIsLeft();
        hold.Dispose();
        Assert.Equal(before, HashTree(Out));
    }

    [Fact]
    public void AZipThatCannotBeWritten_LeavesNothing()
    {
        MakeDocument();
        var folder = Path.Combine(Out, "設計書 (案)");
        using var hold = new FileStream(Path.Combine(folder, "pictures", "page-001-1.png"), FileMode.Open, FileAccess.Read, FileShare.None);

        var result = PortableExporter.Execute(PortableExporter.Plan(Request(Out, _dir.Combine("x.zip"), zip: true)));

        Assert.False(result.Success);
        Assert.False(File.Exists(_dir.Combine("x.zip")));
        NothingOfTheWritingIsLeft();
    }

    [Fact]
    public void ARunningConversion_BlocksTheExport()
    {
        MakeDocument();
        var store = new StateStore(Out);
        var job = new JobState { JobId = Guid.NewGuid(), OutputRoot = Out, Status = JobStatus.Running };
        store.SaveJob(job);
        using var held = store.TryAcquireLock(job.JobId);
        Assert.NotNull(held);

        var plan = PortableExporter.Plan(Request(Out, Dest()));

        Assert.Contains(plan.Issues, i => i.Code == "ConversionRunning");
        Assert.False(plan.CanExecute);
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("interrupted")]
    [InlineData("running")]
    public void ADocumentThatIsNotFinished_IsIncomplete(string status)
    {
        MakeDocument(status: status);

        var plan = PortableExporter.Plan(Request(Out, Dest()));

        Assert.Contains(plan.Issues, i => i.Code == "DocumentNotFinished");
        Assert.False(plan.CanExecute);
    }

    [Fact]
    public void AnOutputFromBeforeTheRecord_IsFoundByTheNamesOfItsFiles()
    {
        var folder = MakeDocument();
        File.Delete(Path.Combine(folder, "conversion.json"));

        var plan = PortableExporter.Plan(Request(Out, Dest()));
        var result = PortableExporter.Execute(plan);

        Assert.True(result.Success, result.Error);
        Assert.False(plan.Documents[0].HasRecord);
        Assert.Contains(plan.Files, f => f.Path.EndsWith("設計書 (案).md"));
        Assert.Contains(plan.Files, f => f.Path.EndsWith("_chunks.jsonl"));
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(result.Destination!, PortableExporter.ManifestFileName)));
        Assert.False(manifest.RootElement.GetProperty("documents")[0].GetProperty("hadRecord").GetBoolean());
    }

    [Fact]
    public void TheChunksAndTheVlmFile_CanBeLeftOut()
    {
        MakeDocument();

        var plan = PortableExporter.Plan(Request(Out, Dest()) with { IncludeChunks = false, IncludeVlm = false });

        Assert.DoesNotContain(plan.Files, f => f.Role is "chunks" or "vlm");
        Assert.True(plan.CanExecute);
    }

    [Fact]
    public void ASheetOutput_AndANestedFolderLayout_KeepTheirPlaces()
    {
        var nested = Path.Combine(Out, "sub folder", "表 ①");
        var folder = MakeDocument("book", folder: nested);
        File.Move(Path.Combine(folder, "book.md"), Path.Combine(folder, "book_シート1.md"));
        File.Move(Path.Combine(folder, "book_chunks.jsonl"), Path.Combine(folder, "book_シート1_chunks.jsonl"));
        var chunks = Path.Combine(folder, "book_シート1_chunks.jsonl");
        File.WriteAllText(chunks, File.ReadAllText(chunks).Replace("\"markdown\":\"book.md\"", "\"markdown\":\"book_シート1.md\""));
        var record = Path.Combine(folder, "conversion.json");
        File.WriteAllText(record, File.ReadAllText(record).Replace("\"book.md\"", "\"book_シート1.md\"").Replace("\"book_chunks.jsonl\"", "\"book_シート1_chunks.jsonl\""));

        var result = PortableExporter.Execute(PortableExporter.Plan(Request(Out, Dest())));

        Assert.True(result.Success, result.Error);
        Assert.True(File.Exists(Path.Combine(result.Destination!, "sub folder", "表 ①", "book_シート1.md")));
        Assert.True(File.Exists(Path.Combine(result.Destination!, "sub folder", "表 ①", "book_シート1_chunks.jsonl")));
    }

    [Fact]
    public void TheTextWithAnHtmlTableAndLatex_IsCopiedByteForByte()
    {
        MakeDocument(markdownText: "\n<table><tr><td>$\\begin{matrix} a & b \\\\ c & d \\end{matrix}$</td></tr></table>\n");
        var source = File.ReadAllBytes(Path.Combine(Out, "設計書 (案)", "設計書 (案).md"));

        var result = PortableExporter.Execute(PortableExporter.Plan(Request(Out, Dest())));

        Assert.True(result.Success, result.Error);
        Assert.Equal(source, File.ReadAllBytes(Path.Combine(result.Destination!, "設計書 (案)", "設計書 (案).md")));
    }

    [Fact]
    public void ThePathOfThisPcInTheText_IsToldAndNotRemoved()
    {
        var folder = MakeDocument(markdownText: "\nsaved at " + Out + "\\x\n");

        var plan = PortableExporter.Plan(Request(Out, Dest()));

        Assert.Contains(plan.Issues, i => i.Code == "LocalPathInContent" && i.Severity == ExportSeverity.Notice);
        Assert.True(plan.CanExecute);
        Assert.Contains(Out, File.ReadAllText(Path.Combine(folder, "設計書 (案).md")));
    }

    [Fact]
    public void ANothingToExport_FolderIsBlocked()
    {
        Directory.CreateDirectory(Out);

        var plan = PortableExporter.Plan(Request(Out, Dest()));

        Assert.Contains(plan.Issues, i => i.Code == "NothingToExport");
        Assert.False(plan.CanExecute);
    }

    [Fact]
    public void AMissingOutputFolder_IsBlocked()
    {
        var plan = PortableExporter.Plan(Request(_dir.Combine("nope"), Dest()));

        Assert.Contains(plan.Issues, i => i.Code == "SourceMissing");
    }

    [Fact]
    public void AStrayMarkdownFileAtTheRootOfAnOutput_DoesNotHideTheDocuments()
    {
        MakeDocument();
        File.WriteAllText(Path.Combine(Out, "README.md"), "# stray");

        var plan = PortableExporter.Plan(Request(Out, Dest()));

        Assert.Contains(plan.Files, f => f.Path == "設計書 (案)/設計書 (案).md");
        Assert.DoesNotContain(plan.Files, f => f.Path == "README.md");
    }

    [Fact]
    public void TheFolderOfOneDocument_CanBeExportedOnItsOwn()
    {
        var folder = MakeDocument();

        var plan = PortableExporter.Plan(Request(folder, Dest()));
        var result = PortableExporter.Execute(plan);

        Assert.True(result.Success, result.Error);
        Assert.Contains(plan.Files, f => f.Path == "設計書 (案).md");
        Assert.True(File.Exists(Path.Combine(result.Destination!, "pictures", "page-001-1.png")));
    }

    [Fact]
    public void ATextThatChangedToTheSameSizeAndTime_IsNotExported_BecauseItsHashIsNotThePlanned()
    {
        var folder = MakeDocument("sample");
        var plan = PortableExporter.Plan(Request(Out, Dest()));
        var markdown = Path.Combine(folder, "sample.md");
        var time = File.GetLastWriteTimeUtc(markdown);
        File.WriteAllText(markdown, File.ReadAllText(markdown).Replace("page-001-1.png", "page-999-9.png", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(markdown, time);

        var result = PortableExporter.Execute(plan);

        Assert.False(result.Success);
        Assert.False(Directory.Exists(Dest()));
    }

    [Fact]
    public void APictureThatWasTouchedAfterPlanning_IsNotExported()
    {
        var folder = MakeDocument("sample");
        var plan = PortableExporter.Plan(Request(Out, Dest()));
        File.SetLastWriteTimeUtc(Path.Combine(folder, "pictures", "page-001-1.png"), DateTime.UtcNow.AddHours(-5));

        Assert.False(PortableExporter.Execute(plan).Success);
        Assert.False(Directory.Exists(Dest()));
    }

    [Fact]
    public void ANewFileOrALinkAfterPlanning_IsNotTakenIn_AndTheStalePlanIsNotUsed()
    {
        var folder = MakeDocument("sample");
        var plan = PortableExporter.Plan(Request(Out, Dest()));
        var outside = _dir.Combine("elsewhere");
        Directory.CreateDirectory(outside);
        File.WriteAllBytes(Path.Combine(outside, "page-001-1.png"), Png);
        Directory.Delete(Path.Combine(folder, "pictures"), recursive: true);
        if (!TryJunction(Path.Combine(folder, "pictures"), outside))
        {
            return;
        }

        var result = PortableExporter.Execute(plan);

        Assert.False(result.Success);
        Assert.False(Directory.Exists(Dest()));
    }

    [Theory]
    [InlineData("vlm", "private.docx")]
    [InlineData("chunks", "secret.txt")]
    [InlineData("markdown", "sample_vlm.md")]
    [InlineData("markdown", "conversion.json")]
    [InlineData("vlm", "sample.md")]
    public void TheRecordCannotNameAFileOfAnotherKindForARole(string role, string name)
    {
        var folder = MakeDocument("sample", extra: ["private.docx", "secret.txt"]);
        var record = Path.Combine(folder, "conversion.json");
        var text = File.ReadAllText(record);
        var marker = "\"" + role + "\":[";
        File.WriteAllText(record, text.Replace(marker, marker + "\"" + name + "\",", StringComparison.Ordinal));

        var plan = PortableExporter.Plan(Request(Out, Dest()));

        Assert.Contains(plan.Issues, i => i.Code == "RecordNameInvalid");
        Assert.True(plan.IsIncomplete);
        Assert.False(plan.CanExecute);
        Assert.DoesNotContain(plan.Files, f => f.Role == role && f.Path.EndsWith("/" + name, StringComparison.Ordinal)
            && !RoleEndings[role](name));
    }

    private static readonly Dictionary<string, Func<string, bool>> RoleEndings = new()
    {
        ["markdown"] = n => n.EndsWith(".md") && !n.EndsWith("_vlm.md"),
        ["vlm"] = n => n.EndsWith("_vlm.md"),
        ["chunks"] = n => n.EndsWith("_chunks.jsonl"),
    };

    [Theory]
    [InlineData("![a][b]\n\n[b]: pictures/ref.png")]
    [InlineData("![b]\n\n[b]: pictures/ref.png")]
    [InlineData("![a](<pictures/ref.png>)")]
    [InlineData("![a](pictures/ref.png \"title\")")]
    [InlineData("![a](pictures/ref.png 'title')")]
    [InlineData("[![a](pictures/ref.png)](https://example.com)")]
    [InlineData("| a |\n|---|\n| ![x](pictures/ref.png) |")]
    [InlineData("<img src='pictures/ref.png' alt='x'>")]
    [InlineData("<p><img alt=\"x\" src=\"pictures/ref.png\"></p>")]
    [InlineData("<img src=pictures/ref.png>")]
    [InlineData("![a](pictures/r%65f.png)")]
    [InlineData("![a\\]b](pictures/ref.png)")]
    public void AValidReferenceToAPicture_IsFound(string markdown)
    {
        var folder = MakeDocument("sample", markdownText: "\n" + markdown + "\n");
        File.WriteAllBytes(Path.Combine(folder, "pictures", "ref.png"), Png);

        var plan = PortableExporter.Plan(Request(Out, Dest()));

        Assert.Contains(plan.Files, f => f.Path.EndsWith("pictures/ref.png", StringComparison.Ordinal));
    }

    [Fact]
    public void AReferenceWithASpace_IsFound_AndAMissingOneInTheSameStyleIsReported()
    {
        var folder = MakeDocument("sample", markdownText: "\n![a](<pictures/with space.png>) ![b](pictures/gone%20x.png)\n");
        File.WriteAllBytes(Path.Combine(folder, "pictures", "with space.png"), Png);

        var plan = PortableExporter.Plan(Request(Out, Dest()));

        Assert.Contains(plan.Files, f => f.Path.EndsWith("pictures/with space.png", StringComparison.Ordinal));
        Assert.Contains(plan.Issues, i => i.Code == "ReferenceMissing");
    }

    [Theory]
    [InlineData("```\n![a](pictures/nope.png)\n```")]
    [InlineData("~~~md\n![a](pictures/nope.png)\n~~~")]
    [InlineData("`![a](pictures/nope.png)`")]
    [InlineData("    ![a](pictures/nope.png)")]
    [InlineData("``<img src='pictures/nope.png'>``")]
    [InlineData("[unused]: pictures/nope.png")]
    public void ACodeExample_AndAnUnusedDefinition_AreNotReferences(string markdown)
    {
        MakeDocument("sample", markdownText: "\ntext\n\n" + markdown + "\n");

        var plan = PortableExporter.Plan(Request(Out, Dest()));

        Assert.DoesNotContain(plan.Issues, i => i.Code is "ReferenceMissing" or "ReferenceOutside" or "ReferenceAbsolute");
        Assert.True(plan.CanExecute);
    }

    [Fact]
    public void AFileTooLargeToCheck_IsIncomplete_NotAComplete()
    {
        var folder = MakeDocument("sample");
        using (var big = new FileStream(Path.Combine(folder, "sample.md"), FileMode.Append))
        {
            big.SetLength(70L * 1024 * 1024);
        }

        var plan = PortableExporter.Plan(Request(Out, Dest()));

        Assert.Contains(plan.Issues, i => i.Code == "TooLargeToScan" && i.Severity == ExportSeverity.Incomplete);
        Assert.False(plan.CanExecute);
    }

    [Fact]
    public void ALinkedFolderInADocument_IsOneThingLeftOut_AndWhatIsBehindItIsNotCounted()
    {
        var folder = MakeDocument("sample");
        var outside = _dir.Combine("elsewhere");
        Directory.CreateDirectory(outside);
        for (var i = 0; i < 7; i++)
        {
            File.WriteAllText(Path.Combine(outside, i + ".txt"), "x");
        }

        if (!TryJunction(Path.Combine(folder, "linked"), outside))
        {
            return;
        }

        var plan = PortableExporter.Plan(Request(Out, Dest()));

        Assert.Equal(6, plan.LeftOut); // the five of the document and the link
    }

    [Fact]
    public void WhenTheTemporaryItemCannotBeRemoved_TheResultSaysItRemains()
    {
        MakeDocument();
        var plan = PortableExporter.Plan(Request(Out, Dest()));
        using var cts = new CancellationTokenSource();
        FileStream? held = null;
        var progress = new Progress1(() =>
        {
            if (held is null)
            {
                var staging = Directory.EnumerateDirectories(_dir.Path, ".*.mptmp").First();
                var file = Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories).First();
                held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
                cts.Cancel();
            }
        });

        var result = PortableExporter.Execute(plan, progress, cts.Token);
        var remaining = Directory.EnumerateDirectories(_dir.Path, ".*.mptmp").ToList();
        held?.Dispose();

        Assert.False(result.Success);
        Assert.NotEmpty(remaining);
        Assert.Contains(".mptmp", result.Error);
        Assert.DoesNotContain("Nothing was left", result.Error ?? string.Empty);
        foreach (var directory in remaining)
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private void NothingOfTheWritingIsLeft() =>
        Assert.Empty(Directory.EnumerateFileSystemEntries(_dir.Path, "*.mptmp"));

    private sealed class Progress1(Action onFirst) : IProgress<ExportProgress>
    {
        public void Report(ExportProgress value) => onFirst();
    }

    private static bool TryJunction(string link, string target)
    {
        try
        {
            var info = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
            {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            using var process = System.Diagnostics.Process.Start(info)!;
            process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0 && Directory.Exists(link);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
}
