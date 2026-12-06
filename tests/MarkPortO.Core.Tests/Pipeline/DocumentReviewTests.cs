// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 umineko73

using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Pipeline;

namespace MarkPortO.Core.Tests.Pipeline;

public sealed class DocumentReviewTests
{
    [Fact]
    public void CompletedDocument_KeepsWarnings_AndOnlyNavigatesToExistingPages()
    {
        var document = new DocumentRecord
        {
            Step1 = StepStatus.Done,
            Pages = [new PageRecord { Index = 2 }],
            Warnings = [new("ImageFailed", "missing picture", 2), new("ImageFailed", "missing picture", 2),
                new("Layout", "unknown page", 99)],
        };
        var issues = DocumentReview.Build(document);
        Assert.Equal(2, issues.Count);
        Assert.Equal(2, issues[0].PageIndex);
        Assert.Null(issues[1].PageIndex);
        Assert.Equal(3, document.Warnings.Count);
        Assert.Equal(99, document.Warnings[2].PageIndex);
    }

    [Fact]
    public void SuccessfulRetry_RemovesHistoricalFailure_WithoutChangingSavedWarnings()
    {
        var page = new PageRecord { Index = 1, Step3 = PageStep3Status.Failed, Error = "old failure" };
        var document = new DocumentRecord { Pages = [page], Warnings = [new("VlmPageFailed", "old warning", 1)] };
        Assert.Equal("old failure", Assert.Single(DocumentReview.Build(document)).Message);
        page.Step3 = PageStep3Status.Done;
        Assert.Empty(DocumentReview.Build(document));
        Assert.Single(document.Warnings);
    }

    [Fact]
    public void FailureWarningWithoutItsPage_IsPreservedAsAnUnknownLocation()
    {
        var document = new DocumentRecord { Warnings = [new("VlmPageFailed", "old state without page", 9)] };
        var issue = Assert.Single(DocumentReview.Build(document));
        Assert.Null(issue.PageIndex);
        Assert.Equal("old state without page", issue.Message);
    }

    [Fact]
    public void DeletedOrWaitingPages_AreNotNewFailures()
    {
        var document = new DocumentRecord
        {
            Pages = [new() { Index = 1, IsDeleted = true, Step3 = PageStep3Status.Failed },
                new() { Index = 2, Step3 = PageStep3Status.Pending }],
        };
        Assert.Empty(DocumentReview.Build(document));
    }

    [Fact]
    public void BlocksWithoutAPage_AreNotAReviewItemByThemselves()
    {
        // A picture, a footnote, a short word and a plain paragraph are saved without a page for good reasons that the saved blocks do not
        // tell apart. Only what the steps recorded is shown.
        var document = new DocumentRecord
        {
            Step1 = StepStatus.Done,
            Pages = [new() { Index = 1 }],
            Blocks = [new() { Markdown = "<img src=\"pictures/page-001-1.jpg\" alt=\"\">" }, new() { Markdown = "[^1]: A note." },
                new() { Markdown = "R3" }, new() { Markdown = "A paragraph that the search for its page did not find." },
                new() { Markdown = "### Heading" }],
        };
        Assert.Empty(DocumentReview.Build(document));
        Assert.All(document.Blocks, b => Assert.Null(b.PageIndex));
    }

    [Fact]
    public void ThePageUnresolvedWarningOfTheAssigner_IsShownAsItWasRecorded_AndNotCountedAgain()
    {
        var document = new DocumentRecord
        {
            Step1 = StepStatus.Done,
            Pages = [new() { Index = 1 }],
            Blocks = [new() { Markdown = "lost text" }],
            Warnings = [new("PageUnresolved", "Could not find the page of this text in the PDF: \"lost text\"."),
                new("PageUnresolved", "Could not find the page of this text in the PDF: \"lost text\".")],
        };
        var issue = Assert.Single(DocumentReview.Build(document));
        Assert.Equal("PageUnresolved", issue.Code);
        Assert.Null(issue.PageIndex);
    }

    [Fact]
    public void TheFailureOfTheDocument_IsFirst()
    {
        var document = new DocumentRecord
        {
            Error = new(1, "file could not be read"),
            Pages = [new() { Index = 1 }],
            Warnings = [new("ImageFailed", "picture", 1)],
        };
        var issues = DocumentReview.Build(document);
        Assert.Equal(["DocumentFailed", "ImageFailed"], issues.Select(i => i.Code));
    }

    [Fact]
    public void AWarningOfADeletedPage_IsKept_AndSaysThePageIsDeleted()
    {
        var document = new DocumentRecord
        {
            Pages = [new() { Index = 1 }, new() { Index = 2, IsDeleted = true }],
            Warnings = [new("ImageFailed", "picture", 2), new("ImageFailed", "picture", 1)],
        };
        var issues = DocumentReview.Build(document);
        Assert.False(issues[0].PageDeleted);
        Assert.Equal(2, issues[1].PageIndex);
        Assert.True(issues[1].PageDeleted);
    }

    [Fact]
    public void FileFailureWithNoPages_CanStillBeInspected()
    {
        var document = new DocumentRecord { Error = new(1, "file could not be read") };
        var issue = Assert.Single(DocumentReview.Build(document));
        Assert.Null(issue.PageIndex);
        Assert.Equal("file could not be read", issue.Message);
    }

    [Fact]
    public async Task WarningsAddedFromSeveralThreads_CanBeProjectedWithoutAnException()
    {
        var document = new DocumentRecord { Pages = [new() { Index = 1 }] };
        using var stop = new CancellationTokenSource();
        var errors = new List<Exception>();
        var reader = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    DocumentReview.Build(document);
                }
                catch (Exception ex)
                {
                    lock (errors)
                    {
                        errors.Add(ex);
                    }
                }
            }
        });
        var writers = Enumerable.Range(0, 4).Select(w => Task.Run(() =>
        {
            for (var n = 0; n < 4000; n++)
            {
                document.AddWarning(new Warning("ImageFailed", $"w{w}-{n}", 1));
            }
        })).ToArray();
        await Task.WhenAll(writers);
        stop.Cancel();
        await reader;
        Assert.Empty(errors);
        Assert.Equal(16000, document.Warnings.Count);
        Assert.Equal(16000, DocumentReview.Build(document).Count);
    }
}
