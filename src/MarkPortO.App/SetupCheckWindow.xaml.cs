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

using System.Text;
using System.Windows;
using MarkPortO.Core.Diagnostics;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Settings;
using MarkPortO.App.Services;

namespace MarkPortO.App;

/// <summary>What the chosen conditions need on this PC (FR-220). It looks only; nothing is started, sent, installed or changed.</summary>
public partial class SetupCheckWindow : Window
{
    private readonly Func<AppSettings> _settings;
    private SetupReport? _report;

    public sealed record Row(string Mark, string Title, string Detail, string? Remedy)
    {
        public Visibility RemedyVisibility => string.IsNullOrEmpty(Remedy) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <param name="settings">The settings as they are now on the screen; read again at every check.</param>
    public SetupCheckWindow(Func<AppSettings> settings)
    {
        InitializeComponent();
        _settings = settings;
        Loaded += async (_, _) => await CheckAsync();
    }

    private async Task CheckAsync()
    {
        Summary.Text = UiText.Get("Setup_Checking");
        var snapshot = _settings();
        _report = await Task.Run(() => SetupCheck.Run(snapshot));
        Rows.ItemsSource = _report.Items.Select(i => new Row(
            i.Status switch { SetupStatus.Ok => "OK", SetupStatus.Notice => "!", _ => "NG" }, i.Title, i.Detail,
            i.Status == SetupStatus.Ok ? null : i.Remedy)).ToList();
        Summary.Text = _report.IsReady ? UiText.Get("Setup_Ready") : UiText.Get("Setup_NotReady");
    }

    private async void OnRecheckClick(object sender, RoutedEventArgs e) => await CheckAsync();

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (_report is null)
        {
            return;
        }

        var text = new StringBuilder();
        foreach (var item in _report.Items)
        {
            text.AppendLine($"[{item.Status}] {item.Title}: {item.Detail}");
            if (item.Remedy is not null && item.Status != SetupStatus.Ok)
            {
                text.AppendLine("  -> " + item.Remedy);
            }
        }

        Clipboard.SetText(text.ToString());
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
