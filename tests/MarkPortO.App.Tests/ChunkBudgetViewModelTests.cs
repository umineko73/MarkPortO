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

namespace MarkPortO.App.Tests;

/// <summary>FR-190 on the screen: one choice for the token budget of the chunks, in the settings, and the preset knows when it changes.</summary>
public class ChunkBudgetViewModelTests
{
    private const int Rag = 2;

    [Fact]
    public void TheChoice_IsTheBudgetOfTheSettings_AndChoosingSetsIt() => PresetViewModelTests.Sta.Run(screen =>
    {
        Assert.Equal(0, screen.Model.ChunkTokenBudget); // none
        Assert.Equal([0, 256, 512, 1024, 2048], screen.Model.ChunkBudgetChoices);

        screen.Model.ChunkTokenBudget = 512;
        screen.Pump();
        Assert.Equal(512, screen.Settings.Output.ChunkTokenBudget);

        screen.Model.ChunkTokenBudget = 0;
        Assert.Equal(0, screen.Settings.Output.ChunkTokenBudget);
    });

    [Theory]
    [InlineData(64)]
    [InlineData(100)]
    [InlineData(8192)]
    public void AValidBudgetOfTheSettings_IsShownAsItIs_NeverRounded(int budget) => PresetViewModelTests.Sta.Run(screen =>
    {
        Assert.Equal(budget, screen.Model.ChunkTokenBudget);
        Assert.Contains(budget, screen.Model.ChunkBudgetChoices);
        Assert.Equal(6, screen.Model.ChunkBudgetChoices.Count);
        Assert.Equal(budget, screen.Settings.Output.ChunkTokenBudget);

        screen.Model.ChunkTokenBudget = 1024;
        Assert.Equal(1024, screen.Settings.Output.ChunkTokenBudget);
        Assert.DoesNotContain(budget, screen.Model.ChunkBudgetChoices);
    }, settings => settings.Output.ChunkTokenBudget = budget);

    [Fact]
    public void ANumberOutOfTheRange_IsNotAcceptedFromTheScreen() => PresetViewModelTests.Sta.Run(screen =>
    {
        screen.Model.ChunkTokenBudget = 10;
        screen.Model.ChunkTokenBudget = 9000;
        Assert.Equal(300, screen.Settings.Output.ChunkTokenBudget);
    }, settings => settings.Output.ChunkTokenBudget = 300);

    [Fact]
    public void ChangingTheBudget_AfterAPreset_MakesItModified() => PresetViewModelTests.Sta.Run(screen =>
    {
        screen.Combo.SelectedIndex = Rag;
        screen.Pump();
        var before = screen.Model.PresetStateText;

        screen.Model.ChunkTokenBudget = 256;
        screen.Pump();

        Assert.Equal(256, screen.Settings.Output.ChunkTokenBudget);
        Assert.NotEqual(before, screen.Model.PresetStateText);
    });
}
