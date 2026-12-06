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
using MarkPortO.Core.Extraction;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Settings;

namespace MarkPortO.Core.Tests.Extraction;

/// <summary>FR-170: the page file of an extractor is read as a whole or not at all, and a text that it is not for is not given pages.</summary>
public class ExtractorPagesFileTests
{
    internal static string Json(string markdown, string spans, int version = 1, string? hash = null) =>
        "{\"version\":" + version + ",\"markdownSha256\":\"" + (hash ?? ExtractorPagesFile.Sha256(markdown)) + "\",\"spans\":" + spans + "}";

    private static (ExtractorPageMap? Map, string? Problem) Parse(string markdown, string spans, int pages = 5, int version = 1, string? hash = null) =>
        ExtractorPagesFile.Parse(Json(markdown, spans, version, hash), markdown, pages);

    [Fact]
    public void ASinglePage_AndARangeOfPages_AreRead()
    {
        const string text = "0123456789";

        var (map, problem) = Parse(text, "[{\"start\":0,\"end\":4,\"page\":1},{\"start\":4,\"end\":10,\"firstPage\":2,\"lastPage\":3}]");

        Assert.Null(problem);
        Assert.Equal([new ExtractorPageSpan(0, 4, 1, 1), new ExtractorPageSpan(4, 10, 2, 3)], map!.Spans);
        Assert.Equal(10, map.BodyLength);
        Assert.Equal(ExtractorPagesFile.Sha256(text), map.BodySha256);
    }

    [Fact]
    public void ThePositions_AreCodePoints_ThatAreFoundInTheTextOfUtf16()
    {
        // Three characters, the second one outside the BMP: 2 UTF-16 units, 1 code point.
        var text = "a\U0001F600b\n";

        var (map, problem) = Parse(text, "[{\"start\":1,\"end\":3,\"page\":2}]");

        Assert.Null(problem);
        Assert.Equal([new ExtractorPageSpan(1, 4, 2, 2)], map!.Spans); // UTF-16: the emoji and the b
        Assert.Equal(4, map.BodyLength); // without the line end
    }

    [Fact]
    public void ASpanThatGoesOverTheWhiteSpaceAtTheEnd_IsCutToTheTextThatMarkPortOKeeps()
    {
        var (map, problem) = Parse("text\n\n\n", "[{\"start\":0,\"end\":7,\"page\":1}]");

        Assert.Null(problem);
        Assert.Equal([new ExtractorPageSpan(0, 4, 1, 1)], map!.Spans);
        Assert.Equal(4, map.BodyLength);
    }

    [Theory]
    [InlineData("not json", "it is not valid JSON")]
    [InlineData("[1]", "its top level is not an object")]
    [InlineData("{\"spans\":[]}", "it has no integer 'version'")]
    [InlineData("{\"version\":\"1\"}", "it has no integer 'version'")]
    [InlineData("{\"version\":null}", "it has no integer 'version'")]
    [InlineData("{\"version\":true}", "it has no integer 'version'")]
    [InlineData("{\"version\":{}}", "it has no integer 'version'")]
    [InlineData("{\"version\":[]}", "it has no integer 'version'")]
    [InlineData("{\"version\":2,\"markdownSha256\":\"x\",\"spans\":[]}", "version 2 is not supported")]
    [InlineData("{\"version\":1,\"spans\":[]}", "it has no 'markdownSha256'")]
    [InlineData("{\"version\":1,\"markdownSha256\":\"abc\",\"spans\":[]}", "it has no 'markdownSha256'")]
    public void AFileThatIsBroken_OrOfAnotherVersion_IsNotUsed(string json, string reason)
    {
        var (map, problem) = ExtractorPagesFile.Parse(json, "text", 3);

        Assert.Null(map);
        Assert.Contains(reason, problem, StringComparison.Ordinal);
    }

