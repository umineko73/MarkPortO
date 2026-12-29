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
using MarkPortO.Core.Localization;
using MarkPortO.Core.Settings;

namespace MarkPortO.Core.Jobs.Models;

/// <summary>Size and last write time (UTC ticks) of an input file; used to detect a change before resuming.</summary>
public sealed record Fingerprint(long Size, long LastWriteUtcTicks);

/// <summary>Token usage of an VLM call. A value is <c>null</c> when the server did not report it.</summary>
public sealed record UsageInfo(int? PromptTokens, int? CompletionTokens, int? TotalTokens)
{
    public static readonly UsageInfo Unavailable = new(null, null, null);

    public bool IsAvailable => PromptTokens.HasValue || CompletionTokens.HasValue || TotalTokens.HasValue;
}

/// <summary>Where a line of text is on the page: fractions of the page height from the top (FR-041).</summary>
public sealed record LineSpan(double Top, double Bottom);

public sealed class Step3Totals
{
    public int Pages { get; set; }

    public double CostUsd { get; set; }
}

/// <summary>What Step 3 of a job used: the kind of connection, the command and its version, the model (FR-055).</summary>
public sealed record Step3ConnectionInfo(string Kind, string? Command, string? CommandVersion, string? Model);

public sealed record Warning(string Code, string Message, int? PageIndex = null);

public sealed record DocumentError(int Step, string Message);

/// <summary>A part of the Markdown of an extractor and the pages it is on (FR-170): the positions are UTF-16 positions in the text of the
/// Markdown without the white space at its end, <c>End</c> is not in the part.</summary>
public sealed record ExtractorPageSpan(int Start, int End, int FirstPage, int LastPage);

/// <summary>The pages of the Markdown of an extractor, as its page file gave them (FR-170): kept with the length and the hash of the text
/// that they are for, so that a text that was changed is found.</summary>
public sealed class ExtractorPageMap
{
    /// <summary>The length (UTF-16) of the text without the white space at its end.</summary>
    public int BodyLength { get; set; }

    /// <summary>SHA-256 of that text in UTF-8, as lower-case hexadecimal.</summary>
    public string BodySha256 { get; set; } = string.Empty;

    public List<ExtractorPageSpan> Spans { get; set; } = [];
}

/// <summary>Where a page image of an xlsx sheet comes from.</summary>
public sealed record SheetInfo(string Name, string ColumnRange, int Part, int PartCount);

/// <summary>Document body block that is already rendered as Markdown and assigned to the page it starts on.</summary>
public sealed class Block
{
    public BlockKind Kind { get; set; }

    public string Markdown { get; set; } = string.Empty;

    /// <summary>Start page (the <see cref="PageRecord.Index"/>); <c>null</c> when it could not be determined.</summary>
    public int? PageIndex { get; set; }

    /// <summary>
    /// For the part of a table that runs over several pages, on the second page and after: the page where the table starts. The table is
    /// cut
    /// at the page breaks so that each page has its own rows (for the text sent with the page image); the Markdown of the document joins
    /// the parts
    /// into one table and says so on the later pages.
    /// </summary>
    public int? JoinedToPage { get; set; }

    /// <summary>
    /// The block has drawn shapes of the document with it (a Word drawing) that are not in its text and not saved as a picture: Step3 can
    /// read them
    /// from the page image (FR-150). False in a state written before this was recorded.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HasDrawing { get; set; }

    /// <summary>A line of the table of contents of a Word document (style "toc N", FR-145): left out of the chunks for retrieval (FR-152).
    /// False in a state written before this was recorded.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsToc { get; set; }

    /// <summary>The picture of a chart whose values are written in the text: Step3 does not read it. False in a state written before this
    /// was recorded.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsChartPicture { get; set; }
}

public sealed class PageRecord
{
    /// <summary>Serial number in the output, starting at 1. Each image of a split xlsx sheet is one page.</summary>
    public int Index { get; set; }

    /// <summary>Where the page is in the source, worded for a sentence: <c>3ページ目</c>, <c>3枚目のスライド</c>, <c>シート「売上」</c>.</summary>
    public string SourceLabel { get; set; } = string.Empty;

    /// <summary>Relative path from the document folder, for example <c>images/page-003.png</c>.</summary>
    public string ImageFile { get; set; } = string.Empty;

    public bool IsDeleted { get; set; }

    /// <summary>The image of the page has nothing on it (FR-082): it is not sent to the VLM.</summary>
    public bool IsBlank { get; set; }

    /// <summary>The page is outside the page range that the user gave (FR-097): the VLM does not read it. Its image and its text are made
    /// as for any page.</summary>
    public bool IsOutOfRange { get; set; }

