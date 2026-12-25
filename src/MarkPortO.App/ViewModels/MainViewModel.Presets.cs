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
    // ---- presets of the conversion (FR-151) ----

    /// <summary>One item of the list of presets: the name that is saved, and the name that is shown. A rename changes the item, not the
    /// list.</summary>
    public sealed class PresetItem(string name, string display) : ObservableObject
    {
        public string Name { get; private set; } = name;

        public string Display { get; private set; } = display;

        /// <summary>The name that is shown: what a screen reader says for the item, and the text of the closed drop-down list.</summary>
        public override string ToString() => Display;

        internal void Change(string name, string display)
        {
            if (Name != name)
            {
                Name = name;
                Raise(nameof(Name));
            }

            if (Display != display)
            {
                Display = display;
                Raise(nameof(Display));
            }
        }
    }

    /// <summary>"Custom" (no preset), the built-in presets, then the presets of the user.</summary>
    /// <remarks>
    /// One list, whose items are changed in place (<see cref="SyncPresetItems"/>). A new list each time made the drop-down list choose
    /// again, which set
    /// <see cref="PresetIndex"/> again and again until the stack overflowed when "Custom" was chosen; and a replaced list lost the choice
    /// after a rename.
    /// </remarks>
    public ObservableCollection<PresetItem> PresetItems
    {
        get
        {
            if (_presetItems.Count == 0)
            {
                SyncPresetItems();
            }

            return _presetItems;
        }
    }

    private readonly ObservableCollection<PresetItem> _presetItems = [];
    private bool _applyingPreset;

    /// <summary>
    /// Makes the items of the list say the presets now and the words of the screen now. An item is kept while its preset is there (by its
    /// name), so the
    /// drop-down list keeps its choice: only the item of a deleted preset goes, and a new one is added. A rename changes its item first
    /// (<see cref="RenamePreset"/>).
    /// </summary>
    private void SyncPresetItems()
    {
        (string Name, string Display)[] fixedItems =
        [
            (string.Empty, UiText.Get("Preset_Custom")),
            .. ConversionPreset.BuiltIn.Select(p => (p.Name, ConversionPreset.DisplayName(p.Name))),
        ];
        for (var i = 0; i < fixedItems.Length; i++)
        {
            if (i < _presetItems.Count)
            {
                _presetItems[i].Change(fixedItems[i].Name, fixedItems[i].Display);
            }
            else
            {
                _presetItems.Add(new PresetItem(fixedItems[i].Name, fixedItems[i].Display));
            }
        }

        var users = _store.Current.Presets.Select(p => p.Name).ToList();
        for (var i = _presetItems.Count - 1; i >= fixedItems.Length; i--)
        {
            if (!users.Contains(_presetItems[i].Name, StringComparer.OrdinalIgnoreCase))
            {
                _presetItems.RemoveAt(i);
            }
        }

        for (var k = 0; k < users.Count; k++)
        {
            var at = fixedItems.Length + k;
            var found = -1;
            for (var i = fixedItems.Length; i < _presetItems.Count; i++)
            {
                if (string.Equals(_presetItems[i].Name, users[k], StringComparison.OrdinalIgnoreCase))
                {
                    found = i;
                    break;
                }
            }

            if (found < 0)
            {
                _presetItems.Insert(at, new PresetItem(users[k], users[k]));
                continue;
            }

            if (found != at)
            {
                _presetItems.Move(found, at);
            }

            _presetItems[at].Change(users[k], users[k]); // the same name in other capitals
        }
    }

    /// <summary>The chosen preset in <see cref="PresetItems"/>. Choosing one puts its values into the settings; "Custom" changes
    /// nothing.</summary>
    public int PresetIndex
    {
        get
        {
            var items = PresetItems;
            var index = items.ToList().FindIndex(i
                => i.Name.Length > 0 && string.Equals(i.Name, _store.Current.PresetSelected, StringComparison.OrdinalIgnoreCase));
            return index < 0 ? 0 : index;
        }

        set
        {
            var items = PresetItems;
            if (_applyingPreset || value < 0 || value >= items.Count)
            {
                return; // the drop-down list chooses again while the settings are shown again, or the list was replaced
            }

            if (value == 0)
            {
                // "Custom": the settings stay as they are; only the name of the preset is forgotten.
                if (_store.Current.PresetSelected.Length > 0)
                {
                    _store.Update(s => s.PresetSelected = string.Empty);
                    RaisePresetChoice();
                }

                return;
            }

            if (value == PresetIndex && !IsPresetModified)
            {
                return;
            }

            ApplyPreset(items[value].Name);
        }
    }

    /// <summary>
    /// The chosen item, for the drop-down list. When the list is replaced (a preset saved, renamed or deleted), the drop-down list is given
    /// the item of
    /// the new list: bound to the place or to the name, it kept a choice that did not change and showed nothing.
    /// </summary>
    public PresetItem? SelectedPreset
    {
        get => PresetItems[PresetIndex];
        set
        {
            if (value is null)
            {
                return; // nothing is chosen while the list is replaced: that is not "Custom"
            }

            var index = PresetItems.ToList().FindIndex(i => string.Equals(i.Name, value.Name, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                PresetIndex = index;
            }
        }
    }

    private void RaisePresetChoice()
    {
        Raise(nameof(PresetIndex));
        Raise(nameof(SelectedPreset));
        Raise(nameof(PresetStateText));
    }

    /// <summary>Puts the values of the preset of this name into the settings (empty: no preset, the settings stay) and shows them all
    /// again.</summary>
    public void ApplyPreset(string name)
    {
        if (IsRunning)
        {
            return;
        }

        _store.Update(s =>
        {
            ConversionPreset.Find(s, name)?.ApplyTo(s);
            s.PresetSelected = ConversionPreset.Find(s, name)?.Name ?? string.Empty;
        });
        _applyingPreset = true;
        try
        {
            _dpiText = _store.Current.Images.Dpi.ToString(CultureInfo.InvariantCulture);
            // the box keeps its own text: it would show the DPI from before
            Raise(string.Empty); // every setting of the steps may have changed
            RefreshEntriesForSteps();
            RefreshPrompts();
        }
        finally
        {
            _applyingPreset = false;
        }
    }

    /// <summary>The settings were changed after the preset was chosen.</summary>
    private bool IsPresetModified => ConversionPreset.Find(_store.Current, _store.Current.PresetSelected) is { } preset
        && !preset.Matches(_store.Current);

    /// <summary>"(changed)" after the name of the preset when the settings no longer have its values; empty otherwise.</summary>
    public string PresetStateText =>
        IsPresetModified ? UiText.Get("Preset_Modified")
        : _workSetName is { } workSet && _store.Current.PresetSelected.Length == 0
            ? UiText.Get("Preset_WorkSet", workSet) + (JsonDefaults.Serialize(ConditionSet.From(_store.Current)) == _workSetConditions
                ? string.Empty : " " + UiText.Get("Preset_Modified"))
        : _store.IsHoldingConditions && _store.Current.PresetSelected.Length == 0 ? UiText.Get("Preset_Previous")
        : string.Empty;

    /// <summary>The conditions were put into the settings from elsewhere (an earlier conversion, a work set): every item is shown
    /// again.</summary>
    private void RaiseAllConditions()
    {
        _applyingPreset = true;
        try
        {
            _dpiText = _store.Current.Images.Dpi.ToString(CultureInfo.InvariantCulture);
            Raise(string.Empty);
            RefreshPrompts();
            RaiseConnection();
        }
        finally
        {
            _applyingPreset = false;
        }

        UpdateRunCommands();
    }

    /// <summary>Saves the settings now as a preset of the user with this name (an existing one of the same name is replaced) and chooses
    /// it.</summary>
    public void SavePreset(string name)
    {
        var trimmed = name.Trim();
        _store.Update(s =>
        {
            // A preset of the same name is replaced where it is, so the list keeps its order.
            var index = s.Presets.FindIndex(p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                s.Presets[index] = ConversionPreset.From(s, trimmed);
            }
            else
            {
                s.Presets.Add(ConversionPreset.From(s, trimmed));
            }

            s.PresetSelected = trimmed;
        });
        SyncPresetItems();
        RaisePresetChoice();
    }

    /// <summary>Renames a preset of the user; the choice follows it.</summary>
    public void RenamePreset(string oldName, string newName)
    {
        var trimmed = newName.Trim();
        _store.Update(s =>
        {
            if (s.Presets.FirstOrDefault(p => string.Equals(p.Name, oldName, StringComparison.OrdinalIgnoreCase)) is { } preset)
            {
                preset.Name = trimmed;
                if (string.Equals(s.PresetSelected, oldName, StringComparison.OrdinalIgnoreCase))
                {
                    s.PresetSelected = trimmed;
                }
            }
        });

        // The item is renamed, not replaced: the drop-down list keeps showing it when it is the chosen one.
        _presetItems.Skip(1 + ConversionPreset.BuiltIn.Count).FirstOrDefault(i
            => string.Equals(i.Name, oldName, StringComparison.OrdinalIgnoreCase))?.Change(trimmed, trimmed);
        SyncPresetItems();
        RaisePresetChoice();
    }

    /// <summary>Deletes a preset of the user; when it was chosen, the choice becomes "Custom" (the settings stay).</summary>
    public void DeletePreset(string name)
    {
        _store.Update(s =>
        {
            s.Presets.RemoveAll(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (string.Equals(s.PresetSelected, name, StringComparison.OrdinalIgnoreCase))
            {
                s.PresetSelected = string.Empty;
            }
        });

        // The choice moves first, then the item goes: a chosen item that goes leaves the drop-down list with nothing chosen.
        RaisePresetChoice();
        SyncPresetItems();
        RaisePresetChoice();
    }

    /// <summary>The names of the presets of the user, for the window that manages them.</summary>
    public IReadOnlyList<string> UserPresetNames => [.. _store.Current.Presets.Select(p => p.Name)];

    /// <summary>A preset of the user, or a built-in one, already has this name.</summary>
    public bool PresetExists(string name) => ConversionPreset.Find(_store.Current, name) is not null;

    /// <summary>Write the description of the structure at the top of the Markdown (FR-151).</summary>
    public bool StructureNote
    {
        get => _store.Current.Output.StructureNote;
        set
        {
            _store.Update(s => s.Output.StructureNote = value);
            Raise();
        }
    }

    /// <summary>Write an xlsx as one Markdown for each sheet (FR-153).</summary>
    public bool ExcelPerSheet
    {
        get => _store.Current.Output.ExcelPerSheet;
        set
        {
            _store.Update(s => s.Output.ExcelPerSheet = value);
            Raise();
        }
    }

    /// <summary>How the tables are written (FR-160): 0 the notePM style, 1 plain pipe tables, 2 HTML tables.</summary>
    public int TableStyleIndex
    {
        get => (int)_store.Current.Output.TableStyle;
        set
        {
            if (value is >= 0 and <= 2)
            {
                _store.Update(s => s.Output.TableStyle = (TableStyle)value);
            }

            Raise();
        }
    }

    /// <summary>How the equations are written (FR-200): 0 a line of text, 1 LaTeX.</summary>
    public int MathStyleIndex
    {
        get => (int)_store.Current.Output.MathStyle;
        set
        {
            if (value is >= 0 and <= 1)
            {
                _store.Update(s => s.Output.MathStyle = (MathStyle)value);
            }

            Raise();
        }
    }

    /// <summary>Write the chunks for retrieval next to the Markdown, as <c>&lt;name&gt;_chunks.jsonl</c> (FR-152).</summary>
    public bool Chunks
    {
        get => _store.Current.Output.Chunks;
        set
        {
            _store.Update(s => s.Output.Chunks = value);
            Raise();
        }
    }

    /// <summary>The budgets that the screen offers for the chunks (FR-190); 0 is none.</summary>
    private static readonly int[] ChunkBudgetOffers = [0, 256, 512, 1024, 2048];

    /// <summary>The token budget of the chunks (FR-190). A value that the settings file or the command line gave (64 to 8192) is shown
    /// as it is and never rounded; a value out of that range is not accepted from the screen.</summary>
    public int ChunkTokenBudget
    {
        get => _store.Current.Output.ChunkTokenBudget;
        set
        {
            if (value == 0 || value is >= SettingsLimits.MinChunkTokens and <= SettingsLimits.MaxChunkTokens)
            {
                _store.Update(s => s.Output.ChunkTokenBudget = value);
            }

            Raise();
            Raise(nameof(ChunkBudgetChoices));
        }
    }

    /// <summary>The choices: the budgets that are offered, and the one of the settings when it is not one of them.</summary>
    public IReadOnlyList<int> ChunkBudgetChoices
    {
        get
        {
            var now = _store.Current.Output.ChunkTokenBudget;
            return ChunkBudgetOffers.Contains(now) ? ChunkBudgetOffers : [.. ChunkBudgetOffers.Append(now).Order()];
        }
    }

    public bool CanEditPrompts => CanEdit && Step3;
}
