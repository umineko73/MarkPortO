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

using MarkPortO.Core.Jobs;
using MarkPortO.Core.Tests.Fixtures;

namespace MarkPortO.Core.Tests.Jobs;

/// <summary>A job.json whose inputs are null, or hold an empty path, must not break the list of the files (the inputs it has are kept).</summary>
public class JobInputsTests
{
    [Theory]
    [InlineData("null", 0)]
    [InlineData("[null]", 0)]
    [InlineData("[null, \"C:\\\\in\"]", 1)]
    public void A_JobWhoseInputsAreNullOrEmpty_LoadsWithTheInputsItHas(string inputs, int expected)
    {
        using var dir = new TempDir();
        var store = new StateStore(dir.Path);
        var id = Guid.NewGuid();
        Directory.CreateDirectory(store.JobDirectory(id));
        File.WriteAllText(Path.Combine(store.JobDirectory(id), "job.json"), $"{{\"JobId\":\"{id:D}\",\"Inputs\":{inputs}}}");

        var job = store.LoadJob(id);

        Assert.NotNull(job);
        Assert.Equal(expected, job.Inputs.Count);
        Assert.All(job.Inputs, p => Assert.False(string.IsNullOrEmpty(p)));
    }
}
