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
using MarkPortO.Core.Convert;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Pipeline;

namespace MarkPortO.Cli;

/// <summary>
/// Prints one line whenever a step of a document changes, in the form of contracts/cli.md:
/// <c>[2026-10-25T10:15:42Z] d0003 報告書.docx  step1  done  pages=12</c>.
/// Secrets are never printed: nothing here has access to an API key.
/// </summary>
public sealed class ConsoleProgress(TextWriter output, bool quiet)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (StepStatus One, StepStatus Two, StepStatus Three)> _last = [];
    private readonly Dictionary<string, int> _step3Read = [];
    private readonly Dictionary<string, HashSet<int>> _step3Running = [];

    public void Report(DocumentRecord document)
    {
        lock (_gate)
        {
            var now = (document.Step1, document.Step2, document.Step3);
            _last.TryGetValue(document.DocId, out var before);
            var known = _last.ContainsKey(document.DocId);
            _last[document.DocId] = now;

            Line(document, 1, now.Step1, known ? before.One : (StepStatus?)null);
            Line(document, 2, now.Step2, known ? before.Two : (StepStatus?)null);
            Line(document, 3, now.Step3, known ? before.Three : (StepStatus?)null);
            Step3Pages(document);
        }
    }

    /// <summary>A file that a resume does not run again (finished, or failed and not retried).</summary>
    public void Skipped(DocumentRecord document)
    {
        lock (_gate)
        {
            var state = document.IsFailed() ? "failed" : "done";
            output.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"[{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}] {document.DocId} {document.Display()}  skipped ({state})"));
        }
    }

    /// <summary>While step 3 runs, a line for each page that was finished: <c>step3  page=5/12  tokens=prompt:820 completion:240
    /// total:1060</c> (not with --quiet).</summary>
    private void Step3Pages(DocumentRecord document)
    {
        if (quiet || document.Step3 != StepStatus.Running)
        {
            return;
        }

        var (read, total) = FileStatusProjector.Step3Progress(document);
        _step3Read.TryGetValue(document.DocId, out var shown);
        _step3Running.TryGetValue(document.DocId, out var wasRunning);
        _step3Running[document.DocId] = [.. document.Pages.Where(p => p.Step3 == PageStep3Status.Running).Select(p => p.Index)];
        if (read == 0 || read == shown)
        {
            return;
        }

        _step3Read[document.DocId] = read;

        // The page that was being read and is finished now; when reading pages again, the last finished page in the order of the pages may
        // be one
        // that was read before.
        var finished = document.Pages.Where(p => !p.IsDeleted && p.Step3 is PageStep3Status.Done or PageStep3Status.Failed).ToList();
        var last = finished.LastOrDefault(p => wasRunning?.Contains(p.Index) == true) ?? finished.Last();
        var detail = last.Step3 == PageStep3Status.Failed ? "  failed" : TokensText(last.Usage);
        output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"[{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}] {document.DocId} {document.Display()}  step3  page={read}/{total}{detail}"));
    }

    private static string TokensText(UsageInfo? usage)
    {
        if (usage is not { IsAvailable: true })
        {
            return string.Empty;
        }

        var parts = new List<string>();
        if (usage.PromptTokens is { } prompt)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"prompt:{prompt}"));
        }

        if (usage.CompletionTokens is { } completion)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"completion:{completion}"));
        }

        if (usage.TotalTokens is { } total)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"total:{total}"));
        }

        return parts.Count == 0 ? string.Empty : "  tokens=" + string.Join(' ', parts);
    }

    private void Line(DocumentRecord document, int step, StepStatus now, StepStatus? before)
    {
        if (before == now || now == StepStatus.NotApplicable || (before is null && now == StepStatus.Pending))
        {
            return;
        }

        if (quiet && now == StepStatus.Running)
        {
            return; // --quiet: only the end of a step is shown
        }

        var detail = now switch
        {
            StepStatus.Done when step == 1 => $"  pages={document.Pages.Count}",
            StepStatus.Failed => $"  {document.Error?.Message}",
            _ => string.Empty,
        };

        output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"[{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}] {document.DocId} {document.Display()}  step{step}  {now.ToString().ToLowerInvariant()}{detail}"));
    }
}
