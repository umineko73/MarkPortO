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
using System.Text.Json;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Markdown;
using MarkPortO.Core.Settings;

namespace MarkPortO.Core.Tests.Markdown;

/// <summary>FR-190..198: the token budget of the chunks and the text to embed (specs/006-rag-chunk-quality).</summary>
public class ChunkBudgetTests
{
    private static DocumentRecord Doc(int budget, int pages, params Block[] blocks) => new()
    {
        MarkdownLanguage = "ja",
        DocId = "d0001",
        SourcePath = @"D:\in\秘密のフォルダ\設計書.docx",
        Kind = DocumentKind.Docx,
        OutputFolder = @"D:\out\設計書",
        Step1 = StepStatus.Done,
        Step3 = StepStatus.NotApplicable,
        Chunks = true,
        ChunkTokenBudget = budget,
        Fingerprint = new Fingerprint(10, new DateTime(2026, 11, 15, 7, 38, 12, DateTimeKind.Utc).Ticks),
        Pages = [.. Enumerable.Range(1, pages).Select(i => new PageRecord { Index = i, ImageFile = $"images/page-{i:D3}.png" })],
        Blocks = [.. blocks],
    };

    private static Block H(string markdown, int page) => new() { Kind = BlockKind.Heading, Markdown = markdown, PageIndex = page };

    private static Block P(string markdown, int? page = null) => new() { Kind = BlockKind.Paragraph, Markdown = markdown, PageIndex = page };

    private static Block T(string markdown, int page) => new() { Kind = BlockKind.Table, Markdown = markdown, PageIndex = page };

    private static IReadOnlyList<Chunk> Build(DocumentRecord doc, out HashSet<string> notes)
    {
        notes = [];
        return ChunkBuilder.Build(doc, null, notes);
    }

    private static void AssertWithinBudget(IEnumerable<Chunk> chunks, int budget) =>
        Assert.All(chunks, c =>
        {
            Assert.NotNull(c.SearchText);
            Assert.True(TokenEstimate.Tenths(c.SearchText!) <= budget * 10, $"{TokenEstimate.Tenths(c.SearchText!)} > {budget * 10}");
            Assert.Equal(TokenEstimate.Of(c.SearchText!), c.TokenEstimate);
        });

    [Fact]
    public void SplittingALongWhitespaceRun_PreservesTheOriginalText()
    {
        var text = new string('a', 300) + "\n" + new string(' ', 800) + "\n" + new string('b', 300);
        var original = ChunkBuilder.Build(Doc(0, 1, P(text, 1)));
        var chunks = Build(Doc(64, 1, P(text, 1)), out _);

        Assert.Equal(string.Concat(original.Select(c => c.Text)), string.Concat(chunks.Select(c => c.Text)));
        AssertWithinBudget(chunks, 64);
    }

    [Fact]
    public void ACodeFenceWithLongInfo_DoesNotSilentlyExceedTheBudget()
    {
        var code = "```" + new string('x', 300) + "\nhello\n```";
        var chunks = Build(Doc(64, 1, P(code, 1)), out _);

        AssertWithinBudget(chunks, 64);
    }

    [Fact]
    public void AnOversizedSingleTextElement_IsNotSilentlyOverBudget()
    {
        var text = "a" + new string('\u0301', 200);
        var chunks = Build(Doc(64, 1, P(text, 1)), out var notes);

        Assert.Equal(text, string.Concat(chunks.Select(c => c.Text)));
        Assert.True(chunks.All(c => c.TokenEstimate <= 64) || notes.Count > 0,
            "An indivisible text element exceeding the budget must produce a warning.");
    }

