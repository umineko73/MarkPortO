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

using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Threading;
using MarkPortO.App.Services;
using MarkPortO.Core.Convert;
using MarkPortO.Core.Engines;
using MarkPortO.Core.Jobs;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Localization;
using MarkPortO.Core.Pipeline;
using MarkPortO.Core.Settings;
using MarkPortO.Core.Vlm;

namespace MarkPortO.App.ViewModels;

public sealed partial class MainViewModel
{
    // ---- work sets (FR-159) ----

    /// <summary>The names of the work sets, those opened lately first.</summary>
    public IReadOnlyList<string> WorkSetNames =>
        [.. _store.Current.WorkSets.OrderByDescending(w => w.OpenedAt ?? w.UpdatedAt).Select(w => w.Name)];

    public bool WorkSetExists(string name) => _store.Current.WorkSets.Any(w
        => string.Equals(w.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Saves the inputs, the output folder and the conditions on the screen as a work set (one of the same name is replaced). Also
    /// while a conversion runs.</summary>
    public void SaveWorkSet(string name)
    {
        var trimmed = name.Trim();
        var now = DateTimeOffset.Now;
        _store.Update(s =>
        {
            var old = s.WorkSets.FirstOrDefault(w => string.Equals(w.Name, trimmed, StringComparison.OrdinalIgnoreCase));
            var set = new WorkSet
            {
                Name = trimmed,
                Inputs = [.. InputPaths],
                Output = s.Output.Folder,
                Conditions = ConditionSet.From(s),
                CreatedAt = old?.CreatedAt ?? now,
                UpdatedAt = now,
                OpenedAt = old?.OpenedAt,
            };
            if (old is null)
            {
                s.WorkSets.Add(set);
            }
            else
            {
                s.WorkSets[s.WorkSets.IndexOf(old)] = set;
            }
        });
        SetStatus(() => UiText.Get("Status_WorkSetSaved", trimmed));
    }

    public void RenameWorkSet(string oldName, string newName) => _store.Update(s =>
    {
        if (s.WorkSets.FirstOrDefault(w => string.Equals(w.Name, oldName, StringComparison.OrdinalIgnoreCase)) is { } set)
        {
            set.Name = newName.Trim();
            set.UpdatedAt = DateTimeOffset.Now;
        }
    });

    public void DeleteWorkSet(string name)
        => _store.Update(s => s.WorkSets.RemoveAll(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// Opens a work set (FR-159): the inputs, the output folder and the conditions of the screen are first put back to empty and to the
    /// defaults, then those of the work set are put in, and saved. The output folder and the conditions do not follow the inputs (FR-156,
    /// FR-158) until the inputs are changed. Returns false while a conversion runs.
    /// </summary>
    public bool OpenWorkSet(string name)
    {
        if (IsRunning || _store.Current.WorkSets.FirstOrDefault(w
            => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase)) is not { } set)
        {
            return false;
        }

        var notes = new List<string>();
        var inputs = set.Inputs.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
        var gone = set.Inputs.Count - inputs.Count;
        if (gone > 0)
        {
            notes.Add(UiText.Get("Status_WorkSetInputsGone", gone));
        }

        _store.KeepConditions();
        var connectionFound = true;
        _store.Update(s =>
        {
            ConditionSet.From(AppSettings.CreateDefault()).ApplyTo(s);
            connectionFound = set.Conditions.ApplyTo(s);
            if (!connectionFound || set.Conditions.Connection.Length == 0)
            {
                s.Vlm.Selected = string.Empty;
            }

            s.Output.Folder = set.Output;
            s.Input.Paths = [.. inputs];
            if (s.WorkSets.FirstOrDefault(w => w.Name == set.Name) is { } opened)
            {
                opened.OpenedAt = DateTimeOffset.Now;
            }
        });
        if (!connectionFound)
        {
            notes.Add(UiText.Get("Status_ConnectionMissing", set.Conditions.Connection));
        }

        // The conditions of the work set win; how they differ from the earlier conversion is told.
        var first = PreviousState.FindFirst(set.Output, inputs, new HistorySettings(), out _);
        if (first is not null && PreviousState.ConditionsOf(set.Output, first.Input) is { } recorded
            && set.Conditions.Differences(recorded.Conditions) is { Count: > 0 } differences)
        {
            notes.Add(UiText.Get("Status_WorkSetDiffers", string.Join(UiText.Get("List_Separator"), differences)));
        }

        _keepList = true;
        try
        {
            InputPaths.Clear();
            foreach (var path in inputs)
            {
                InputPaths.Add(path);
            }
        }
        finally
        {
            _keepList = false;
        }

        _restoreSuspended = true;
        _firstKey = null;
        _entries = [];
        _workSetName = set.Name;
        _workSetConditions = JsonDefaults.Serialize(ConditionSet.From(_store.Current));
        _pendingNote = string.Join(" ", [UiText.Get("Status_WorkSetOpened", set.Name), .. notes]);
        Raise(nameof(OutputFolder));
        RaiseAllConditions();
        _ = RefreshPreviousAsync(showFiles: true);
        return true;
    }

    private Task ClearInputsAsync()
    {
        InputPaths.Clear();
        SaveInputs();
        return Task.CompletedTask;
    }

    private Task RemoveSelectedInputsAsync()
    {
        ChangeInputs(SelectedInputPaths, add: false);
        SelectedInputPaths = [];
        RemoveSelectedInputsCommand.RaiseCanExecuteChanged();
        return Task.CompletedTask;
    }

    /// <summary>Adds what was dropped on the list of inputs: folders, and the files of the supported kinds. Ignored while a conversion
    /// runs.</summary>
    public void DropInputs(IEnumerable<string> paths)
    {
        if (IsRunning)
        {
            return;
        }

        _ = AddInputsAsync([.. paths.Where(path => System.IO.Directory.Exists(path)
            || (System.IO.File.Exists(path) && IsSupportedFile(path)))]);
    }

    /// <summary>Sets the output folder to the folder that was dropped (for a file, the folder it is in). Ignored while a conversion
    /// runs.</summary>
    public void DropOutput(IEnumerable<string> paths)
    {
        if (IsRunning)
        {
            return;
        }

        var path = paths.FirstOrDefault();
        var folder = path is null ? null : System.IO.Directory.Exists(path) ? path
            : System.IO.File.Exists(path) ? System.IO.Path.GetDirectoryName(path) : null;
        if (!string.IsNullOrEmpty(folder))
        {
            OutputFolder = folder;
        }
    }

    private static bool IsSupportedFile(string path) =>
        System.IO.Path.GetExtension(path).ToLowerInvariant() is ".docx" or ".xlsx" or ".pptx" or ".pdf";

    private Task BrowseOutputAsync()
    {
        if (PickFolder?.Invoke(FolderPurpose.Output) is { } folder)
        {
            OutputFolder = folder;
        }

        return Task.CompletedTask;
    }

    private void SaveInputs() => _store.Update(s => s.Input.Paths = [.. InputPaths]);

    private bool HasType(DocumentKind kind) => _store.Current.Input.Types.Contains(kind);

    private void SetType(DocumentKind kind, bool selected)
    {
        if (HasType(kind) == selected)
        {
            return;
        }

        _store.Update(s =>
        {
            s.Input.Types.Remove(kind);
            if (selected)
            {
                s.Input.Types.Add(kind);
            }
        });
        Raise(nameof(TypeDocx));
        Raise(nameof(TypeXlsx));
        Raise(nameof(TypePptx));
        Raise(nameof(TypePdf));
        Raise(nameof(PdfHintVisibility));
        Raise(nameof(ConditionSummaryText));
        RaiseOptions();
        RefreshInputFilter();
        UpdateRunCommands();
    }

    private void RaiseOptions()
    {
        foreach (var name in new[] { nameof(XlsxOptionsEnabled), nameof(PptxOptionsEnabled), nameof(PdfOptionsEnabled),
            nameof(XlsxOptionsTip), nameof(PptxOptionsTip), nameof(PdfOptionsTip) })
        {
            Raise(name);
        }
    }
}