    /// <summary>
    /// The page has nothing left once the rows of its table are joined to the table of an earlier page, and the tables of Step1 are used
    /// instead of those of
    /// the VLM: it is not sent to the VLM. Set by Step3 each time it runs, because the choice of the tables can change.
    /// </summary>
    public bool IsJoinedTableOnly { get; set; }

    /// <summary>Step 3 reads the page: it is not deleted, not blank, not outside the page range and not a page of joined table rows
    /// only.</summary>
    [JsonIgnore]
    public bool ReadsInStep3 => !IsDeleted && !IsBlank && !IsOutOfRange && !IsJoinedTableOnly;

    public SheetInfo? Sheet { get; set; }

    public PageStep3Status Step3 { get; set; } = PageStep3Status.Pending;

    /// <summary>How Step3 read the page (FR-150). A page read before this was recorded was read whole.</summary>
    public PageReading ReadAs { get; set; }

    /// <summary>The use of Step3 that the page was read with (FR-150); <c>null</c> when it was read before this was recorded (it was read
    /// whole).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Step3Mode? ReadMode { get; set; }

    /// <summary>What the VLM read in the pictures of the page, when they were read one by one (FR-150).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<FigureReading>? Figures { get; set; }

    /// <summary>
    /// The pictures of this page that an earlier reading read are not to be used again (FR-183): the page is read again on purpose.
    /// Taken off when the page has been read.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FiguresStale { get; set; }

    public string? VlmText { get; set; }

    /// <summary>The lines of text of the page, from the top, taken from the PDF. <c>null</c> when they are not known (FR-041).</summary>
    public List<LineSpan>? TextLines { get; set; }

    /// <summary>How many bands the page was read in; 0 when it was read whole (FR-041).</summary>
    public int Bands { get; set; }

    public UsageInfo? Usage { get; set; }

    /// <summary>What reading the page cost in US dollars, when the command says so (FR-054).</summary>
    public double? CostUsd { get; set; }

    public string? Error { get; set; }

    /// <summary>The user marked the page to be read again by the VLM (FR-138). It is taken off when the page has been read.</summary>
    public bool RereadMark { get; set; }

    /// <summary>The model that read the page, and the name of the prompt (FR-139); null when the page was read before this was
    /// recorded.</summary>
    public string? VlmModel { get; set; }

    public string? VlmPrompt { get; set; }

    /// <summary>
    /// With the tables of the VLM: how many rows of the later pages of a table that starts at the end of this page were sent with the page,
    /// so
    /// that the VLM wrote the whole table here. 0 when none were sent.
    /// </summary>
    public int ContinuedRowsSent { get; set; }

    /// <summary>With the tables of the VLM: the rows at the top of this page go on a table of an earlier page, and the VLM was told that
    /// they are already written there.</summary>
    public bool RowsWrittenBefore { get; set; }

    /// <summary>The rest of a code block that starts on this page and goes on to the next pages was sent with this page, so that the VLM
    /// wrote the whole code block here.</summary>
    public bool ContinuedCodeSent { get; set; }

    /// <summary>The lines at the top of this page go on a code block of an earlier page, and the VLM was told that they are already written
    /// there.</summary>
    public bool CodeWrittenBefore { get; set; }
}

public sealed class DocumentRecord
{
    public string DocId { get; set; } = string.Empty;

    /// <summary>The job whose state holds this document. Set when the document is saved or loaded; it is not part of the saved
    /// state.</summary>
    [JsonIgnore]
    public Guid JobId { get; set; }

    public string SourcePath { get; set; } = string.Empty;

    /// <summary>What the file list shows (FR-013a): the path from the given folder, or the file name. Empty in old state: the file
    /// name.</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>The language of the texts in this document's Markdown, taken from the job when it started and kept when it is
    /// resumed.</summary>
    public string MarkdownLanguage { get; set; } = "en";

    public DocumentKind Kind { get; set; }

    public Fingerprint Fingerprint { get; set; } = new(0, 0);

    /// <summary>The document folder (absolute path) under the output root.</summary>
    public string OutputFolder { get; set; } = string.Empty;

    /// <summary>
    /// The document folder as the path from the output root (the folder with <c>.markporto</c>), so that the output can be opened after it
    /// was
    /// moved (FR-120). <c>null</c> in a state written by an older version.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OutputFolderRel { get; set; }

    public StepStatus Step1 { get; set; } = StepStatus.Pending;

    public StepStatus Step2 { get; set; } = StepStatus.Pending;

