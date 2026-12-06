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

using MarkPortO.Core.Extraction;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Markdown;
using MarkPortO.Core.Tests.Fixtures;

namespace MarkPortO.Core.Tests.Extraction;

/// <summary>FR-170: the chunks of an extractor's Markdown get the pages that its page file gave, by position, and no page that is guessed.</summary>
public class ExtractorChunkPagesTests
{
    private const string Note = "> This Markdown was written by the extractor `t`. It has no page marks and no references to the page images.";

    // A document whose Markdown (note + body) is in a folder, with the pages as the spans of the body say (start, end, first, last).
    private static (DocumentRecord Document, TempDir Dir) Make(string body, (int Start, int End, int First, int Last)[]? spans, int pageCount = 4,
        string eol = "\n", Func<string, string>? written = null, int[]? deletedPages = null)
    {
        var dir = new TempDir();
        var folder = dir.Combine("out", "a");
        Directory.CreateDirectory(folder);
        body = body.Replace("\n", eol);
        var file = Note + eol + eol + body.TrimEnd() + "\n";
        File.WriteAllText(Path.Combine(folder, "a.md"), written is null ? file : written(file));
        var document = new DocumentRecord
        {
            DocId = "d0001",
            SourcePath = dir.Combine("in", "a.pdf"),
            Kind = DocumentKind.Pdf,
            OutputFolder = folder,
            MarkdownLanguage = "en",
            Extractor = "t",
            Chunks = true,
            Pages = [.. Enumerable.Range(1, pageCount).Select(i => new PageRecord { Index = i, ImageFile = $"images/page-{i:000}.png", IsDeleted = deletedPages?.Contains(i) == true })],
        };
        if (spans is not null)
        {
            var json = ExtractorPagesFileTests.Json(body, "[" + string.Join(',', spans.Select(s => s.First == s.Last
                ? $"{{\"start\":{s.Start},\"end\":{s.End},\"page\":{s.First}}}"
                : $"{{\"start\":{s.Start},\"end\":{s.End},\"firstPage\":{s.First},\"lastPage\":{s.Last}}}")) + "]");
            var (map, problem) = ExtractorPagesFile.Parse(json, body, pageCount);
            Assert.True(map is not null, problem);
            document.ExtractorPagesState = ExtractorPagesState.Used;
            document.ExtractorPages = map;
        }

        return (document, dir);
    }

    // The position of the first character of the text in the body, and its end.
    private static (int, int) Of(string body, string text, int from = 0)
    {
        var start = body.IndexOf(text, from, StringComparison.Ordinal);
        Assert.True(start >= 0, text);
        return (start, start + text.Length);
    }

    private static (int Start, int End, int First, int Last) Span(string body, string from, string to, int first, int last)
    {
        var start = body.IndexOf(from, StringComparison.Ordinal);
        var end = body.IndexOf(to, start, StringComparison.Ordinal) + to.Length;
        return (start, end, first, last);
    }

    private const string Body =
        "# Report\n\nIntro on page one.\n\nThe same sentence.\n\n## Part\n\nMore on page two.\n\nThe same sentence.\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n```\ncode()\n```\n\nEnd on page four.\n";

