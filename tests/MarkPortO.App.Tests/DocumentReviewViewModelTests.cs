// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 umineko73

using MarkPortO.App.Services;
using MarkPortO.App.ViewModels;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Pipeline;

namespace MarkPortO.App.Tests;

public sealed class DocumentReviewViewModelTests
{
    [Fact]
    public void UpdatingTheFile_ReplacesReviewItems_AndNotifiesBindings()
    {
        var first = new DocumentRecord { Pages = [new() { Index = 1 }], Warnings = [new("ImageFailed", "picture", 1)] };
        var item = new FileItemViewModel(FileStatusProjector.Project(first));
        Assert.True(Assert.Single(item.ReviewIssues).CanNavigate);
        first.Warnings.Clear();
        Assert.Single(item.ReviewIssues); // The worker can change its record without changing the published row.
        var notified = false;
        item.PropertyChanged += (_, _) => notified = true;
        item.Update(FileStatusProjector.Project(new DocumentRecord()));
        Assert.True(notified);
        Assert.Empty(item.ReviewIssues);
    }

    [Fact]
    public void UnknownPage_CannotNavigate_EvenWhenOtherPagesExist()
    {
        var document = new DocumentRecord { Pages = [new() { Index = 1 }], Warnings = [new("Layout", "missing", 9)] };
        var item = new FileItemViewModel(FileStatusProjector.Project(document));
        Assert.False(Assert.Single(item.ReviewIssues).CanNavigate);
    }

    [Fact]
    public void TheSameContent_KeepsTheSameList_AndAChangeOfContentReplacesIt()
    {
        var document = new DocumentRecord { Step1 = StepStatus.Done, Pages = [new() { Index = 1 }], Warnings = [new("ImageFailed", "picture", 1)] };
        var item = new FileItemViewModel(FileStatusProjector.Project(document));
        var first = item.ReviewIssues;
        item.Update(FileStatusProjector.Project(document)); // another update of the row, with the same warnings
        Assert.Same(first, item.ReviewIssues);
        document.Warnings.Add(new("ImageFailed", "another picture", 1));
        item.Update(FileStatusProjector.Project(document));
        Assert.NotSame(first, item.ReviewIssues);
        Assert.Equal(2, item.ReviewIssues.Count);
    }

    [Fact]
    public void AFileThatIsNotFinished_DoesNotSayThatThereAreNoReviewItems()
    {
        var waiting = new FileItemViewModel(FileStatusProjector.Project(new DocumentRecord()));
        var done = new FileItemViewModel(FileStatusProjector.Project(new DocumentRecord
        {
            Step1 = StepStatus.Done, Step2 = StepStatus.Done, Step3 = StepStatus.NotApplicable,
        }));
        Assert.Equal(UiText.Get("Review_NotFinished"), waiting.ReviewSummary);
        Assert.Equal(UiText.Get("Review_None"), done.ReviewSummary);
    }

    [Fact]
    public void ADeletedPage_IsLabelledAsDeleted_AndTheListsOfTheTwoLanguagesAreMadeAgain()
    {
        var document = new DocumentRecord
        {
            Step1 = StepStatus.Done, Step2 = StepStatus.Done, Step3 = StepStatus.NotApplicable,
            Pages = [new() { Index = 3, IsDeleted = true }],
            Warnings = [new("ImageFailed", "picture", 3)],
        };
        var item = new FileItemViewModel(FileStatusProjector.Project(document));
        var issue = Assert.Single(item.ReviewIssues);
        Assert.Equal(UiText.Get("Review_PageDeleted", 3), issue.Location);
        var before = item.ReviewIssues;
        item.Reproject();
        Assert.NotSame(before, item.ReviewIssues); // the texts are made again for the language of the screen
    }
}
