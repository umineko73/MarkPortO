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
    // ---- settings the user can change (each is saved as soon as it changes) ----

    public string OutputFolder
    {
        get => _store.Current.Output.Folder;
        set
        {
            if (value != _store.Current.Output.Folder)
            {
                _store.Update(s => s.Output.Folder = value);
                Raise();
                UpdateRunCommands();
                _ = RefreshPreviousAsync(showFiles: true);
            }
        }
    }

    public bool TypeDocx { get => HasType(DocumentKind.Docx); set => SetType(DocumentKind.Docx, value); }

    public bool TypeXlsx { get => HasType(DocumentKind.Xlsx); set => SetType(DocumentKind.Xlsx, value); }

    public bool TypePptx { get => HasType(DocumentKind.Pptx); set => SetType(DocumentKind.Pptx, value); }

    public bool TypePdf { get => HasType(DocumentKind.Pdf); set => SetType(DocumentKind.Pdf, value); }

    // The extractor for each kind of file (FR-111): the external commands are written in settings.json. The choices are shown only when
    // there are some.
    public sealed record ExtractorItem(string Name, string Display);

    public IReadOnlyList<ExtractorItem> ExtractorChoices =>
        [new(string.Empty, UiText.Get("Main_Cond_ExtractorBuiltIn")), .. _store.Current.Extractors.Select(e
            => new ExtractorItem(e.Name, e.Name))];

    public System.Windows.Visibility ExtractorVisibility
        => _store.Current.Extractors.Count > 0 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    public string ExtractorDocx { get => _store.Current.Input.Extractors.Docx; set => SetExtractor(DocumentKind.Docx, value); }

    public string ExtractorXlsx { get => _store.Current.Input.Extractors.Xlsx; set => SetExtractor(DocumentKind.Xlsx, value); }

    public string ExtractorPptx { get => _store.Current.Input.Extractors.Pptx; set => SetExtractor(DocumentKind.Pptx, value); }

    public string ExtractorPdf { get => _store.Current.Input.Extractors.Pdf; set => SetExtractor(DocumentKind.Pdf, value); }

    // The options beside a kind are for the built-in extraction; they do nothing to the Markdown of an extractor, so they are off while one
    // is chosen.
    public bool XlsxOptionsEnabled => ExtractorXlsx.Length == 0;

    public bool PptxOptionsEnabled => ExtractorPptx.Length == 0;

    public bool PdfOptionsEnabled => ExtractorPdf.Length == 0;

    public string XlsxOptionsTip => ExtractorXlsx.Length == 0 ? string.Empty : UiText.Get("Main_Cond_OptionsOffTip");

    public string PptxOptionsTip => ExtractorPptx.Length == 0 ? string.Empty : UiText.Get("Main_Cond_OptionsOffTip");

    public string PdfOptionsTip => ExtractorPdf.Length == 0 ? string.Empty : UiText.Get("Main_Cond_OptionsOffTip");

    private void SetExtractor(DocumentKind kind, string? name)
    {
        _store.Update(s => s.Input.Extractors.Set(kind, name ?? string.Empty));
        Raise(kind switch { DocumentKind.Docx => nameof(ExtractorDocx), DocumentKind.Xlsx => nameof(ExtractorXlsx),
            DocumentKind.Pptx => nameof(ExtractorPptx), _ => nameof(ExtractorPdf) });
        RaiseOptions();
    }

    /// <summary>Use the text layer of a PDF next to its page images (FR-076).</summary>
    public bool UsePdfText
    {
        get => _store.Current.Input.UsePdfText;
        set
        {
            _store.Update(s => s.Input.UsePdfText = value);
            Raise();
        }
    }

    /// <summary>A PDF is read best through its image: tell it when the PDF is chosen and Step3 is off.</summary>
    public System.Windows.Visibility PdfHintVisibility =>
        TypePdf && !Step3 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    public bool Recurse
    {
        get => _store.Current.Input.Recurse;
        set
        {
            if (Recurse == value)
            {
                return;
            }

            _store.Update(s => s.Input.Recurse = value);
            Raise();
            RefreshInputFilter();
        }
    }

    /// <summary>Where the output of a folder goes (FR-154): 0 makes a folder of its name, 1 puts what is in it straight into the output
    /// folder.</summary>
    public int FolderLayoutIndex
    {
        get => _store.Current.Output.FolderLayout == FolderLayout.Contents ? 1 : 0;
        set
        {
            if (FolderLayoutIndex == value)
            {
                return;
            }

            _store.Update(s => s.Output.FolderLayout = value == 1 ? FolderLayout.Contents : FolderLayout.Folder);
            Raise();
            if (InputPaths.Count > 1)
            {
                RefreshInputFilter();
            }

            UpdateRunCommands();
        }
    }

    public bool IncludeOffSlideText
    {
        get => _store.Current.Input.IncludeOffSlideText;
        set
        {
            _store.Update(s => s.Input.IncludeOffSlideText = value);
            Raise();
        }
    }

    /// <summary>Write bold text between ** and italic text between * (FR-101).</summary>
    public bool Emphasis
    {
        get => _store.Current.Input.Emphasis;
        set
        {
            _store.Update(s => s.Input.Emphasis = value);
            Raise();
        }
    }

    /// <summary>Save the pictures of a docx, pptx or xlsx in pictures/ and refer to them from the Markdown (FR-133 to FR-135).</summary>
    public bool ExtractPictures
    {
        get => _store.Current.Input.ExtractPictures;
        set
        {
            _store.Update(s => s.Input.ExtractPictures = value);
            Raise();
        }
    }

    /// <summary>Cut the drawn shapes of a pptx or xlsx out of the page image into pictures/ (FR-136).</summary>
    public bool ExtractShapes
    {
        get => _store.Current.Input.ExtractShapes;
        set
        {
            _store.Update(s => s.Input.ExtractShapes = value);
            Raise();
        }
    }

    /// <summary>Cut the shapes and pictures that are near one another, or on the same row, out as one picture (pptx).</summary>
    public bool GroupNearShapes
    {
        get => _store.Current.Input.GroupNearShapes;
        set
        {
            _store.Update(s => s.Input.GroupNearShapes = value);
            Raise();
        }
    }

    /// <summary>Write a chart as a picture before its values (Word); off, only the values (enough for RAG).</summary>
    public bool ChartPictures
    {
        get => _store.Current.Input.ChartPictures;
        set
        {
            _store.Update(s => s.Input.ChartPictures = value);
            Raise();
        }
    }

    public bool IncludeHiddenSheets
    {
        get => _store.Current.Input.IncludeHiddenSheets;
        set
        {
            _store.Update(s => s.Input.IncludeHiddenSheets = value);
            Raise();
        }
    }

    public bool IncludeHiddenSlides
    {
        get => _store.Current.Input.IncludeHiddenSlides;
        set
        {
            _store.Update(s => s.Input.IncludeHiddenSlides = value);
            Raise();
        }
    }

    public bool Step2
    {
        get => _store.Current.Steps.Step2;
        set
        {
            _store.Update(s => s.Steps.Step2 = value);
            Raise();
            RefreshEntriesForSteps();
            Raise(nameof(CanEditPageImage));
        }
    }

    /// <summary>The engines found on this computer. The combo box lists only these.</summary>
    public ObservableCollection<EngineChoice> EngineChoices { get; } = [];

    /// <summary>The engine in use. It is always one of <see cref="EngineChoices"/>, or null when none is installed.</summary>
    public EngineKind? SelectedEngine
    {
        get => EngineChoices.Any(c => c.Kind == _store.Current.Engine.Kind) ? _store.Current.Engine.Kind : null;
        set
        {
            if (value is { } kind && kind != _store.Current.Engine.Kind)
            {
                _store.Update(s => s.Engine.Kind = kind);
                Raise();
            }
        }
    }

    /// <summary>Checks which engines are installed and fills the combo box. A saved engine that is gone is replaced.</summary>
    private Func<string>? DetectEngines()
    {
        var engine = _store.Current.Engine;
        var found = new List<EngineChoice>();
        foreach (var (kind, name) in new[] { (EngineKind.Office, "Microsoft Office"), (EngineKind.LibreOffice, "LibreOffice") })
        {
            var candidate = EngineFactory.Create(new EngineSettings { Kind = kind, LibreOfficePath = engine.LibreOfficePath });
            try
            {
                if (candidate.CheckAvailability().IsAvailable)
                {
                    found.Add(new EngineChoice(kind, name));
                }
            }
            finally
            {
                (candidate as IDisposable)?.Dispose();
            }
        }

        foreach (var choice in found)
        {
            EngineChoices.Add(choice);
        }

        if (found.Count == 0)
        {
            return () => UiText.Get("Status_NoEngine");
        }
        else if (found.All(c => c.Kind != engine.Kind))
        {
            var fallback = found[0];
            _store.Update(s => s.Engine.Kind = fallback.Kind);
            var was = engine.Kind == EngineKind.Office ? "Microsoft Office" : "LibreOffice";
            return () => UiText.Get("Status_EngineChanged", was, fallback.Name);
        }

        return null;
    }

    // ---- language and theme (FR-032, FR-033, FR-035) ----

    public bool LanguageIsJapanese => _store.Current.Ui.Language == LanguageResolver.Japanese;

    public bool LanguageIsEnglish => _store.Current.Ui.Language == LanguageResolver.English;

    public bool LanguageIsSystem => !LanguageIsJapanese && !LanguageIsEnglish;

    public bool ThemeIsLight => _store.Current.Ui.Theme == UiSettings.LightTheme;

    public bool ThemeIsDark => _store.Current.Ui.Theme == UiSettings.DarkTheme;

    public bool ThemeIsSystem => !ThemeIsLight && !ThemeIsDark;

    /// <summary>Changes the theme of the screen at once and saves it (<c>system</c>, <c>light</c> or <c>dark</c>).</summary>
    public void SetTheme(string setting)
    {
        _store.Update(s => s.Ui.Theme = setting);
        ThemeService.Apply(setting);
        Raise(nameof(ThemeIsLight));
        Raise(nameof(ThemeIsDark));
        Raise(nameof(ThemeIsSystem));
    }

    /// <summary>Changes the language of the screen at once and saves it (<c>system</c>, <c>ja</c> or <c>en</c>).</summary>
    public void SetLanguage(string setting)
    {
        _store.Update(s => s.Ui.Language = setting);
        LanguageService.Apply(setting);
        Raise(nameof(LanguageIsJapanese));
        Raise(nameof(LanguageIsEnglish));
        Raise(nameof(LanguageIsSystem));
        SyncPresetItems(); // the names of "Custom" and of the built-in presets
        RaiseConnection();
        Raise(nameof(ConditionSummaryText));
        Raise(nameof(WaitMessage));
        RaiseRunTexts();
        Status = _statusSource();
        if (!IsRunning)
        {
            // The texts of the list were made in the earlier language: make them again.
            foreach (var file in Files)
            {
                file.Reproject();
            }
        }
    }

    // The three choices of how the pages of an Excel sheet are cut (FR-073) are radio buttons: each one is true when it is chosen.
    public bool ExcelColumns
    {
        get => _store.Current.Images.ExcelRange == ExcelRange.Columns;
        set => ChooseExcelRange(value, ExcelRange.Columns);
    }

    public bool ExcelSheet
    {
        get => _store.Current.Images.ExcelRange == ExcelRange.Sheet;
        set => ChooseExcelRange(value, ExcelRange.Sheet);
    }

    public bool ExcelPrintArea
    {
        get => _store.Current.Images.ExcelRange == ExcelRange.PrintArea;
        set => ChooseExcelRange(value, ExcelRange.PrintArea);
    }

    private void ChooseExcelRange(bool chosen, ExcelRange range)
    {
        if (chosen && _store.Current.Images.ExcelRange != range)
        {
            _store.Update(s => s.Images.ExcelRange = range);
            Raise(nameof(ExcelColumns));
            Raise(nameof(ExcelSheet));
            Raise(nameof(ExcelPrintArea));
        }
    }

    /// <summary>Changes the theme at once and saves it (<c>system</c>, <c>light</c> or <c>dark</c>).</summary>
    public string DpiText
    {
        get => _dpiText;
        set
        {
            if (!Set(ref _dpiText, value))
            {
                return;
            }

            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var dpi)
                && dpi is >= SettingsLimits.MinDpi and <= SettingsLimits.MaxDpi)
            {
                _store.Update(s => s.Images.Dpi = dpi);
                SetStatus(() => UiText.Get("Status_DpiSet", dpi));
            }
            else
            {
                var kept = _store.Current.Images.Dpi;
                SetStatus(() => UiText.Get("Status_DpiInvalid", SettingsLimits.MinDpi, SettingsLimits.MaxDpi, kept));
                OpenCondition("dpi");
            }
        }
    }
}
