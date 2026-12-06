// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 umineko73

using MarkPortO.App.Services;
using MarkPortO.Core.Pipeline;

namespace MarkPortO.App.ViewModels;

public sealed record ReviewIssueItem(ReviewIssue Issue)
{
    public int? PageIndex => Issue.PageIndex;

    public string Message => Issue.Message;

    public string Location => PageIndex is not int page ? UiText.Get("Review_Document")
        : Issue.PageDeleted ? UiText.Get("Review_PageDeleted", page) : UiText.Get("Review_Page", page);

    public bool CanNavigate => PageIndex.HasValue;
}
