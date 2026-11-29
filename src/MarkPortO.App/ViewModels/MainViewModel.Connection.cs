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
    // ---- the connection of Step 3, chosen in a drop-down list ----

    /// <summary>The names of the connections of the settings, after the item of no connection.</summary>
    public IReadOnlyList<string> ConnectionItems => [UiText.Get("Conn_None"), .. _store.Current.Vlm.Connections.Select(c => c.Name)];

    /// <summary>The connection in use: 0 is none.</summary>
    public int ConnectionIndex
    {
        get
        {
            var index = _store.Current.Vlm.Connections.FindIndex(c
                => string.Equals(c.Name, _store.Current.Vlm.Selected, StringComparison.OrdinalIgnoreCase));
            return index < 0 ? 0 : index + 1;
        }

        set
        {
            var connections = _store.Current.Vlm.Connections;
            if (value < 0 || value > connections.Count)
            {
                return; // the list was replaced and nothing is chosen yet
            }

            var name = value == 0 ? string.Empty : connections[value - 1].Name;
            if (!string.Equals(name, _store.Current.Vlm.Selected, StringComparison.Ordinal))
            {
                _store.Update(s => s.Vlm.Selected = name);
                RaiseConnection();
            }
        }
    }

    private void RaiseConnection()
    {
        Raise(nameof(ConnectionInUse));
        Raise(nameof(ConnectionItems));
        Raise(nameof(ConnectionIndex));
        RaiseRereadState();
    }

    /// <summary>The prompts were changed in their window: the choices are shown again.</summary>
    public void RefreshPrompts()
    {
        foreach (var choice in PromptChoices)
        {
            choice.Refresh();
        }

        RaiseRereadState();
        Raise(nameof(PresetStateText));
    }
}