    public StepStatus Step3 { get; set; } = StepStatus.Pending;

    /// <summary>How the page image of a page is written in the Markdown (FR-149). A document from before this setting has an
    /// image.</summary>
    public PageImageStyle PageImage { get; set; }

    /// <summary>The VLM results are written to <c>name_vlm.md</c>, not into the Markdown of the document (FR-058).</summary>
    public bool VlmSeparate { get; set; }

    /// <summary>What is done with the tables of the VLM result where the text of the page has a table (FR-105).</summary>
    public Step1TablesMode Step1Tables { get; set; }

    /// <summary>The tables that the VLM wrote again on a page are left out of the Markdown (FR-124).</summary>
    public bool DropRepeatedTables { get; set; }

    /// <summary>How Step3 uses the VLM (FR-150). A document from before this setting was read whole.</summary>
    public Step3Mode Step3Mode { get; set; } = Step3Mode.Transcribe;

    /// <summary>The description of the structure is written at the top of the Markdown (FR-151). A document from before this setting had
    /// it.</summary>
    public bool StructureNote { get; set; } = true;

    /// <summary>The chunks for retrieval are written next to the Markdown (FR-152). A document from before this setting had none.</summary>
    public bool Chunks { get; set; }

    /// <summary>The budget of the text to embed in a chunk, in estimated tokens (FR-190); 0: none.</summary>
    public int ChunkTokenBudget { get; set; }

    /// <summary>An xlsx is written as one Markdown for each sheet (FR-153). A document from before this setting was one Markdown.</summary>
    public bool ExcelPerSheet { get; set; }

    /// <summary>How the tables of the document are written (FR-160). A document from before this setting has the notePM style.</summary>
    public TableStyle TableStyle { get; set; }

    /// <summary>How the equations are written (FR-200). A document from before this setting has the text style.</summary>
    public MathStyle MathStyle { get; set; }

    /// <summary>The text of the blocks has the LaTeX of the equations and the marks of the <c>$</c> (FR-200): it was read by a version
    /// that does. A document that was read before cannot be written in the LaTeX style without being read again.</summary>
    public bool MathRead { get; set; }

    /// <summary>
    /// The names (without extension) of the files of the sheets that were written (FR-153): they are removed when the Markdown is written
    /// otherwise, and no other file. Empty when the document is one Markdown.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? SheetFiles { get; set; }

    /// <summary>The preset of the conversion (FR-151), with " (modified)" when its values were changed; null when none was
    /// chosen.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Preset { get; set; }

    /// <summary>The pictures of the document were saved in <c>pictures/</c> (FR-133): the note at the top of the Markdown says
    /// so.</summary>
    public bool ExtractPictures { get; set; }

    /// <summary>The name of the extractor that wrote the Markdown of the document (FR-112); <c>null</c> for the built-in one.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Extractor { get; set; }

    /// <summary>What came of the page file of the extractor (FR-170). A state from before it is <see cref="ExtractorPagesState.Off"/>.</summary>
    public ExtractorPagesState ExtractorPagesState { get; set; }

    /// <summary>The pages of the Markdown of the extractor; <c>null</c> unless <see cref="ExtractorPagesState"/> is
    /// <see cref="ExtractorPagesState.Used"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ExtractorPageMap? ExtractorPages { get; set; }

    /// <summary>What converted the document (MarkPortO and its version, the engine or the extractor), for the comment in the Markdown.
    /// <c>null</c> in a state written by an older version.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Converter { get; set; }

    /// <summary>The model that read the pages (Step3), for the comment in the Markdown; <c>null</c> when Step3 did not run.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? VlmModel { get; set; }

    /// <summary>The name of the prompt that Step3 used (<c>standard</c> for the standard one), for the comment in the Markdown.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? VlmPrompt { get; set; }

    /// <summary>
    /// How many marked pages the run that reads them again started with (FR-138), for the progress (the mark of a page is taken off once it
    /// is read);
    /// 0 when Step 3 is not reading pages again.
    /// </summary>
    public int RereadTotal { get; set; }

    /// <summary>The VLM results are in their own file: the choice, or always for a document that an extractor wrote (FR-112).</summary>
    [JsonIgnore]
    public bool VlmInSeparateFile => VlmSeparate || Extractor is not null;

    public List<PageRecord> Pages { get; set; } = [];

    public List<Block> Blocks { get; set; } = [];

    public List<Warning> Warnings { get; set; } = [];

    private readonly object _warningsGate = new();

