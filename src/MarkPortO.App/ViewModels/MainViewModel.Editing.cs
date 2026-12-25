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
    // ---- what can be changed (FR-066) ----

    /// <summary>Nothing of the settings or the inputs can be changed while a conversion runs.</summary>
    public bool CanEdit => !IsRunning;

    /// <summary>A conversion of the output folder that can be resumed or retried is shown (FR-013e): its settings are used again.</summary>
    public bool HasPrevious => _previous is { CanResume: true } or { CanRetryFailed: true } || FileStates.ToResume(_entries).Count > 0;

    /// <summary>The list shows the files of the inputs and none of them has been converted into the output folder (FR-157).</summary>
    private bool ListIsNotConverted => Files.Count > 0 && Files.All(f => f.Entry is { State: FileState.NotConverted });

    /// <summary>
    /// The types, the range and the conversion (engine, DPI). A resume does not use them (it goes on with those of its run), but they can
    /// be
    /// changed while it can be done: "Reconvert all" uses them (FR-129).
    /// </summary>
    public bool CanEditNewRun => !IsRunning;

    /// <summary>"Write the results to a separate file" has a meaning only when Step 3 is on.</summary>
    public bool CanEditVlmSeparate => !IsRunning && Step3;

    public bool CanEditStep1Tables => !IsRunning && Step3;

    /// <summary>How the page image is written can be chosen while Step2 is on (FR-149).</summary>
    public bool CanEditPageImage => !IsRunning && Step2;

    /// <summary>The pages that Step3 reads, as written (FR-097). Not kept in the settings: it is for the one file that is
    /// converted.</summary>
    public string PageRangeText
    {
        get => _pageRangeText;
        set => Set(ref _pageRangeText, value);
    }

    /// <summary>The page range can be written when one file (not a folder) is the input and a new run can be set up.</summary>
    public bool CanEditPages => CanEditNewRun && IsOneFile;

    /// <summary>The input is one file, not a folder and not several.</summary>
    private bool? _singleInputIsFile;
    private bool IsOneFile => InputPaths.Count == 1 && (_singleInputIsFile ??= !Directory.Exists(InputPaths[0]));

    public string PagesTip =>
        !IsOneFile ? UiText.Get("Main_Cond_PagesOneFileTip")
        : !Step3 ? UiText.Get("Main_Cond_PagesStep3OffTip")
        : UiText.Get("Main_Cond_PagesTip");

    private void RaiseEditState()
    {
        Raise(nameof(CanEdit));
        Raise(nameof(HasPrevious));
        Raise(nameof(CanEditNewRun));
        Raise(nameof(CanEditVlmSeparate));
        Raise(nameof(CanEditStep1Tables));
        Raise(nameof(CanEditPageImage));
        Raise(nameof(CanEditPrompts));
        Raise(nameof(CanEditPages));
        Raise(nameof(PagesTip));
        Raise(nameof(PagesVisibility));
    }

    public bool IsRunning
    {
        get => _running;
        private set
        {
            if (Set(ref _running, value))
            {
                RaiseEditState();
                RaiseProgress();
                Raise(nameof(BusyVisibility));
                Raise(nameof(WaitVisibility));
                Raise(nameof(CanUse));
                Raise(nameof(CanReread));
                Raise(nameof(CanMarkSelectedForReread));
                RaiseRunTexts();
                foreach (var command in new[]
                {
                    StartCommand, StartChangedCommand, RedoAllCommand, InterruptCommand,
                    ResumeCommand, RereadCommand, RefreshFilesCommand, AddFilesCommand, AddFolderCommand, ClearInputsCommand,
                    RemoveSelectedInputsCommand, BrowseOutputCommand, ConnectionSettingsCommand, ExtractorSettingsCommand, PromptsCommand
                })
                {
                    command.RaiseCanExecuteChanged();
                }
            }
        }
    }

    public bool IsRefreshingFiles
    {
        get => _refreshingFiles;
        private set
        {
            if (Set(ref _refreshingFiles, value))
            {
                RefreshFilesCommand.RaiseCanExecuteChanged();
                Raise(nameof(BusyVisibility));
            }
        }
    }

    public System.Windows.Visibility BusyVisibility => IsRunning || IsRefreshingFiles
        ? System.Windows.Visibility.Visible
        : System.Windows.Visibility.Collapsed;

    /// <summary>How long the screen waits (reading the files, checking the inputs) before it says so in the middle of the window: a short
    /// wait is not shown.</summary>
    public static readonly TimeSpan WaitShownAfter = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// The screen is waiting for something before it can be used again, for longer than <see cref="WaitShownAfter"/>: a message in the
    /// middle of
    /// the window says what, and the window takes no clicks until it ends. Not while a conversion runs (it can be interrupted, and has its
    /// progress).
    /// </summary>
    public bool ShowsWait
    {
        get => _showsWait;
        private set
        {
            if (Set(ref _showsWait, value))
            {
                Raise(nameof(WaitVisibility));
                Raise(nameof(CanUse));
            }
        }
    }

    public System.Windows.Visibility WaitVisibility => ShowsWait && !IsRunning
        ? System.Windows.Visibility.Visible
        : System.Windows.Visibility.Collapsed;

    /// <summary>The window can be used (keys too): not while the message of a wait is shown (<see cref="WaitVisibility"/>).</summary>
    public bool CanUse => WaitVisibility != System.Windows.Visibility.Visible;

    /// <summary>What the screen is waiting for (<see cref="ShowsWait"/>).</summary>
    public string WaitMessage => _waitText();

    /// <summary>
    /// Runs <paramref name="work"/>, the screen waiting for it: after <see cref="WaitShownAfter"/>, <paramref name="message"/> is in the
    /// middle of
    /// the window until every wait has ended.
    /// </summary>
    internal async Task WhileWaitingAsync(Func<string> message, Func<Task> work)
    {
        _waitText = message;
        Raise(nameof(WaitMessage));
        if (_waits++ == 0)
        {
            _ = ShowWaitLaterAsync(++_waitTurn);
        }

        try
        {
            await work();
        }
        finally
        {
            if (--_waits == 0)
            {
                ShowsWait = false;
            }
        }
    }

    private async Task ShowWaitLaterAsync(int turn)
    {
        await Task.Delay(WaitShownAfter).ConfigureAwait(false);
        await _dispatcher.InvokeAsync(() =>
        {
            if (_waits > 0 && turn == _waitTurn)
            {
                ShowsWait = true;
            }
        });
    }
}
