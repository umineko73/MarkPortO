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
using MarkPortO.App.Services;
using MarkPortO.Core.Export;
using Microsoft.Win32;

namespace MarkPortO.App;

/// <summary>Copies a finished output to a new folder or ZIP to take to another PC (FR-230). The output and its state are only read.</summary>
public partial class PortableExportWindow : Window
{
    private CancellationTokenSource? _running;

    public PortableExportWindow(string outputFolder)
    {
        InitializeComponent();
        SourceBox.Text = outputFolder;
        Closing += (_, e) =>
        {
            if (_running is not null)
            {
                e.Cancel = true; // stop first: a half-written copy is removed by the stop
            }
        };
    }

    private PortableExportRequest Request() =>
        new(SourceBox.Text.Trim(), DestinationBox.Text.Trim(), ZipBox.IsChecked == true, ChunksBox.IsChecked == true,
            VlmBox.IsChecked == true, AllowBox.IsChecked == true);

    private bool HasPaths()
    {
        if (SourceBox.Text.Trim().Length > 0 && DestinationBox.Text.Trim().Length > 0)
        {
            return true;
        }

        ResultBox.Text = UiText.Get("Export_NeedPaths");
        return false;
    }

    private string? Pick()
    {
        var dialog = new OpenFolderDialog { Title = UiText.Get("Dialog_SelectFolder") };
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    private void OnBrowseSourceClick(object sender, RoutedEventArgs e)
    {
        if (Pick() is { } folder)
        {
            SourceBox.Text = folder;
        }
    }

    private void OnBrowseDestinationClick(object sender, RoutedEventArgs e)
    {
        if (Pick() is not { } parent)
        {
            return;
        }

        var name = System.IO.Path.GetFileName(SourceBox.Text.Trim().TrimEnd('\\', '/'));
        var stem = string.IsNullOrEmpty(name) ? "export" : name + "-export";
        DestinationBox.Text = System.IO.Path.Combine(parent, stem);
    }

    private static string Describe(ExportPlan plan)
    {
        var text = new StringBuilder();
        if (!plan.IsBlocked)
        {
            text.AppendLine(UiText.Get("Export_Summary", plan.Documents.Count, plan.Files.Count, plan.TotalBytes.ToString("N0"), plan.LeftOut));
        }

        foreach (var issue in plan.Issues)
        {
            var tag = issue.Severity switch
            {
                ExportSeverity.Blocked => UiText.Get("Export_Blocked"),
                ExportSeverity.Incomplete => UiText.Get("Export_Incomplete"),
                _ => UiText.Get("Export_Notice"),
            };
            text.AppendLine($"{tag}  {issue.Message}" + (issue.File is null ? string.Empty : $" ({issue.File})"));
        }

        if (!plan.IsBlocked)
        {
            text.AppendLine(UiText.Get("Export_Destination_Is", plan.ResolvedDestination));
            if (plan.IsIncomplete && !plan.Request.AllowIncomplete)
            {
                text.AppendLine(UiText.Get("Export_NeedAllow"));
            }
        }

        return text.ToString();
    }

    private async void OnPlanClick(object sender, RoutedEventArgs e)
    {
        if (!HasPaths())
        {
            return;
        }

        var request = Request();
        ResultBox.Text = UiText.Get("Export_Planning");
        ResultBox.Text = Describe(await Task.Run(() => PortableExporter.Plan(request)));
    }

    private async void OnRunClick(object sender, RoutedEventArgs e)
    {
        if (!HasPaths())
        {
            return;
        }

        var request = Request();
        var plan = await Task.Run(() => PortableExporter.Plan(request));
        if (!plan.CanExecute)
        {
            ResultBox.Text = Describe(plan);
            return;
        }

        _running = new CancellationTokenSource();
        var token = _running.Token;
        SetBusy(true);
        var progress = new Progress<ExportProgress>(p => ResultBox.Text = UiText.Get("Export_Progress", p.Done, p.Total, p.Path));
        try
        {
            var result = await Task.Run(() => PortableExporter.Execute(plan, progress, token));
            ResultBox.Text = Describe(plan) + Environment.NewLine
                + (result.Success
                    ? (plan.IsIncomplete
                        ? UiText.Get("Export_DoneIncomplete", result.FileCount, result.Destination ?? string.Empty)
                        : UiText.Get("Export_Done", result.FileCount, result.Destination ?? string.Empty))
                    : UiText.Get("Export_Failed", result.Error ?? string.Empty));
        }
        finally
        {
            _running.Dispose();
            _running = null;
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        PlanButton.IsEnabled = !busy;
        RunButton.IsEnabled = !busy;
        StopButton.IsEnabled = busy;
    }

    private void OnStopClick(object sender, RoutedEventArgs e) => _running?.Cancel();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
