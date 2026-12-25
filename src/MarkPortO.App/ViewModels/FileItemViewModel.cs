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

using System.IO;
using MarkPortO.Core.Jobs;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Markdown;
using MarkPortO.Core.Pipeline;

namespace MarkPortO.App.ViewModels;

/// <summary>One row of the file list (FR-013): the file and the state of each of its steps.</summary>
public sealed class FileItemViewModel : ObservableObject
{
    private FileRow _row;

    private readonly Func<string> _outputRoot;

    /// <param name="outputRoot">The output folder that is set now; the column of the output shows the folder of the document under
    /// it.</param>
    public FileItemViewModel(FileRow row, Func<string>? outputRoot = null)
    {
        _row = row;
        _outputRoot = outputRoot ?? (() => string.Empty);
    }

    /// <summary>A row of a file of the inputs and its last record (FR-157), until a run reports on the file.</summary>
    public FileItemViewModel(FileEntry entry, Func<string>? outputRoot = null)
        : this(RowOf(entry), outputRoot)
    {
        Entry = entry;
    }

    /// <summary>The file of the inputs and its last record, while the row shows it (a run replaces it with its own state).</summary>
    public FileEntry? Entry { get; private set; }

    internal void UpdateSteps(FileEntry entry)
    {
        Entry = entry;
        Raise(nameof(Entry));
        Raise(nameof(StateText));
        Raise(nameof(StateKind));
    }

    private static FileRow RowOf(FileEntry entry) => entry.Document is { } document
        ? FileStatusProjector.Project(document) with { FileName = entry.DisplayName, FullPath = entry.Path }
        : new FileRow(string.Empty, entry.DisplayName, entry.Kind, FileDisplayState.Waiting,
            [StepStatus.Pending, StepStatus.Pending, StepStatus.Pending],
            0, 0, string.Empty, string.Empty, [], entry.Path);

    public string DocId => _row.DocId;

    public string FileName => _row.FileName;

    public string FullPath => _row.FullPath;

    public string KindText => _row.Kind.ToString().ToLowerInvariant();

    public string StateText => Entry is { } entry ? FileStates.Text(entry) : FileStatusProjector.Text(_row.State);

    /// <summary>The conversion of the file finished without a failure (FR-129: "changed files only" needs every file like this).</summary>
    public bool IsDone => _row.State == FileDisplayState.Done;

    public bool IsFailed => _row.State == FileDisplayState.Failed;

    public bool HasPageFailures => _row.State == FileDisplayState.DoneWithPageFailures;

    public string Step1Text => FileStatusProjector.StepText(_row.StepStates[0]);

    public string Step2Text => FileStatusProjector.StepText(_row.StepStates[1]);

    public string Step3Text => FileStatusProjector.Step3Text(_row);

    public int PageCount => _row.PageCount;

    /// <summary>Total VLM usage of the file; empty when the VLM is not used.</summary>
    public string UsageText => _row.UsageText;

    /// <summary>The folder of the document in the output (empty until the run has decided it).</summary>
    public string OutputFolderPath => _row.Source?.OutputFolder ?? string.Empty;

    /// <summary>The folder, as the path under the output folder (the whole path when it is not under it).</summary>
    public string OutputText
    {
        get
        {
            var folder = OutputFolderPath;
            var root = _outputRoot();
            if (folder.Length == 0 || root.Length == 0)
            {
                return folder;
            }

            var relative = Path.GetRelativePath(root, folder);
            return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? folder : relative;
        }
    }

    /// <summary>The Markdown to open: with an xlsx written sheet by sheet (FR-153) there are several, so the output folder is
    /// opened.</summary>
    public string MarkdownPath => IsPerSheet ? OutputFolderPath : NamedFile(MarkdownRenderer.MarkdownFileName);

    public string VlmPath => IsPerSheet ? OutputFolderPath : NamedFile(MarkdownRenderer.VlmFileName);

    public bool HasOutputFolder => OutputFolderPath.Length > 0 && Directory.Exists(OutputFolderPath);

    public bool HasMarkdown => IsPerSheet ? HasSheetFile(".md") : MarkdownPath.Length > 0 && File.Exists(MarkdownPath);

    public bool HasVlm => IsPerSheet ? HasSheetFile("_vlm.md") : VlmPath.Length > 0 && File.Exists(VlmPath);

    private bool IsPerSheet => _row.Source is { } document && MarkdownRenderer.IsPerSheet(document);

    private bool HasSheetFile(string suffix) =>
        _row.Source is { } document && HasOutputFolder
        && MarkdownRenderer.SheetOutputs(document).Any(s => File.Exists(Path.Combine(document.OutputFolder, s.BaseName + suffix)));

    private string NamedFile(Func<string, string> fileName) =>
        _row.Source is { } document && document.OutputFolder.Length > 0
            ? Path.Combine(document.OutputFolder, fileName(Path.GetFileNameWithoutExtension(document.SourcePath)))
            : string.Empty;

    /// <summary>The reason of a failure.</summary>
    public string Message => _row.Message;

