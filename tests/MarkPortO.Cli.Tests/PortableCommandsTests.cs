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

using System.Text.Json;
using MarkPortO.Cli;
using MarkPortO.Core.Tests.Fixtures;

namespace MarkPortO.Cli.Tests;

/// <summary>The commands check-setup and export (FR-220, FR-230).</summary>
public class PortableCommandsTests
{
    private static string Settings(TempDir dir, object body)
    {
        var path = dir.Combine("settings.json");
        File.WriteAllText(path, JsonSerializer.Serialize(body));
        return path;
    }

    private static string MakeOutput(TempDir dir)
    {
        var folder = dir.Combine("out", "doc");
        Directory.CreateDirectory(Path.Combine(folder, "images"));
        File.WriteAllBytes(Path.Combine(folder, "images", "page-001.png"), [1, 2, 3]);
        File.WriteAllText(Path.Combine(folder, "doc.md"), "# doc\n\n![p](images/page-001.png)\n");
        return dir.Combine("out");
    }

    [Fact]
    public async Task CheckSetup_WithAnEngineThatIsNotThere_FailsWithTheExitCode3_AndTellsWhatToDo()
    {
        using var dir = new TempDir();
        var path = Settings(dir, new { engine = new { kind = "libreoffice", libreOfficePath = @"Z:\no\soffice.exe" } });

        var run = await Cli.RunAsync("check-setup", "--settings", path);

        Assert.Equal(ExitCodes.StartFailed, run.ExitCode);
        Assert.Contains("NG", run.Output);
        Assert.Contains("->", run.Output);
        Assert.Contains("Something is missing", run.Output);
    }

    [Fact]
    public async Task CheckSetup_RejectsAnUnknownEngineName()
    {
        using var dir = new TempDir();
        var path = Settings(dir, new { engine = new { kind = "libreoffice" } });

        var run = await Cli.RunAsync("check-setup", "--settings", path, "--engine", "word");

        Assert.Equal(ExitCodes.InvalidArguments, run.ExitCode);
    }

    [Fact]
    public async Task CheckSetup_WithStep3AndNoConnection_FailsAndDoesNotChangeTheSettings()
    {
        using var dir = new TempDir();
        var path = Settings(dir, new { engine = new { kind = "libreoffice" } });
        var before = File.ReadAllText(path);

        var run = await Cli.RunAsync("check-setup", "--settings", path, "--step3", "on");

        Assert.Contains("VLM connection", run.Output);
        Assert.Equal(before, File.ReadAllText(path));
    }

    [Fact]
    public async Task Export_Plan_ShowsWhatWouldBeCopied_AndWritesNothing()
    {
        using var dir = new TempDir();
        var output = MakeOutput(dir);
        var target = dir.Combine("copy");

        var run = await Cli.RunAsync("export", "--from", output, "--to", target, "--plan");

        Assert.Equal(ExitCodes.Success, run.ExitCode);
        Assert.Contains("2 file(s)", run.Output);
        Assert.False(Directory.Exists(target));
    }

    [Fact]
    public async Task Export_WritesTheCopy_AndNeverReplacesAFolderThatIsThere()
    {
        using var dir = new TempDir();
        var output = MakeOutput(dir);
        var target = dir.Combine("copy");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "mine.txt"), "mine");

        var run = await Cli.RunAsync("export", "--from", output, "--to", target);

        Assert.Equal(ExitCodes.Success, run.ExitCode);
        Assert.True(File.Exists(Path.Combine(target + " (2)", "doc", "doc.md")));
        Assert.True(File.Exists(Path.Combine(target + " (2)", "markporto-export.json")));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(target, "mine.txt")));
    }

    [Fact]
    public async Task Export_IntoTheOutput_IsRefused_WithTheExitCode3()
    {
        using var dir = new TempDir();
        var output = MakeOutput(dir);

        var run = await Cli.RunAsync("export", "--from", output, "--to", Path.Combine(output, "copy"));

        Assert.Equal(ExitCodes.StartFailed, run.ExitCode);
        Assert.Contains("BLOCKED", run.Output);
        Assert.False(Directory.Exists(Path.Combine(output, "copy")));
    }

    [Fact]
    public async Task Export_WithAMissingPicture_IsNotASuccess_UnlessAllowed()
    {
        using var dir = new TempDir();
        var output = MakeOutput(dir);
        File.Delete(Path.Combine(output, "doc", "images", "page-001.png"));

        var refused = await Cli.RunAsync("export", "--from", output, "--to", dir.Combine("a"));
        var allowed = await Cli.RunAsync("export", "--from", output, "--to", dir.Combine("b"), "--allow-incomplete");

        Assert.Equal(ExitCodes.SomeFailed, refused.ExitCode);
        Assert.False(Directory.Exists(dir.Combine("a")));
        Assert.Equal(ExitCodes.SomeFailed, allowed.ExitCode);
        Assert.Contains("incomplete", allowed.Output);
        Assert.True(Directory.Exists(dir.Combine("b")));
    }

    [Fact]
    public async Task Export_AsZip_WritesAZipFile()
    {
        using var dir = new TempDir();
        var output = MakeOutput(dir);

        var run = await Cli.RunAsync("export", "--from", output, "--to", dir.Combine("pack"), "--zip");

        Assert.Equal(ExitCodes.Success, run.ExitCode);
        Assert.True(File.Exists(dir.Combine("pack.zip")));
    }
}