    /// <summary>
    /// Adds a warning while other pages are being read and the document is projected for the screen. Step 3 reads several pages at once,
    /// so use this (not <c>Warnings.Add</c>) from there. The steps that run alone may still replace <see cref="Warnings"/>.
    /// </summary>
    /// <summary>Removes the warnings for which the test is true. Under the same lock as <see cref="AddWarning"/>.</summary>
    public void RemoveWarnings(Predicate<Warning> test)
    {
        lock (_warningsGate)
        {
            Warnings.RemoveAll(test);
        }
    }

    public void AddWarning(Warning warning)
    {
        lock (_warningsGate)
        {
            Warnings.Add(warning);
        }
    }

    /// <summary>Adds the warning unless one with the same code is there. Under the same lock as <see cref="AddWarning"/>.</summary>
    public void AddWarningOnce(Warning warning)
    {
        lock (_warningsGate)
        {
            if (!Warnings.Any(w => w.Code == warning.Code))
            {
                Warnings.Add(warning);
            }
        }
    }

    /// <summary>Removes the warnings with the code. Under the same lock as <see cref="AddWarning"/>.</summary>
    public void RemoveWarnings(string code)
    {
        lock (_warningsGate)
        {
            Warnings.RemoveAll(w => w.Code == code);
        }
    }

    /// <summary>
    /// The saved form of the document, made while no warning is added or removed. Only the making of the bytes is under the lock: the
    /// caller writes the file after it returns, so a slow disk never holds up a page that wants to add a warning. The lock is a leaf (nothing
    /// that is called under it takes another lock), so it cannot be part of a cycle with the lock of Step 3. It can be taken again by the
    /// same thread, and it is released when the serializer throws.
    /// </summary>
    public byte[] SerializeToUtf8()
    {
        lock (_warningsGate)
        {
            return JsonDefaults.SerializeToUtf8(this);
        }
    }

    /// <summary>A copy of the warnings that is safe to enumerate while <see cref="AddWarning"/> runs on another thread.</summary>
    public Warning[] WarningsSnapshot()
    {
        lock (_warningsGate)
        {
            return [.. Warnings];
        }
    }

    public UsageInfo? UsageTotal { get; set; }

    /// <summary>The cost of the pages that reported it, in US dollars; <c>null</c> when none did.</summary>
    public double? CostTotalUsd { get; set; }

    public DocumentError? Error { get; set; }
}

/// <summary>The options of a run that influence the result. The API key is deliberately not part of it.</summary>
public sealed class OptionsSnapshot
{
    public List<DocumentKind> Types { get; set; } = [];

    /// <summary>The extractor for each kind of file (the names only; FR-111).</summary>
    public ExtractorChoice Extractors { get; set; } = new();

    public bool Recurse { get; set; }

    public int Dpi { get; set; }

    /// <summary>How the pages of an Excel sheet are cut (FR-073).</summary>
    public ExcelRange ExcelRange { get; set; }