    [Fact]
    public void AFileForAnotherText_IsNotUsed()
    {
        var (map, problem) = Parse("the text", "[]", hash: ExtractorPagesFile.Sha256("an older text"));

        Assert.Null(map);
        Assert.Contains("hash differs", problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[{\"start\":0,\"end\":4}]", "give 'page'")]
    [InlineData("[{\"start\":0,\"end\":4,\"page\":1,\"firstPage\":1,\"lastPage\":1}]", "give 'page'")]
    [InlineData("[{\"start\":0,\"end\":4,\"page\":\"bad\",\"firstPage\":1,\"lastPage\":1}]", "give 'page'")]
    [InlineData("[{\"start\":0,\"end\":4,\"page\":1,\"firstPage\":\"bad\",\"lastPage\":null}]", "give 'page'")]
    [InlineData("[{\"start\":0,\"end\":4,\"firstPage\":1}]", "give 'page'")]
    [InlineData("[{\"start\":\"0\",\"end\":4,\"page\":1}]", "must be integers")]
    [InlineData("[{\"start\":3,\"end\":3,\"page\":1}]", "outside the Markdown")]
    [InlineData("[{\"start\":-1,\"end\":3,\"page\":1}]", "outside the Markdown")]
    [InlineData("[{\"start\":0,\"end\":99,\"page\":1}]", "outside the Markdown")]
    [InlineData("[{\"start\":0,\"end\":4,\"page\":0}]", "not pages of the document")]
    [InlineData("[{\"start\":0,\"end\":4,\"page\":6}]", "not pages of the document")]
    [InlineData("[{\"start\":0,\"end\":4,\"firstPage\":3,\"lastPage\":2}]", "not pages of the document")]
    [InlineData("[{\"start\":0,\"end\":5,\"page\":1},{\"start\":4,\"end\":8,\"page\":2}]", "in order")]
    [InlineData("[{\"start\":4,\"end\":8,\"page\":2},{\"start\":0,\"end\":4,\"page\":1}]", "in order")]
    [InlineData("{}", "no 'spans' array")]
    public void ASpanThatIsWrong_RejectsTheWholeFile(string spans, string reason)
    {
        var (map, problem) = Parse("0123456789", spans);

        Assert.Null(map);
        Assert.Contains(reason, problem, StringComparison.Ordinal);
    }

    [Fact]
    public void AFileWithTooManySpans_IsNotUsed()
    {
        var spans = "[" + string.Join(',', Enumerable.Repeat("{\"start\":0,\"end\":1,\"page\":1}", ExtractorPagesFile.MaximumSpans + 1)) + "]";

        var (map, problem) = Parse("x", spans);

        Assert.Null(map);
        Assert.Contains("more than", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void AnExtraItem_IsIgnored_ForLaterVersionsOfTheFile()
    {
        var json = "{\"version\":1,\"tool\":\"x\",\"markdownSha256\":\"" + ExtractorPagesFile.Sha256("ab") + "\",\"spans\":[{\"start\":0,\"end\":2,\"page\":1,\"note\":1}]}";

        var (map, problem) = ExtractorPagesFile.Parse(json, "ab", 2);

        Assert.Null(problem);
        Assert.Single(map!.Spans);
    }

    [Theory]
    [InlineData("pages.json", true)]
    [InlineData("my pages.json", true)]
    [InlineData("", true)]
    [InlineData("..", false)]
    [InlineData("a/b.json", false)]
    [InlineData("a\\b.json", false)]
    [InlineData("C:pages.json", false)]
    [InlineData("..\\pages.json", false)]
    [InlineData("a..json", false)]
    [InlineData(" pages.json", false)]
    [InlineData("pages.json ", false)]
    [InlineData("pages.md", false)]
    [InlineData("p?.json", false)]
    public void TheNameOfThePageFile_MustBeAPlainFileName(string name, bool ok) =>
        Assert.Equal(ok, name.Length == 0 || ExtractorPagesFile.NameProblem(name) is null);

    [Fact]
    public void TheNameIsLimitedInLength()
    {
        Assert.Null(ExtractorPagesFile.NameProblem(new string('a', 100)));
        Assert.NotNull(ExtractorPagesFile.NameProblem(new string('a', 101)));
    }

    [Fact]
    public void AProfile_NeedsAPlaceForTheFile_WhenItAsksForOne()
    {
        var profile = new ExtractorProfile { Name = "t", Command = "x", Args = ["{input}", "-o", "{output}"], PagesFile = "pages.json" };
        Assert.Contains("{pages}", ExtractorRunner.Validate(profile)!, StringComparison.Ordinal);

        profile.Args = ["{input}", "-o", "{output}", "--pages", "{pages}"];
        Assert.Null(ExtractorRunner.Validate(profile));

        profile.Args = ["{input}", "--out", "{outdir}"];
        Assert.Null(ExtractorRunner.Validate(profile));

        profile.PagesFile = "..\\x.json";
        Assert.Contains("plain file name", ExtractorRunner.Validate(profile)!, StringComparison.Ordinal);

        profile.PagesFile = null; // not asked for: nothing is needed
        profile.Args = ["{input}", "-o", "{output}"];
        Assert.Null(ExtractorRunner.Validate(profile));
    }

    [Fact]
    public void ThePagesPlaceholder_IsThePathInTheOutputFolder()
    {
        var profile = new ExtractorProfile { Args = ["{input}", "--pages={pages}", "{outdir}"], PagesFile = "p.json" };

        var args = ExtractorRunner.ExpandArguments(profile, "a.pdf", @"C:\w\out", @"C:\w\out\out.md");

        Assert.Equal(["a.pdf", @"--pages=C:\w\out\p.json", @"C:\w\out"], args);
    }

    [Fact]
    public void TheSetting_IsSavedWithTheProfile_AndAnOldProfileHasNone()
    {
        var profile = new ExtractorProfile { Name = "t", Command = "x", Args = ["{input}", "{outdir}"], PagesFile = "pages.json" };

        var text = JsonDefaults.Serialize(profile);

        Assert.Contains("\"pagesFile\": \"pages.json\"", text, StringComparison.Ordinal);
        Assert.Equal("pages.json", JsonDefaults.Deserialize<ExtractorProfile>(text)!.PagesFile);
        Assert.Null(JsonDefaults.Deserialize<ExtractorProfile>("{\"name\":\"old\",\"command\":\"x\"}")!.PagesFile);
    }
}
