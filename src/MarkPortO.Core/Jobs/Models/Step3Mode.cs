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

using System.Text.Json.Serialization;

namespace MarkPortO.Core.Jobs.Models;

/// <summary>How Step3 uses the VLM (FR-150).</summary>
[JsonConverter(typeof(LowercaseEnumConverter<Step3Mode>))]
public enum Step3Mode
{
    /// <summary>The text of Step1 is kept; the VLM reads only what Step1 does not have (the pictures), or a whole page that Step1 has
    /// (almost) nothing of.</summary>
    Supplement,

    /// <summary>The VLM reads every page whole and writes it out (what Step3 did before FR-150).</summary>
    Transcribe,
}

/// <summary>How a page was read by Step3 (FR-150).</summary>
[JsonConverter(typeof(LowercaseEnumConverter<PageReading>))]
public enum PageReading
{
    /// <summary>The page image was read whole with the prompt of the kind. A page read before FR-150 was read so.</summary>
    Whole,

    /// <summary>The pictures that Step1 saved were read one by one; the text of the page is that of Step1.</summary>
    Pictures,

    /// <summary>Nothing was sent to the VLM: the text of Step1 is enough.</summary>
    None,
}

/// <summary>What the VLM read in a picture that Step1 saved (FR-150).</summary>
/// <param name="File">The path of the picture, from the document folder (<c>pictures/page-005-1.png</c>).</param>
/// <param name="Text">What the VLM wrote; empty when it had nothing to add, and when the reading failed.</param>
public sealed record FigureReading(string File, string Text)
{
    /// <summary>Why this picture could not be read (FR-181); <c>null</c> when it was read. The picture is told apart by its
    /// <see cref="File"/>, not by its place in the reading order (FR-180).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; init; }

    /// <summary>What reading this picture used and cost; <c>null</c> when it is not known (a state written before this was
    /// recorded).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UsageInfo? Usage { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? CostUsd { get; init; }

    /// <summary>
    /// A fingerprint of what the reading was made from: the image, the question (the prompt and the text around the picture), the model
    /// and the use of Step3 (FR-182). A reading is used again only when it is the same. <c>null</c>: not known, never used again.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Key { get; init; }

    /// <summary>The picture was read.</summary>
    [JsonIgnore]
    public bool IsRead => Error is null;
}