    /// <summary>
    /// The setting of before "hidden sheets" and "hidden slides" were two: it is read (and sets both), and never written.
    /// It is declared first, so that a file that has the new settings too takes them.
    /// </summary>
    [JsonPropertyName("includeHidden")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? IncludeHiddenBoth
    {
        get => null;
        set
        {
            if (value is { } both)
            {
                IncludeHiddenSheets = both;
                IncludeHiddenSlides = both;
            }
        }
    }

    public bool IncludeHiddenSheets { get; set; }

    public bool IncludeHiddenSlides { get; set; }

    /// <summary>Write the text of the shapes outside a slide (FR-086). A job from before this setting wrote it, so it is on.</summary>
    public bool IncludeOffSlideText { get; set; } = true;

    /// <summary>Write bold text between ** and italic text between * (FR-101). A job from before this setting did not, so it is
    /// off.</summary>
    public bool Emphasis { get; set; }

    /// <summary>Use the text layer of a PDF as the text of its pages (FR-076). A job from before this setting did not read PDF
    /// files.</summary>
    public bool UsePdfText { get; set; } = true;

    /// <summary>Save the pictures of a docx, pptx or xlsx in <c>pictures/</c> (FR-133 to FR-135). A job from before this setting did
    /// not.</summary>
    public bool ExtractPictures { get; set; }

    /// <summary>Cut diagrams from Word, PowerPoint, and Excel page images (FR-136). A job from before this setting did not.</summary>
    public bool ExtractShapes { get; set; }

    /// <summary>Cut nearby shapes and pictures together (Word and PowerPoint). A job from before this setting did.</summary>
    public bool GroupNearShapes { get; set; } = true;

    /// <summary>Write a chart as a picture before its values (Word). A job from before this setting did.</summary>
    public bool ChartPictures { get; set; } = true;

    /// <summary>How near the shapes of a slide are, in points, to be cut out together
    /// (<see cref="Settings.InputSettings.ShapeGroupGapPoints"/>).</summary>
    public double ShapeGroupGapPoints
    {
        get => _shapeGroupGapPoints;
        set => _shapeGroupGapPoints = value is >= 0 and <= 720 ? value : 24;
        // a job record is always saved (a value out of the range is the default)
    }

    private double _shapeGroupGapPoints = 24;

    public EngineKind Engine { get; set; }

    public bool Step2 { get; set; }

    public bool Step3 { get; set; }

    /// <summary>How the page image of a page is written in the Markdown (FR-149). A job from before this setting wrote an image.</summary>
    public PageImageStyle PageImage { get; set; }

    public bool VlmSeparate { get; set; }

    public Step1TablesMode Step1Tables { get; set; }

    public bool DropRepeatedTables { get; set; }

    /// <summary>How Step3 uses the VLM (FR-150). A job from before this setting read every page whole.</summary>
    public Step3Mode Step3Mode { get; set; } = Step3Mode.Transcribe;

    /// <summary>The description of the structure is written at the top of the Markdown (FR-151). A job from before this setting wrote
    /// it.</summary>
    public bool StructureNote { get; set; } = true;

    /// <summary>The chunks for retrieval are written next to the Markdown (FR-152). A job from before this setting wrote none.</summary>
    public bool Chunks { get; set; }

    /// <summary>The budget of the text to embed in a chunk, in estimated tokens (FR-190); 0: none (a job from before it).</summary>
    public int ChunkTokenBudget { get; set; }

    /// <summary>Where the output of a folder that was given went (FR-154). A job from before this setting made a folder of its
    /// name.</summary>
    public FolderLayout FolderLayout { get; set; }

    /// <summary>An xlsx is written as one Markdown for each sheet (FR-153). A job from before this setting wrote one Markdown.</summary>
    public bool ExcelPerSheet { get; set; }

    /// <summary>How the tables are written (FR-160). A job from before this setting wrote the notePM style.</summary>
    public TableStyle TableStyle { get; set; }

    /// <summary>How the equations of Word and PowerPoint are written (FR-200). A job from before this setting wrote text.</summary>
    public MathStyle MathStyle { get; set; }

    /// <summary>The preset of the conversion (FR-151), with " (modified)" when its values were changed; null when none was
    /// chosen.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Preset { get; set; }

    public string? Connection { get; set; }

    /// <summary>The names of the prompts that Step 3 uses, for each kind of file (FR-115); empty is the standard prompt. A job from before
    /// this setting used the standard ones.</summary>
    public Settings.PromptNames PromptNames { get; set; } = new();

    /// <summary>The pages that Step 3 reads, as the user wrote them (<c>3-5,8</c>); empty or <c>null</c> for all (FR-097).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Pages { get; set; }

    /// <summary>The language of the texts in the output Markdown (<c>ja</c> / <c>en</c>), fixed when the job starts (FR-036).</summary>
    public string MarkdownLanguage { get; set; } = "en";
}

public sealed class JobState
{
    public Guid JobId { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public JobStatus Status { get; set; } = JobStatus.Running;

    private List<string> _inputs = [];

    /// <summary>The inputs given at start (normalized absolute paths); used to pick the job to resume. A job.json with no list, or with an
    /// empty path in it, has none of those (the others are kept).</summary>
    public List<string> Inputs
    {
        get => _inputs;
        set => _inputs = value is null ? [] : [.. value.Where(p => !string.IsNullOrEmpty(p))];
    }

    /// <summary>The input folder for a folder run; empty for individual files.</summary>
    public string InputRoot { get; set; } = string.Empty;

    /// <summary>The decided output root (including any " (2)" suffix). Not changed on resume.</summary>
    public string OutputRoot { get; set; } = string.Empty;

    public OptionsSnapshot Options { get; set; } = new();

    /// <summary>Document ids in the order they were listed at start.</summary>
    public List<string> Documents { get; set; } = [];

    /// <summary>The pages read and the cost spent by Step 3 in this job, over resumes (FR-057).</summary>
    public Step3Totals Step3Totals { get; set; } = new();

    /// <summary>What Step 3 used (FR-055). Not the key or the path of the command.</summary>
    public Step3ConnectionInfo? Step3Connection { get; set; }

    /// <summary>Why the job was stopped by Step 3 (a limit, a login, repeated failures); <c>null</c> otherwise.</summary>
    public string? StopReason { get; set; }
}
