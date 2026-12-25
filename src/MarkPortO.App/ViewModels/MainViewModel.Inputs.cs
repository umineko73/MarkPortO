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
    // ---- input and output ----

    private Task AddFilesAsync() => AddInputsAsync([.. PickFiles?.Invoke() ?? []]);

    private Task AddFolderAsync() =>
        PickFolder?.Invoke(FolderPurpose.Input) is { } folder ? AddInputsAsync([folder]) : Task.CompletedTask;

    /// <summary>
    /// Adds inputs in their order. When the earlier output folder or conditions of one of them differ from those of the first (FR-160), one
    /// question asks first: "Add" adds them (the output folder and the conditions stay those of the first), "Cancel" changes nothing.
    /// The records are read away from the screen, which waits for them (<see cref="ShowsWait"/>); inputs added while it waits are added
    /// after
    /// those, in turn (a drop is not lost).
    /// </summary>
    private Task AddInputsAsync(IReadOnlyList<string> paths) => _addTurn = AddInTurnAsync(_addTurn, paths, _inputsReplaced);

    // replaced: the count of _inputsReplaced when the add was asked for; the list put in whole since then does not take it.
    private async Task AddInTurnAsync(Task before, IReadOnlyList<string> paths, int replaced)
    {
        try
        {
            await before;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // what the inputs before met is theirs: these are still added
        }

        var adding = paths.Where(p
            => !InputPaths.Contains(p, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (adding.Count == 0 || replaced != _inputsReplaced)
        {
            return;
        }

        List<string> differences = [];
        IReadOnlyList<string> already = [.. InputPaths];
        await WhileWaitingAsync(() => UiText.Get("Busy_CheckingInputs"), async ()
            => differences = await Task.Run(() => AddDifferences(adding, already)));
        if (!IsRunning && replaced == _inputsReplaced) // the list it was checked against was not put in whole meanwhile
        {
            AddChecked(adding, differences);
        }
    }

    // Adds the inputs whose differences (AddDifferences) were found, asking first when there are any.
    private void AddChecked(List<string> adding, List<string> differences)
    {
        if (differences.Count > 0)
        {
            if (ConfirmAdd is { } confirm && !confirm(UiText.Get("Confirm_AddDifferent", string.Join(Environment.NewLine, differences))))
            {
                return;
            }

            _pendingNote = UiText.Get("Status_AddedAligned");
        }

        ChangeInputs(adding, add: true);
    }

    // A multi-file drop or removal needs one scan of the final list, not a scan of every prefix.
    private void ChangeInputs(IReadOnlyList<string> paths, bool add)
    {
        _keepList = true;
        try
        {
            foreach (var path in paths)
            {
                if (add)
                {
                    InputPaths.Add(path);
                }
                else
                {
                    InputPaths.Remove(path);
                }
            }
        }
        finally
        {
            _keepList = false;
        }

        SaveInputs();
        InputsChanged();
    }

    /// <summary>
    /// The added inputs whose earlier output folder or conditions differ from those of the first (FR-160), one line each. The first is that
    /// of
    /// the list, or else the one of the added inputs that would be the first. The conditions of the first are those of its record.
    /// </summary>
    internal List<string> AddDifferences(IReadOnlyList<string> adding, IReadOnlyList<string>? inputs = null)
    {
        var history = _store.Current.History;
        var output = _store.Current.Output.Folder;
        var before = inputs ?? [.. InputPaths];
        var first = PreviousState.FindFirst(output, before, history, out _)
            ?? PreviousState.FindFirst(output, [.. before, .. adding], history, out _);
        var lines = new List<string>();
        if (first is null)
        {
            return lines;
        }

        var firstConditions = PreviousState.ConditionsOf(first.Output, first.Input)?.Conditions;
        foreach (var input in adding.Where(a => !string.Equals(a, first.Input, StringComparison.OrdinalIgnoreCase)))
        {
            if (PreviousState.OfAdded(input, first.Output, history) is not { } added)
            {
                continue; // no record anywhere: a new file of the first's folder
            }

            var parts = new List<string>();
            if (!PreviousState.SameFolder(added.Output, first.Output))
            {
                parts.Add(UiText.Get("Add_OtherOutput", added.Output));
            }

            if (added.Conditions is { } conditions && firstConditions is { } wanted)
            {
                parts.AddRange(conditions.Differences(wanted));
            }

            if (parts.Count > 0)
            {
                lines.Add(
                    $"{Path.GetFileName(input.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}: "
                    + $"{string.Join(UiText.Get("List_Separator"), parts)}");
            }
        }

        return lines;
    }
}