    [Fact]
    public void AFenceOfFourMarks_WithAShortFenceInside_IsCutBetweenLines_EachPartWithTheFourMarks()
    {
        var inner = Enumerable.Range(1, 60).Select(i => i % 10 == 0 ? "```" : $"line {i} of the text in the block").ToList();
        var code = "````md\n" + string.Join('\n', inner) + "\n````";
        var chunks = Build(Doc(100, 1, P(code, 1)), out var notes);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, c =>
        {
            Assert.StartsWith("````md\n", c.Text);
            Assert.EndsWith("\n````", c.Text);
        });
        Assert.Equal(inner, chunks.SelectMany(c => c.Text.Split('\n').Skip(1).SkipLast(1)).ToList());
        AssertWithinBudget(chunks, 100);
        Assert.Empty(notes);
    }

    [Fact]
    public void ACodeBlockWithoutAClosingFence_IsNotMistakenForOneByAnInnerShortFence()
    {
        var lines = Enumerable.Range(1, 40).Select(i => $"line {i} of the text in the block").Append("```").ToList();
        var code = "````\n" + string.Join('\n', lines);
        var chunks = Build(Doc(100, 1, P(code, 1)), out _);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, c => Assert.EndsWith("\n````", c.Text)); // each part is closed by four marks
        Assert.Equal(lines, chunks.SelectMany(c => c.Text.Split('\n').Skip(1).SkipLast(1)).ToList()); // the inner fence is a line of the code
    }

    [Fact]
    public void ALongFenceInfo_IsCutAsPlainText_WithAWarning_AndNothingIsLost()
    {
        var code = "```" + new string('x', 300) + "\nhello\n```";
        var chunks = Build(Doc(64, 1, P(code, 1)), out var notes);

        Assert.Contains("fence", notes);
        Assert.Equal(code, string.Concat(chunks.Select(c => c.Text)));
        AssertWithinBudget(chunks, 64);
    }

    [Fact]
    public void ATextElementLongerThanTheBudget_IsKeptWhole_WithAWarning_AndTheOthersAreWithinTheBudget()
    {
        var big = "a" + new string('\u0301', 200);
        var text = new string('x', 40) + big + new string('y', 40);
        var chunks = Build(Doc(64, 1, P(text, 1)), out var notes);

        Assert.Contains("element", notes);
        Assert.Equal(text, string.Concat(chunks.Select(c => c.Text)));
        Assert.Single(chunks, c => c.TokenEstimate > 64);
    }

    [Fact]
    public void WhiteSpaceBetweenTheParts_IsKept_UnderHeadingsToo()
    {
        var text = "a" + new string(' ', 900) + "\n\n\n" + new string('\t', 500) + "b";
        var chunks = Build(Doc(64, 1, H("# 節", 1), P(text, 1)), out _);

        Assert.Equal(text, string.Concat(chunks.Select(c => c.Text)));
        AssertWithinBudget(chunks, 64);
    }

    [Fact]
    public void WithoutABudget_TheOutputIsAsBefore_NoItemIsAdded()
    {
        var doc = Doc(0, 1, H("# 節", 1), P("本文です。"));

        var line = ChunksWriter.Render(doc).TrimEnd('\n');
        using var json = JsonDocument.Parse(line);

        Assert.Single(ChunkBuilder.Build(doc));
        Assert.Null(ChunkBuilder.Build(doc)[0].SearchText);
        foreach (var name in new[] { "searchText", "tokenEstimate", "tokenEstimator", "tokenBudget", "part" })
        {
            Assert.False(json.RootElement.TryGetProperty(name, out _), name);
        }

        Assert.Equal(1, json.RootElement.GetProperty("schemaVersion").GetInt32());
    }

    [Fact]
    public void WithABudget_EachChunkHasTheHeadingsAndTheText_WithinTheBudget_AndTheTextIsTheOriginal()
    {
        var doc = Doc(100, 1, H("# 第1章 概要", 1), H("## 1.1 目的", 1), P("This is a short English paragraph."), P("日本語の短い段落です。🙂"));

        var chunks = Build(doc, out var notes);

        Assert.Single(chunks);
        Assert.Equal("This is a short English paragraph.\n\n日本語の短い段落です。🙂", chunks[0].Text);
        Assert.Equal("第1章 概要 > 1.1 目的\n" + chunks[0].Text, chunks[0].SearchText);
        Assert.Equal(["第1章 概要", "1.1 目的"], chunks[0].Headings);
        AssertWithinBudget(chunks, 100);
        Assert.Empty(notes);
    }

    [Fact]
    public void ALongSingleParagraph_IsCutAtSentences_WithoutLosingAnything()
    {
        var sentence = "これは長い段落の一文です。";
        var text = string.Concat(Enumerable.Repeat(sentence, 200));
        var doc = Doc(100, 2, H("# 節", 1), P(text, 2));

        var chunks = Build(doc, out var notes);

        Assert.True(chunks.Count > 1);
        Assert.Equal(text, string.Concat(chunks.Select(c => c.Text)));
        AssertWithinBudget(chunks, 100);
        Assert.All(chunks, c => Assert.Equal((2, 2), (c.FirstPage, c.LastPage)));
        Assert.All(chunks, c => Assert.Equal(chunks.Count, c.Part!.Value.Count));
        Assert.Equal(Enumerable.Range(1, chunks.Count), chunks.Select(c => c.Part!.Value.Index));
        Assert.Empty(notes); // cut at sentences: the structure was kept
    }

    [Fact]
    public void AParagraphWithoutSentenceEnds_IsCutByTextElements_NeverInsideAnEmojiOrAnAccent()
    {
        var unit = "e\u0301👨‍👩‍👧"; // a letter with a combining accent, and a family emoji (one text element each)
        var text = string.Concat(Enumerable.Repeat(unit, 400));
        var doc = Doc(80, 1, H("# 節", 1), P(text, 1));

        var chunks = Build(doc, out _);

        Assert.True(chunks.Count > 1);
        Assert.Equal(text, string.Concat(chunks.Select(c => c.Text)));
        AssertWithinBudget(chunks, 80);
        Assert.All(chunks, c => Assert.False(c.Text.StartsWith('\u0301') || c.Text.StartsWith('\u200D')));
    }

    [Fact]
    public void ATable_IsCutBetweenRows_WithTheHeaderInEachPart()
    {
        var header = "| 名前 | 説明 |\n|---|---|";
        var rows = Enumerable.Range(1, 80).Select(i => $"| 項目{i} | {new string('説', 30)} |").ToList();
        var doc = Doc(200, 1, H("# 表", 1), T(header + "\n" + string.Join('\n', rows), 1));

        var chunks = Build(doc, out var notes);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, c => Assert.StartsWith(header + "\n", c.Text));
        Assert.Equal(rows, chunks.SelectMany(c => c.Text.Split('\n').Skip(2)).ToList());
        AssertWithinBudget(chunks, 200);
        Assert.All(chunks, c => Assert.Equal(ChunkKind.Table, c.Kind));
        Assert.Empty(notes);
    }

    [Fact]
    public void AHugeTableRow_IsCutInsideTheRow_WithAWarningNote_AndNothingIsLost()
    {
        var header = "| 名前 | 説明 |\n|---|---|";
        var cell = string.Concat(Enumerable.Repeat("長いセルの内容です。", 300));
        var row = $"| 項目 | {cell} |";
        var doc = Doc(150, 1, H("# 表", 1), T(header + "\n" + row, 1));

        var chunks = Build(doc, out var notes);

        Assert.Contains("row", notes);
        Assert.True(chunks.Count > 2);
        AssertWithinBudget(chunks, 150);
        var joined = string.Concat(chunks.Select(c => c.Text.StartsWith(header + "\n") ? c.Text[(header.Length + 1)..] : c.Text));
        Assert.Equal(row, joined);
    }

    [Fact]
    public void ALongCodeBlock_IsCutBetweenLines_EachPartIsAClosedFence()
    {
        var lines = Enumerable.Range(1, 200).Select(i => $"var value{i} = Compute({i}); // 計算").ToList();
        var code = "```csharp\n" + string.Join('\n', lines) + "\n```";
        var doc = Doc(150, 1, H("# コード", 1), P(code, 1));

        var chunks = Build(doc, out var notes);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, c =>
        {
            Assert.StartsWith("```csharp\n", c.Text);
            Assert.EndsWith("\n```", c.Text);
            Assert.Equal(ChunkKind.Code, c.Kind);
        });
        Assert.Equal(lines, chunks.SelectMany(c => c.Text.Split('\n').Skip(1).SkipLast(1)).ToList());
        AssertWithinBudget(chunks, 150);
        Assert.Empty(notes);
    }

    [Fact]
    public void ACodeLineLongerThanTheBudget_IsCut_WithAWarningNote()
    {
        var line = "const s = '" + new string('x', 3000) + "';";
        var code = "```js\n" + line + "\n```";
        var doc = Doc(100, 1, H("# コード", 1), P(code, 1));

        var chunks = Build(doc, out var notes);

        Assert.Contains("line", notes);
        AssertWithinBudget(chunks, 100);
        Assert.Equal(line, string.Concat(chunks.Select(c => c.Text.Split('\n')[1])));
    }

    [Fact]
    public void DeepHeadings_AreShortenedInTheSearchText_ButTheHeadingsAndTheTextAreKept()
    {
        var blocks = new List<Block>();
        for (var level = 1; level <= 6; level++)
        {
            blocks.Add(H(new string('#', level) + " 見出し" + level + new string('長', 40), 1));
        }

        blocks.Add(P("深い階層の本文。"));
        var doc = Doc(100, 1, [.. blocks]);

        var chunks = Build(doc, out var notes);

        Assert.Single(chunks);
        Assert.Equal(6, chunks[0].Headings.Count);
        Assert.Equal("深い階層の本文。", chunks[0].Text);
        Assert.Contains("heading", notes);
        Assert.StartsWith("見出し", chunks[0].SearchText);
        Assert.EndsWith("\n深い階層の本文。", chunks[0].SearchText);
        AssertWithinBudget(chunks, 100);
    }

    [Fact]
    public void TheJsonLines_HaveTheNewItems_TheRightLinksAndThePagesOfTheOriginal()
    {
        var text = string.Concat(Enumerable.Repeat("文です。", 300));
        var doc = Doc(100, 3, H("# 節A", 1), P("最初。", 1), H("# 節B", 2), P(text, 3), P("不明ページの段落。"));

        var lines = ChunksWriter.Render(doc).TrimEnd('\n').Split('\n');
        var rows = lines.Select(l => JsonDocument.Parse(l).RootElement).ToList();

        Assert.True(rows.Count > 3);
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            Assert.Equal(1, row.GetProperty("schemaVersion").GetInt32());
            Assert.Equal("c" + (i + 1).ToString("D4", CultureInfo.InvariantCulture), row.GetProperty("id").GetString());
            Assert.Equal(i > 0 ? rows[i - 1].GetProperty("id").GetString() : null, row.GetProperty("prev").GetString());
            Assert.Equal(i + 1 < rows.Count ? rows[i + 1].GetProperty("id").GetString() : null, row.GetProperty("next").GetString());
            Assert.Equal(TokenEstimate.Name, row.GetProperty("tokenEstimator").GetString());
            Assert.Equal(100, row.GetProperty("tokenBudget").GetInt32());
            Assert.True(row.GetProperty("tokenEstimate").GetInt32() <= 100);
            Assert.EndsWith(row.GetProperty("text").GetString()!, row.GetProperty("searchText").GetString());
        }

        var parts = rows.Where(r => r.TryGetProperty("part", out _)).ToList();
        Assert.All(parts, r => Assert.Equal(2, r.GetProperty("part").GetArrayLength()));
        Assert.Equal([3, 3], rows.First(r => r.GetProperty("headings")[0].GetString() == "節B" && r.TryGetProperty("part", out _))
            .GetProperty("pages").EnumerateArray().Select(p => p.GetInt32()));
        Assert.DoesNotContain(@"D:\", string.Join('\n', lines));
        Assert.DoesNotContain("秘密のフォルダ", string.Join('\n', lines));
    }

    [Fact]
    public void ThePagesThatAreNotKnown_StayNotKnown_AfterTheCut()
    {
        var text = string.Concat(Enumerable.Repeat("文です。", 300));
        var doc = Doc(100, 1, H("# 節", 1), P(text)); // no page for the paragraph

        var chunks = Build(doc, out _);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, c => Assert.True(c.FirstPage is null == chunks[0].FirstPage is null));
    }

    [Fact]
    public void TheEstimate_AddsUp_AndIsHigherForJapaneseAndEmojiThanForEnglish()
    {
        Assert.Equal(TokenEstimate.Tenths("abc") + TokenEstimate.Tenths("日本"), TokenEstimate.Tenths("abc日本"));
        Assert.True(TokenEstimate.Tenths("日本語") > TokenEstimate.Tenths("abc"));
        Assert.True(TokenEstimate.Tenths("🙂") > TokenEstimate.Tenths("日"));
        Assert.Equal("markporto-heuristic-v1", TokenEstimate.Name);
    }

    [Fact]
    public void TheBudget_IsKeptByThePresetTheConditionsAndTheSettings_AndIsChecked()
    {
        var settings = new AppSettings();
        settings.Output.Chunks = true;
        settings.Output.ChunkTokenBudget = 512;

        var preset = ConversionPreset.From(settings, "x");
        var restored = new AppSettings();
        preset.ApplyTo(restored);
        var conditions = ConditionSet.From(settings);
        var again = new AppSettings();
        conditions.ApplyTo(again);

        Assert.Equal(512, restored.Output.ChunkTokenBudget);
        Assert.Equal(512, again.Output.ChunkTokenBudget);
        Assert.Equal(0, new ConditionSet().ChunkTokenBudget); // a set saved before it has none
        Assert.DoesNotContain(settings.Validate(), e => e.Contains("chunkTokenBudget"));
        settings.Output.ChunkTokenBudget = 10;
        Assert.Contains(settings.Validate(), e => e.Contains("chunkTokenBudget"));
        settings.Output.ChunkTokenBudget = 9000;
        Assert.Contains(settings.Validate(), e => e.Contains("chunkTokenBudget"));
        settings.Output.ChunkTokenBudget = 0;
        Assert.DoesNotContain(settings.Validate(), e => e.Contains("chunkTokenBudget"));
    }
}
