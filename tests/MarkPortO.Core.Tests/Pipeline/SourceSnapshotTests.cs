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
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Ooxml;
using MarkPortO.Core.Pipeline;
using MarkPortO.Core.Tests.Fixtures;
using UglyToad.PdfPig.Content;
using static MarkPortO.Core.Tests.Convert.ConvertTestHelper;

namespace MarkPortO.Core.Tests.Pipeline;

/// <summary>An input that another program has open is converted from a copy.</summary>
public class SourceSnapshotTests
{
    // As Word and Excel hold a file.
    private static FileStream Hold(string path) => new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);

    private static string Write(TempDir dir, string name)
    {
        var path = dir.Combine(name);
        File.WriteAllText(path, "content");
        return path;
    }

    private static Task<string> Prepare(TempDir dir, string source, DocumentKind kind) =>
        SourceSnapshot.PrepareAsync(source, kind, dir.Combine("work"), CancellationToken.None, TimeSpan.FromMilliseconds(1));

    [Theory]
    [InlineData(DocumentKind.Docx)]
    [InlineData(DocumentKind.Xlsx)]
    [InlineData(DocumentKind.Pdf)]
    public async Task AFileThatNoOneHasOpen_IsReadItself(DocumentKind kind)
    {
        using var dir = new TempDir();
        var source = Write(dir, "a.bin");
        Assert.Equal(source, await Prepare(dir, source, kind));
    }

    [Fact]
    public async Task APresentation_IsAlwaysCopied()
    {
        using var dir = new TempDir();
        var source = Write(dir, "a.pptx");
        Assert.NotEqual(source, await Prepare(dir, source, DocumentKind.Pptx));
    }

    [Fact]
    public async Task AFileThatIsOpen_IsCopiedWithItsName()
    {
        using var dir = new TempDir();
        var source = Write(dir, "a.docx");
        using var holder = Hold(source);
        var copy = await Prepare(dir, source, DocumentKind.Docx);
        Assert.NotEqual(source, copy);
        Assert.Equal("a.docx", Path.GetFileName(copy));
        Assert.Equal("content", File.ReadAllText(copy));
    }

    [Fact]
    public async Task AFileThatNoOneMayRead_IsSaidToBeOpen()
    {
        using var dir = new TempDir();
        var source = Write(dir, "a.docx");
        using var holder = new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        await Assert.ThrowsAsync<InvalidDocumentException>(() => Prepare(dir, source, DocumentKind.Docx));
    }

    [Fact]
    public async Task APdfThatIsOpen_IsConverted()
    {
        using var dir = new TempDir();
        var source = PdfFactory.Create(dir.Combine("in", "a.pdf"), PageSize.A4, "One");
        var options = Options();
        options.Types = [DocumentKind.Pdf];
        options.UsePdfText = true;
        using var holder = Hold(source);
        var document = Assert.Single((await RunAsync(dir, Request(dir.Combine("out"), options, source))).Documents);
        Assert.True(document.IsDone());
        Assert.Equal(source, document.SourcePath);
        Assert.Contains("One", File.ReadAllText(Path.Combine(document.OutputFolder, "a.md")), StringComparison.Ordinal);
    }

    [LibreOfficeFact]
    public async Task AWordDocumentThatIsOpen_IsConverted()
    {
        using var dir = new TempDir();
        var source = dir.Combine("in", "a.docx");
        DocxFactory.CreatePaged(source, ["Hello"]);
        using var holder = Hold(source);
        var document = Assert.Single((await RunAsync(dir, Request(dir.Combine("out"), Options(), source))).Documents);
        Assert.True(document.IsDone());
        Assert.Contains("Hello", File.ReadAllText(Path.Combine(document.OutputFolder, "a.md")), StringComparison.Ordinal);
    }

    /// <summary>An extractor can read files beside the input: it gets the input itself, and the copy only when that cannot be read.</summary>
    [Theory]
    [InlineData("free", false)]
    [InlineData("open", true)]
    [InlineData("gone", true)]
    [InlineData("saved", true)] // since the copy was made: the page images are of the copy
    public async Task AnExtractor_GetsTheInputItself_WhenItCanBeRead(string state, bool copied)
    {
        using var dir = new TempDir();
        var source = Write(dir, "a.pptx");
        var copy = await Prepare(dir, source, DocumentKind.Pptx);
        using var holder = state == "open" ? Hold(source) : null;
        if (state == "gone")
        {
            File.Delete(source);
        }

        if (state == "saved")
        {
            File.WriteAllText(source, "another content");
        }

        Assert.Equal(copied ? copy : source, SourceSnapshot.ForExtractor(source, copy));
    }
}
