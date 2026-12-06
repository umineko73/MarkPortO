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
using System.Text.Json.Serialization;

namespace MarkPortO.Core.Jobs.Models;

[JsonConverter(typeof(LowercaseEnumConverter<DocumentKind>))]
public enum DocumentKind
{
    Docx,
    Xlsx,
    Pptx,
    Pdf,
}

[JsonConverter(typeof(LowercaseEnumConverter<EngineKind>))]
public enum EngineKind
{
    Office,
    LibreOffice,
}

/// <summary>Where the output of a folder that was given goes (FR-154).</summary>
[JsonConverter(typeof(LowercaseEnumConverter<FolderLayout>))]
public enum FolderLayout
{
    /// <summary>A folder with the name of the input folder is made in the output folder, and the output goes into it (FR-004).</summary>
    Folder,

    /// <summary>No folder with the name of the input folder: what is in it goes straight into the output folder.</summary>
    Contents,
}

/// <summary>How the page image of a page is written in the Markdown (FR-149); the images are made by Step2, which is on or off.</summary>
[JsonConverter(typeof(LowercaseEnumConverter<PageImageStyle>))]
public enum PageImageStyle
{
    /// <summary>An image, <c>![Page N](images/page-NNN.png)</c>: a viewer shows it. A job from before this setting wrote it so.</summary>
    Image,

    /// <summary>A comment, <c>&lt;!-- page-image: images/page-NNN.png --&gt;</c>: a viewer does not show it, a program or a model can read
    /// the path.</summary>
    Reference,

    /// <summary>A link, <c>[Page N](images/page-NNN.png)</c>: a viewer shows the link, not the image; a click opens the file.</summary>
    Link,
}

/// <summary>
/// How the tables that MarkPortO reads from the file are written in the Markdown. The cells that a merged cell hides are marked in the
/// saved blocks, so the way is chosen when the Markdown is written (it is not a property of the read). VLM text and the Markdown of an
/// extractor are not tables of MarkPortO and are never changed.
/// </summary>
[JsonConverter(typeof(LowercaseEnumConverter<ExtractorPagesState>))]
public enum ExtractorPagesState
{
    /// <summary>No page information was asked for (the extractor has no page file), or the document is not one of an extractor. A state
    /// from before this setting is this.</summary>
    Off,

    /// <summary>The page file was read and its pages are kept (FR-170).</summary>
    Used,

    /// <summary>A page file was asked for and the command did not write it.</summary>
    Missing,

    /// <summary>The page file was written and cannot be trusted: nothing of it is kept, the pages are unknown.</summary>
    Rejected,
}

[JsonConverter(typeof(LowercaseEnumConverter<TableStyle>))]
public enum TableStyle
{
    /// <summary>The notePM style, the default and the way of every earlier version: a cell hidden by a merged cell is <c>&lt;</c> (merged
    /// with the cell on its left) or <c>^</c> (with the cell above).</summary>
    NotePm,

    /// <summary>A plain Markdown pipe table: no mark of a merged cell; the value of the merged cell is written in each cell that it
    /// covers.</summary>
    Pipe,

    /// <summary>An HTML table: a merged cell is one cell with <c>rowspan</c> and <c>colspan</c>.</summary>
    Html,
}

/// <summary>How the equations of Word and PowerPoint are written in the Markdown (FR-200, specs/007-latex-math).</summary>
[JsonConverter(typeof(LowercaseEnumConverter<MathStyle>))]
public enum MathStyle
{
    /// <summary>A line of text, as every earlier version wrote it (FR-142): <c>a/b</c>, <c>x^2</c>.</summary>
    Text,

    /// <summary>LaTeX between <c>$</c> (inline) or <c>$$</c> (an equation on a line of its own). An equation that cannot be written as
    /// LaTeX without losing its structure stays a line of text, with a warning.</summary>
    Latex,
}

/// <summary>How the pages of an Excel sheet are cut (FR-073).</summary>
[JsonConverter(typeof(ExcelRangeConverter))]
public enum ExcelRange
{
    /// <summary>All columns of the used range on the width of a page; the rows go on to more pages. A very wide sheet is still split
    /// (FR-011).</summary>
    Columns,

    /// <summary>The whole used range of the sheet on one page (width and height); never split. The text gets small on a big sheet, so the
    /// DPI is raised.</summary>
    Sheet,

    /// <summary>The print area and the page setup of the sheet, as they are saved in the workbook.</summary>
    PrintArea,
}

/// <summary>State of one step (1 to 3) of one document.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<StepStatus>))]
public enum StepStatus
{
    /// <summary>The step is not selected for this run (for example step 3 is switched off).</summary>
    NotApplicable,
    Pending,
    Running,
    Done,
    Failed,
    Interrupted,
}

[JsonConverter(typeof(JsonStringEnumConverter<JobStatus>))]
public enum JobStatus
{
    Running,
    Interrupted,
    Completed,
    CompletedWithErrors,

    /// <summary>Left interrupted, and given up when a new run was started (FR-013g). It cannot be resumed.</summary>
    Abandoned,
}

/// <summary>State of the VLM reading (step 3) of one page.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PageStep3Status>))]
public enum PageStep3Status
{
    Pending,
    Running,
    Done,
    Failed,
    Skipped,
}

[JsonConverter(typeof(JsonStringEnumConverter<BlockKind>))]
public enum BlockKind
{
    Heading,
    Paragraph,
    ListItem,
    Table,
    SheetTable,
    SlideText,
}

/// <summary>Reads <see cref="ExcelRange"/> in any case; the old value <c>rows</c> (removed) is read as
/// <see cref="ExcelRange.Columns"/>.</summary>
public sealed class ExcelRangeConverter : JsonConverter<ExcelRange>
{
    public override ExcelRange Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.GetString();
        if (string.Equals(text, "rows", StringComparison.OrdinalIgnoreCase))
        {
            return ExcelRange.Columns;
        }

        if (text is not null && Enum.TryParse<ExcelRange>(text, ignoreCase: true, out var value) && Enum.IsDefined(value))
        {
            return value;
        }

        throw new JsonException($"'{text}' is not a valid {nameof(ExcelRange)}.");
    }

    public override void Write(Utf8JsonWriter writer, ExcelRange value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString().ToLowerInvariant());
}