    /// <summary>The state of the document that the row was made from, for the preview (FR-068). Null for a row of the file list that has no
    /// record yet.</summary>
    public MarkPortO.Core.Jobs.Models.DocumentRecord? Source => _row.Source;

    /// <summary>The preview can be opened when the document has pages (Step 1 has made them).</summary>
    public bool CanPreview => _row.Source is { Pages.Count: > 0 };

    /// <summary>How many pages are marked to be read again by the VLM, and how many can be (FR-138).</summary>
    public (int Marked, int Markable) RereadCount => _row.Source is { } document ? MarkPortO.Core.Jobs.RereadMarks.Count(document) : (0, 0);

    /// <summary>A mark can be put on a page of the file.</summary>
    public bool CanReread => RereadCount.Markable > 0;

    /// <summary>The pages, for the detail view.</summary>
    public IReadOnlyList<PageRow> Pages => _row.Pages;

    /// <summary>Reasons to inspect the result, independent of whether conversion finished.</summary>
    public IReadOnlyList<ReviewIssueItem> ReviewIssues
    {
        get
        {
            // The same array while the content is the same, so that a list the user is reading keeps its scroll position and is not
            // rebuilt at every update of the row. The texts are made again after a change of language (<see cref="Reproject"/>).
            if (_reviewItems is null || !_row.ReviewIssues.SequenceEqual(_reviewItems.Select(item => item.Issue)))
            {
                _reviewItems = _row.ReviewIssues.Select(issue => new ReviewIssueItem(issue)).ToArray();
            }

            return _reviewItems;
        }
    }

    private ReviewIssueItem[]? _reviewItems;

    /// <summary>The heading of the list. "No review items" is said only for a file that is finished: before that nothing was checked.</summary>
    public string ReviewSummary => _row.ReviewIssues.Count is var count && count > 0
        ? Services.UiText.Get("Review_Count", count)
        : _row.State is FileDisplayState.Done or FileDisplayState.DoneWithPageFailures or FileDisplayState.Failed
            ? Services.UiText.Get("Review_None") : Services.UiText.Get("Review_NotFinished");

    /// <summary>The colour of the mark before the state: <c>done</c>, <c>partly</c> (some pages failed), <c>failed</c>, <c>running</c> or
    /// <c>idle</c>.</summary>
    public string StateKind => Entry is { State: not (FileState.Done or FileState.DonePartlyFailed or FileState.Failed) }
        ? "idle" : _row.State switch
    {
        FileDisplayState.Done => "done",
        FileDisplayState.DoneWithPageFailures => "partly",
        FileDisplayState.Failed => "failed",
        FileDisplayState.Step1Running or FileDisplayState.Step2Running or FileDisplayState.Step3Running => "running",
        _ => "idle",
    };

    /// <summary>Step3 is reading the pages of the file: the bar under the text of Step3 shows how many are read.</summary>
    public bool ShowsStep3Progress => _row.StepStates[2] == StepStatus.Running && _row.Step3Total > 0;

    /// <summary>The pages read by Step3, in percent of the pages it reads.</summary>
    public double Step3Percent => _row.Step3Total > 0 ? 100.0 * Math.Min(_row.Step3Read, _row.Step3Total) / _row.Step3Total : 0;

    /// <summary>
    /// The usage in short: the total of the tokens (and the cost), or the text as it is (<c>none (not sent)</c>, <c>unavailable</c>). The
    /// whole of it is in
    /// <see cref="UsageText"/>, shown as the tooltip.
    /// </summary>
    public string UsageShort => ShortUsage(_row.UsageText);

    internal static string ShortUsage(string usage)
    {
        var total = System.Text.RegularExpressions.Regex.Match(usage, @"\btotal=(\d+)");
        if (!total.Success)
        {
            return usage;
        }

        var tokens = long.Parse(total.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture).ToString("N0",
            System.Globalization.CultureInfo.CurrentCulture);
        var cost = System.Text.RegularExpressions.Regex.Match(usage, @"\bcost=(\S+)");
        return cost.Success ? $"{tokens} tokens  {cost.Groups[1].Value}" : $"{tokens} tokens";
    }

    /// <summary>The file is finished, well or not: it counts for the progress of the run.</summary>
    public bool IsFinished => _row.State is FileDisplayState.Done or FileDisplayState.DoneWithPageFailures or FileDisplayState.Failed;

    /// <summary>Makes the texts of the row again from its document, after the language was changed.</summary>
    public void Reproject()
    {
        if (Entry is not null)
        {
            if (_row.Source is { } document)
            {
                _row = _row with { ReviewIssues = DocumentReview.Build(document) };
            }

            _reviewItems = null; // the location texts are in the language of the screen
            Raise(string.Empty); // the texts come from the entry and the language
        }
        else if (_row.Source is { } document)
        {
            _reviewItems = null;
            Update(FileStatusProjector.Project(document));
        }
    }

    public void Update(FileRow row)
    {
        _row = row;
        Entry = null; // a run reports on the file now
        Raise(string.Empty); // every property may have changed
    }
}