    [Fact]
    public void ThePagesOfEachPiece_AreFoundByPosition_NotByTheWordsOfTheText()
    {
        // "The same sentence." is on page 1 and on page 3: a search for the text would give the first page to both.
        var firstSame = Body.IndexOf("The same sentence.", StringComparison.Ordinal);
        var secondSame = Body.IndexOf("The same sentence.", firstSame + 1, StringComparison.Ordinal);
        var spans = new[]
        {
            (0, firstSame + 18, 1, 1),
            (firstSame + 18, Body.IndexOf("More", StringComparison.Ordinal), 2, 2),
            (Body.IndexOf("More", StringComparison.Ordinal), secondSame + 18, 3, 3),
            (secondSame + 18, Body.Length, 4, 4),
        };
        var (document, dir) = Make(Body, spans);
        using var _ = dir;

        var chunks = ChunkBuilder.Build(document);

        var same = chunks.Where(c => c.Text.Contains("The same sentence.", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, same.Count);
        Assert.Equal([1, 3], same.Select(c => c.FirstPage!.Value));
        var end = chunks.Single(c => c.Text.Contains("End on page four", StringComparison.Ordinal));
        Assert.Equal((4, 4), (end.FirstPage!.Value, end.LastPage!.Value));
    }

    [Fact]
    public void HeadingsTablesCodeAndParagraphs_AreEachGivenTheirPages()
    {
        var table = Of(Body, "| a | b |");
        var code = Of(Body, "```\ncode()\n```");
        var spans = new[]
        {
            (0, table.Item1, 1, 2),
            (table.Item1, code.Item1, 3, 3),
            (code.Item1, Body.Length, 4, 4),
        };
        var (document, dir) = Make(Body, spans);
        using var _ = dir;

        var chunks = ChunkBuilder.Build(document);

        var tableChunk = chunks.Single(c => c.Kind == ChunkKind.Table);
        Assert.Equal((3, 3), (tableChunk.FirstPage!.Value, tableChunk.LastPage!.Value));
        var codeChunk = chunks.Single(c => c.Kind == ChunkKind.Code);
        Assert.Equal((4, 4), (codeChunk.FirstPage!.Value, codeChunk.LastPage!.Value));
        var intro = chunks.First(c => c.Text.Contains("Intro on page one.", StringComparison.Ordinal));
        Assert.Equal((1, 2), (intro.FirstPage!.Value, intro.LastPage!.Value)); // the span says: on one of pages 1 and 2
        Assert.Equal(["Report", "Part"], chunks.Single(c => c.Text.Contains("More on page two.", StringComparison.Ordinal)).Headings);
    }

    [Fact]
    public void AParagraphThatGoesOverAPageBreak_HasBothPages_AndWhiteSpaceBetweenSpansDoesNotBreakIt()
    {
        const string body = "First line of the paragraph\nsecond line of it.\n\nNext paragraph.\n";
        var cut = body.IndexOf("second", StringComparison.Ordinal);
        // The line end between the two lines is in no span.
        var spans = new[] { (0, cut - 1, 1, 1), (cut, body.Length, 2, 2) };
        var (document, dir) = Make(body, spans);
        using var _ = dir;

        var chunk = Assert.Single(ChunkBuilder.Build(document));

        Assert.Equal((1, 2), (chunk.FirstPage!.Value, chunk.LastPage!.Value));
    }

    [Fact]
    public void APieceThatIsNotWhollyInASpan_HasNoPage_AndIsNotPutWithOneThatHas()
    {
        const string body = "Known text.\n\nHalf known paragraph with a gap inside it.\n\nAnother known text.\n";
        var half = body.IndexOf("Half", StringComparison.Ordinal);
        var gapAt = body.IndexOf("with a gap", StringComparison.Ordinal);
        var another = body.IndexOf("Another", StringComparison.Ordinal);
        var spans = new[] { (0, 11, 1, 1), (half, gapAt, 2, 2), (another, body.Length, 3, 3) };
        var (document, dir) = Make(body, spans);
        using var _ = dir;

        var chunks = ChunkBuilder.Build(document);

        Assert.Equal(3, chunks.Count); // the three are not put together: pages are known, unknown, known
        Assert.Equal(1, chunks[0].FirstPage);
        Assert.Null(chunks[1].FirstPage);
        Assert.Null(chunks[1].LastPage);
        Assert.Equal(3, chunks[2].FirstPage);
    }

    [Fact]
    public void TextWithNoSpanAtAll_HasNoPage()
    {
        const string body = "Alpha paragraph.\n\nBeta paragraph.\n";
        var (document, dir) = Make(body, [(0, 16, 1, 1)]);
        using var _ = dir;

        var chunks = ChunkBuilder.Build(document);

        Assert.Equal(2, chunks.Count);
        Assert.Equal(1, chunks[0].FirstPage);
        Assert.Null(chunks[1].FirstPage);
    }

    [Fact]
    public void WindowsLineEnds_GiveTheSamePages()
    {
        var spans = new[] { Span(Body.Replace("\n", "\r\n"), "# Report", "Intro on page one.", 1, 1), Span(Body.Replace("\n", "\r\n"), "More on page two.", "End on page four.", 2, 4) };
        var (document, dir) = Make(Body, spans, eol: "\r\n");
        using var _ = dir;

        var chunks = ChunkBuilder.Build(document);

        Assert.Equal(1, chunks.First(c => c.Text.Contains("Intro on page one.", StringComparison.Ordinal)).FirstPage);
        var more = chunks.First(c => c.Text.Contains("More on page two.", StringComparison.Ordinal));
        Assert.Equal((2, 4), (more.FirstPage!.Value, more.LastPage!.Value));
    }

    [Fact]
    public void TheNoteInFrontOfTheText_DoesNotMoveThePages()
    {
        // The note may be longer in another language or version: the text is found from the end of the file.
        var spans = new[] { Span(Body, "# Report", "Intro on page one.", 1, 1), Span(Body, "More on page two.", "End on page four.", 2, 4) };
        var (document, dir) = Make(Body, spans, written: file => "<!-- an extra line -->\n\n> A much longer note that was added in front of the Markdown, in some other version of the program.\n\n" + file);
        using var _ = dir;

        var chunks = ChunkBuilder.Build(document);

        Assert.Equal(1, chunks.First(c => c.Text.Contains("Intro on page one.", StringComparison.Ordinal)).FirstPage);
        Assert.True(ChunkBuilder.ExtractorPagesFit(document));
    }

    [Fact]
    public void ACharacterOutsideTheBmp_DoesNotMoveThePages()
    {
        const string body = "# A\n\nSmile \U0001F600\U0001F600 here.\n\n# B\n\nSecond paragraph.\n";
        // Code points: "# A" and a blank line 5, "Smile " 6, two emoji 2, " here." 6 (end 19), a blank line, "# B" and a blank line (26), 17.
        var (document, dir) = Make(body, [(5, 19, 1, 1), (26, 43, 2, 2)]);
        using var _ = dir;

        var chunks = ChunkBuilder.Build(document);

        Assert.Equal(2, chunks.Count);
        Assert.Equal((1, 1), (chunks[0].FirstPage!.Value, chunks[0].LastPage!.Value));
        Assert.Equal((2, 2), (chunks[1].FirstPage!.Value, chunks[1].LastPage!.Value));
    }

    [Fact]
    public void AMarkdownThatWasChangedAfterItWasWritten_HasNoPages()
    {
        var spans = new[] { (0, Body.Length, 1, 4) };
        var (document, dir) = Make(Body, spans, written: file => file.Replace("Intro on page one.", "Intro that somebody edited."));
        using var _ = dir;

        var chunks = ChunkBuilder.Build(document);

        Assert.All(chunks, c => Assert.Null(c.FirstPage));
        Assert.False(ChunkBuilder.ExtractorPagesFit(document));
    }

    [Fact]
    public void WithoutAPageFile_ThePagesAreNotKnown_AsBefore()
    {
        var (document, dir) = Make(Body, null);
        using var _ = dir;

        var chunks = ChunkBuilder.Build(document);

        Assert.NotEmpty(chunks);
        Assert.All(chunks, c => Assert.Null(c.FirstPage));
        Assert.All(chunks, c => Assert.Null(c.LastPage));
    }

    [Fact]
    public void ARejectedPageFile_LeavesNoPagesEvenIfSpansWereLeftInTheRecord()
    {
        var (document, dir) = Make(Body, [(0, Body.Length, 1, 1)]);
        using var _ = dir;
        document.ExtractorPagesState = ExtractorPagesState.Rejected;

        Assert.All(ChunkBuilder.Build(document), c => Assert.Null(c.FirstPage));
    }

    [Fact]
    public void WhatIsOnlyOnADeletedPage_IsNotAChunk()
    {
        var delete = Body.IndexOf("More on page two.", StringComparison.Ordinal);
        var spans = new[] { (0, delete, 1, 1), (delete, Body.Length, 2, 2) };
        var (document, dir) = Make(Body, spans, deletedPages: [2]);
        using var _ = dir;

        var chunks = ChunkBuilder.Build(document);

        Assert.Contains(chunks, c => c.Text.Contains("Intro on page one.", StringComparison.Ordinal));
        Assert.DoesNotContain(chunks, c => c.Text.Contains("More on page two.", StringComparison.Ordinal));
        Assert.DoesNotContain(chunks, c => c.Text.Contains("End on page four.", StringComparison.Ordinal));
    }

    [Fact]
    public void ThePageImages_AreThoseOfTheChunkPages_InTheFile()
    {
        var spans = new[] { Span(Body, "# Report", "Intro on page one.", 1, 1), Span(Body, "More on page two.", "End on page four.", 2, 3) };
        var (document, dir) = Make(Body, spans);
        using var _ = dir;
        document.Chunks = true;

        var lines = ChunksWriter.Render(document).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => System.Text.Json.JsonDocument.Parse(l).RootElement).ToList();

        var more = lines.First(l => l.GetProperty("text").GetString()!.Contains("More on page two.", StringComparison.Ordinal));
        Assert.Equal([2, 3], more.GetProperty("pages").EnumerateArray().Select(e => e.GetInt32()));
        Assert.Equal(["images/page-002.png", "images/page-003.png"], more.GetProperty("pageImages").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(1, more.GetProperty("schemaVersion").GetInt32()); // the format of the line is the same
    }

    [Fact]
    public void WritingTheChunks_WarnsWhenTheMarkdownIsNoLongerTheOneThePagesAreFor_AndStopsWhenItIs()
    {
        var spans = new[] { (0, Body.Length, 1, 2) };
        var (document, dir) = Make(Body, spans);
        using var _ = dir;
        var markdown = Path.Combine(document.OutputFolder, "a.md");
        var original = File.ReadAllText(markdown);

        ChunksWriter.Write(document);
        Assert.DoesNotContain(document.Warnings, w => w.Code == ChunksWriter.StalePagesWarning);

        File.WriteAllText(markdown, original.Replace("Intro", "Edited"));
        ChunksWriter.Write(document);
        Assert.Contains(document.Warnings, w => w.Code == ChunksWriter.StalePagesWarning);

        File.WriteAllText(markdown, original);
        ChunksWriter.Write(document);
        Assert.DoesNotContain(document.Warnings, w => w.Code == ChunksWriter.StalePagesWarning);
    }
}
