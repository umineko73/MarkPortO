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
using MarkPortO.App.ViewModels;
using MarkPortO.Core.Extraction;
using MarkPortO.Core.Settings;

namespace MarkPortO.App.Tests;

/// <summary>FR-170 on the screen of the extractor settings: the page file is saved with the extractor, and "Try" does not call a missing or wrong one good.</summary>
public sealed class ExtractorPagesViewModelTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MarkPortO.App.Tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private (SettingsStore Store, ExtractorEditorViewModel Editor) Open()
    {
        Directory.CreateDirectory(_folder);
        var store = new SettingsStore(Path.Combine(_folder, "settings.json"));
        var profile = new ExtractorProfile { Name = "t", Command = "cmd.exe", Args = ["{input}", "{outdir}"] };
        store.Update(s => s.Extractors.Add(profile));
        return (store, new ExtractorEditorViewModel(profile, store, () => { }));
    }

    [Fact]
    public void ThePageFile_IsSavedWithTheExtractor_AndComesBackWhenTheSettingsAreRead()
    {
        var (store, editor) = Open();

        editor.PagesFile = "  pages.json ";
        store.Flush();

        Assert.Equal("pages.json", editor.PagesFile);
        var read = new SettingsStore(store.FilePath);
        read.Load();
        Assert.Equal("pages.json", read.Current.Extractors.Single().PagesFile);
        Assert.Equal(string.Empty, editor.Problem);
    }

    [Fact]
    public void AnEmptyPageFile_IsNotAsked_AndIsSavedAsNone()
    {
        var (store, editor) = Open();
        editor.PagesFile = "pages.json";

        editor.PagesFile = "   ";
        store.Flush();

        var read = new SettingsStore(store.FilePath);
        read.Load();
        Assert.Null(read.Current.Extractors.Single().PagesFile);
    }

    [Fact]
    public void ACopyOfTheProfile_KeepsThePageFile()
    {
        var (_, editor) = Open();
        editor.PagesFile = "pages.json";

        var copy = MarkPortO.Core.Jobs.Models.JsonDefaults.Deserialize<ExtractorProfile>(MarkPortO.Core.Jobs.Models.JsonDefaults.Serialize(editor.Profile))!;

        Assert.Equal("pages.json", copy.PagesFile);
    }

    [Fact]
    public void APageFileThatIsNotAPlainName_IsShownAsAProblem_AndThePageFileWithoutAPlaceholderToo()
    {
        var (_, editor) = Open();

        editor.PagesFile = "a/b.json";
        Assert.NotEqual(string.Empty, editor.Problem);

        editor.PagesFile = "pages.json";
        Assert.Equal(string.Empty, editor.Problem);
        editor.Profile.Args = ["{input}", "-o", "{output}"];
        editor.PagesFile = "other.json"; // refreshes the problem
        Assert.NotEqual(string.Empty, editor.Problem);
    }

    [Fact]
    public void TheTryLine_SaysWhatBecameOfThePageFile()
    {
        var markdown = "text" + (char)10;
        var ok = "{\"version\":1,\"markdownSha256\":\"" + ExtractorPagesFile.Sha256(markdown) + "\",\"spans\":[{\"start\":0,\"end\":4,\"page\":1}]}";
        var none = new ExtractorResult(markdown, 0, 0, "", _folder, null);

        Assert.Equal(string.Empty, ExtractorEditorViewModel.PagesStatus(none)); // not asked for: nothing is said
        Assert.Contains("Ext_TryPagesMissing", ExtractorEditorViewModel.PagesStatus(none with { PagesFile = "p", PagesMissing = true }), StringComparison.Ordinal);
        Assert.Contains("Ext_TryPagesRejected", ExtractorEditorViewModel.PagesStatus(none with { PagesFile = "p", PagesProblem = "it is a link" }), StringComparison.Ordinal);
        Assert.Contains("Ext_TryPagesRejected", ExtractorEditorViewModel.PagesStatus(none with { PagesFile = "p", PagesJson = "{ bad" }), StringComparison.Ordinal);
        Assert.Contains("Ext_TryPagesRejected", ExtractorEditorViewModel.PagesStatus(none with { PagesFile = "p", PagesJson = ok.Replace("4,", "400,") }), StringComparison.Ordinal);
        Assert.Contains("Ext_TryPagesUsed", ExtractorEditorViewModel.PagesStatus(none with { PagesFile = "p", PagesJson = ok }), StringComparison.Ordinal);
    }
}
