// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 umineko73

using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Localization;

namespace MarkPortO.Core.Pipeline;

/// <summary>A reason to inspect a conversion; not an accuracy score or a record of human approval.</summary>
/// <param name="PageDeleted">The page it points to was deleted afterwards. The warning is kept: it was true when it was recorded.</param>
public sealed record ReviewIssue(string Code, string Message, int? PageIndex, bool PageDeleted = false);

/// <summary>
/// A read-only view of the current conversion record, including records saved by earlier versions. It only shows what the steps recorded
/// (warnings, the failure of the document, the pages Step 3 could not read). It does not look for problems of its own: whether a block
/// without a page (a picture, a footnote, a short word) is a problem cannot be told from the saved blocks.
/// </summary>
public static class DocumentReview
{
    public static IReadOnlyList<ReviewIssue> Build(DocumentRecord document)
    {
        var pages = new Dictionary<int, PageRecord>();
        foreach (var page in document.Pages.ToArray())
        {
            pages.TryAdd(page.Index, page);
        }

        var issues = new List<ReviewIssue>();
        var seen = new HashSet<ReviewIssue>();
        void Add(string code, string message, int? page)
        {
            var known = page is int index && pages.ContainsKey(index);
            var issue = new ReviewIssue(code, message, known ? page : null, known && pages[page!.Value].IsDeleted);
            if (seen.Add(issue))
            {
                issues.Add(issue);
            }
        }

        // A copy: Step 3 adds warnings from several pages at once.
        foreach (var warning in document.WarningsSnapshot())
        {
            // A VLM warning is historical; the current page state below is authoritative after a successful retry.
            if (warning.Code != "VlmPageFailed" || warning.PageIndex is not int index || !pages.ContainsKey(index))
            {
                Add(warning.Code, warning.Message, warning.PageIndex);
            }
        }

        foreach (var failed in pages.Values.Where(p => !p.IsDeleted && p.Step3 == PageStep3Status.Failed))
        {
            var error = failed.Error;
            Add("VlmPageFailed", string.IsNullOrWhiteSpace(error) ? Loc.T("This page could not be read.") : error, failed.Index);
        }

        var ordered = issues.OrderBy(i => i.PageIndex ?? int.MaxValue).ToList();
        if (document.Error is { } failure)
        {
            // The failure of the whole document comes first: it is why the pages below may be missing.
            ordered.Insert(0, new ReviewIssue("DocumentFailed", failure.Message, null));
        }

        return ordered;
    }
}
