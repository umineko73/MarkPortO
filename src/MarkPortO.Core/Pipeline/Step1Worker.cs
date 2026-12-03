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

using System.Globalization;
using MarkPortO.Core.Localization;
using Microsoft.Extensions.Logging;
using MarkPortO.Core.Convert;
using MarkPortO.Core.Engines;
using MarkPortO.Core.Extraction;
using MarkPortO.Core.IO;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Markdown;
using MarkPortO.Core.Ooxml;
using MarkPortO.Core.Pdf;
using MarkPortO.Core.Settings;

namespace MarkPortO.Core.Pipeline;

/// <summary>
/// Step 1: turn the document into a PDF with the engine, save the page images, read the text, put the text on
/// the pages, and write the first Markdown (without image references, which step 2 adds).
/// </summary>
public sealed class Step1Worker : IPipelineStep<DocumentWork>
{
    public string Name => "step1";

    /// <summary>How many documents are converted at once. Set from the engine (Office: 1, LibreOffice: 2).</summary>
    public int Concurrency { get; init; } = 1;

    /// <summary>The DPI of the image of a wide sheet is raised up to this (FR-079); a DPI that is set higher is kept.</summary>
    private const int MaxRaisedDpi = 600;

    /// <summary>One page of a PDF that becomes one page of the output.</summary>
    private sealed record PdfPageRef(string PdfPath, int PageIndexInPdf);

    /// <summary>What a kind-specific reader found out.</summary>
    private sealed class Layout
    {
        public List<PdfPageRef> Pdf { get; } = [];

        /// <summary>The label of each page (same order as <see cref="Pdf"/>).</summary>
        public List<string> Labels { get; } = [];

        public List<SheetInfo?> Sheets { get; } = [];

        /// <summary>How many times the DPI is raised for a page (0-based index in <see cref="Pdf"/>); a page that is not in it has the DPI
        /// as it is.</summary>
        public Dictionary<int, double> DpiFactors { get; } = [];

        /// <summary>Blocks as 1-based output page numbers are not known for docx until the PDF text is read.</summary>
        public List<Block> Blocks { get; } = [];

        public List<Warning> Warnings { get; } = [];

        public IReadOnlyList<DocxBlock>? DocxBlocks { get; set; }

        /// <summary>Collects the pictures of a docx, pptx or xlsx (FR-133, FR-135); null when they are not saved.</summary>
        public PictureCollector? Pictures { get; init; }

        /// <summary>1-based numbers of the output pages that are deleted pages (a "×" over the page, FR-012).</summary>
        public HashSet<int> DeletedPages { get; } = [];
    }

    public async Task ProcessAsync(DocumentWork work, CancellationToken cancellationToken)
    {
        var document = work.Document;
        var context = work.Context;

        // Finished earlier (a resumed run): the page images and text are kept as they are.
        if (document.Step1 is StepStatus.Done or StepStatus.Failed)
        {
            return;
        }

        document.Step1 = StepStatus.Running;
        document.Error = null;
        context.Save(document);

        var workDirectory = context.WorkDirectory(document);
        var started = System.Diagnostics.Stopwatch.StartNew();
        DocumentLog.Write(document, $"Step1 start: {document.SourcePath} ({document.Kind}), {context.Options.Dpi} dpi");
        try
        {
            var source = await SourceSnapshot.PrepareAsync(document.SourcePath, document.Kind, workDirectory, cancellationToken)
                .ConfigureAwait(false);
            if (source != document.SourcePath)
            {
                DocumentLog.Write(document, "a copy of the file is read (it can be open in a program)");
            }

            if (document.Kind == DocumentKind.Pdf)
            {
                PdfPackage.EnsureOpens(source);
            }
            else
            {
                OoxmlPackage.EnsureOpens(source, document.Kind);
            }

            if (!Directory.Exists(document.OutputFolder))
            {
                Directory.CreateDirectory(document.OutputFolder);
            }

            AtomicFile.DeleteStaleTemps(document.OutputFolder);

            // The pictures of an earlier conversion into this folder are removed, also when they are not saved this time (FR-133).
            PictureFiles.Clear(document.OutputFolder);
            Directory.CreateDirectory(workDirectory);

            var layout = document.Kind switch
            {
                DocumentKind.Docx => await LayoutDocxAsync(work, source, workDirectory, cancellationToken).ConfigureAwait(false),
                DocumentKind.Pptx => await LayoutPptxAsync(work, source, workDirectory, cancellationToken).ConfigureAwait(false),
                DocumentKind.Xlsx => await LayoutXlsxAsync(work, source, workDirectory, cancellationToken).ConfigureAwait(false),
                DocumentKind.Pdf => await LayoutPdfAsync(work, source, cancellationToken).ConfigureAwait(false),
                _ => throw new ArgumentOutOfRangeException(nameof(work)),
            };

            await BuildPagesAsync(document, layout, context.Options.Dpi, cancellationToken).ConfigureAwait(false);

            // The pictures get their names now that the pages of the blocks are known (FR-133).
            document.ExtractPictures = layout.Pictures is not null;
            if (layout.Pictures is not null)
            {
                SnapSheetShapes(document, layout);
                string? PageImage(int index) => document.Pages.FirstOrDefault(p => p.Index == index) is { ImageFile.Length: > 0 } page
                    ? Path.Combine(document.OutputFolder, page.ImageFile.Replace('/', Path.DirectorySeparatorChar))
                    : null;
                DocumentLog.Write(document, [.. layout.Pictures.Skipped,
                    .. PictureFiles.Write(document.OutputFolder, document.Blocks, document.Pages.Count, layout.Pictures, PageImage)]);
            }

            // The pages (and their images) are made as always, for Step2, Step3 and the preview; the Markdown is the one of the extractor
            // (FR-112).
            if (context.ExtractorFor(document.Kind) is { } extractor)
            {
                await ExtractAsync(document, SourceSnapshot.ForExtractor(document.SourcePath, source), extractor, workDirectory,
                    context.Options.Step3, cancellationToken).ConfigureAwait(false);
            }

            document.Converter = ConverterText(document, work.Context);
            document.Step1 = StepStatus.Done;
            MarkdownRenderer.Write(document);
            context.Save(document);
            DocumentLog.Write(document, [
                .. document.Warnings.Select(w => $"warning {w.Code}: {w.Message}"),
                $"Step1 done: {document.Pages.Count} pages, {started.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)}"
                    + $" s ({document.Converter})",
            ]);
        }
        catch (OperationCanceledException)
        {
            document.Step1 = StepStatus.Interrupted;
            context.Save(document);
            DocumentLog.Write(document, "Step1 interrupted");
            throw;
        }
        catch (Exception ex)
        {
            document.Step1 = StepStatus.Failed;
            document.Error = new DocumentError(1, ex.Message);
            context.Save(document);
            DocumentLog.Write(document,
                $"Step1 failed after {started.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s: {ex.GetType().Name}: "
                + $"{ex.Message}");
            context.Logger.LogWarning("Step 1 failed for {Source}: {Message}", document.SourcePath, ex.Message);
            throw;
        }
        finally
        {
            TryDeleteDirectory(workDirectory);
        }
    }

    /// <summary>The program that made the Markdown: MarkPortO and its version, then the extractor, or the engine that made the PDF (not for
    /// a PDF file, which needs none).</summary>
    private static string ConverterText(DocumentRecord document, JobContext context)
    {
        var text = "MarkPortO " + AppVersion.Current;
        if (document.Extractor is not null)
        {
            return text + "; extractor: " + document.Extractor;
        }

        return document.Kind != DocumentKind.Pdf && context.Engine.Describe(document.Kind) is { Length: > 0 } engine
            ? text + "; engine: " + engine : text;
    }

    // ---- an extractor: an external command writes the Markdown of the whole document, without pages (FR-110 to FR-112) ----

    /// <param name="step3">Step3 reads the pages: a command that gives no text (a scanned PDF) does not stop the document, the VLM reads
    /// it.</param>
    private static async Task ExtractAsync(DocumentRecord document, string sourcePath, ExtractorProfile extractor,
        string workDirectory, bool step3, CancellationToken cancellationToken)
    {
        var note = "> "
            + Loc.M("This Markdown was written by the extractor `{0}`. It has no page marks and no references to the page images.",
            document.MarkdownLanguage, extractor.Name);
        var name = Path.GetFileNameWithoutExtension(document.SourcePath);
        ExtractorResult result;
        try
        {
            result = await ExtractorRunner.RunAsync(extractor, sourcePath, Path.Combine(workDirectory, "extractor"),
                cancellationToken).ConfigureAwait(false);
        }
        catch (ExtractorException ex) when (ex.GaveNoText && step3)
        {
            // The pages and their images are made; the VLM reads them into the file of the VLM results, as for any document of an
            // extractor.
            var empty = "> " + Loc.M("The extractor `{0}` gave no text (a scanned document?). The text comes only from the VLM (Step3).",
                document.MarkdownLanguage, extractor.Name);
            AtomicFile.WriteAllText(Path.Combine(document.OutputFolder, MarkdownRenderer.MarkdownFileName(name)),
                note + "\n\n" + empty + "\n");
            document.Warnings.Add(new Warning("ExtractorNoText", Loc.T(
                "The extractor '{0}' gave no text (a scanned document?). The text comes only from the VLM (Step3).", extractor.Name)));
            document.Extractor = extractor.Name;
            return;
        }

        AtomicFile.WriteAllText(Path.Combine(document.OutputFolder, MarkdownRenderer.MarkdownFileName(name)),
            note + "\n\n" + result.Markdown.TrimEnd() + "\n");

        // The other files of the command (the pictures that the Markdown refers to) go to the output folder with the same relative paths;
        // nothing is overwritten.
        foreach (var file in Directory.EnumerateFiles(result.OutputFolder, "*", SearchOption.AllDirectories))
        {
            if (string.Equals(file, result.MarkdownFile, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var target = Path.Combine(document.OutputFolder, Path.GetRelativePath(result.OutputFolder, file));
            if (File.Exists(target))
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(file, target);
        }

        document.Extractor = extractor.Name;
    }

    // ---- docx: one PDF, one page per PDF page, text placed by the PDF text ----

    private static async Task<Layout> LayoutDocxAsync(DocumentWork work, string sourcePath, string workDirectory,
        CancellationToken cancellationToken)
    {
        var document = work.Document;
        var layout = new Layout { Pictures = NewPictureCollector(work) };
        // Word has the numbers of figures and tables counted again when it prints, so the text is read from a copy in which Word did it.
        var content = DocxReader.ReadContent(
            await UpdatedFieldsCopyAsync(work, sourcePath, workDirectory, cancellationToken).ConfigureAwait(false)
                ?? sourcePath,
            work.Context.Options.Emphasis, layout.Pictures);
        var blocks = content.Blocks;

        var pdf = Path.Combine(workDirectory, "document.pdf");
        await ExportAsync(work, sourcePath, pdf, cancellationToken).ConfigureAwait(false);

        var pageTexts = PdfTextExtractor.GetPageTexts(pdf);
        layout.Warnings.AddRange(DocxPageAssigner.Assign(blocks, pageTexts));

        // A shape belongs to the page of the paragraph it is anchored in (its index is a place in the blocks as they were read).
        var effective = DocxPageAssigner.EffectivePages([.. blocks.Select(b => b.Block)], pageTexts.Count);

        // The drawings that are cut out are put on their pages before the tables are cut (a drawing found is no longer read from the page
        // image).
        PlaceDocxCrops(document, layout, content, effective, pdf, pageTexts.Count);
        MarkDocxCrosses(document, layout, content, effective, pdf, pageTexts.Count);

        // A table that runs over several pages is cut at the page breaks: each page has the rows that are on it.
        var placed = DocxPageAssigner.ExpandTables(blocks);
        layout.DocxBlocks = placed;
        layout.Blocks.AddRange(placed.Select(b => b.Block));

        for (var i = 0; i < pageTexts.Count; i++)
        {
            layout.Pdf.Add(new PdfPageRef(pdf, i));
            layout.Labels.Add(PageLabel.Page(i + 1));
            layout.Sheets.Add(null);
        }

        return layout;
    }

    // ---- pdf: the page images are the content; the text layer, when there is one, only helps (FR-076) ----

    private static async Task<Layout> LayoutPdfAsync(DocumentWork work, string sourcePath, CancellationToken cancellationToken)
    {
        var document = work.Document;
        var layout = new Layout();
        var pdf = sourcePath;
        var pageCount = await PdfRenderer.GetPageCountAsync(pdf).ConfigureAwait(false);
        var usePdfText = work.Context.Options.UsePdfText;

        using var text = usePdfText ? PdfPackage.OpenText(pdf) : null;
        var withoutText = 0;
        for (var i = 0; i < pageCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            layout.Pdf.Add(new PdfPageRef(pdf, i));
            layout.Labels.Add(PageLabel.Page(i + 1));
            layout.Sheets.Add(null);

            if (text is null)
            {
                continue;
            }

            var paragraphs = PdfPackage.TryGetParagraphs(text, i);
            foreach (var paragraph in paragraphs)
            {
                layout.Blocks.Add(new Block { Kind = BlockKind.Paragraph, Markdown = paragraph, PageIndex = i + 1 });
            }

            if (paragraphs.Count == 0)
            {
                withoutText++;
            }
        }

        if (withoutText > 0)
        {
            layout.Warnings.Add(new Warning(
                "PdfNoText",
                Loc.T("{0} of {1} pages have no text layer (a scanned page?). Their text comes only from the VLM (Step3).",
                    withoutText, pageCount)));
        }

        return layout;
    }

    // ---- pptx: one PDF page per slide ----

    private static async Task<Layout> LayoutPptxAsync(DocumentWork work, string sourcePath, string workDirectory,
        CancellationToken cancellationToken)
    {
        var document = work.Document;
        var includeHidden = work.Context.Options.IncludeHiddenSlides;
        var layout = new Layout { Pictures = NewPictureCollector(work) };
        var slides = PptxReader.Read(sourcePath, includeHidden, work.Context.Options.IncludeOffSlideText,
            work.Context.Options.Emphasis, layout.Pictures);
        if (slides.Count == 0)
        {
            layout.Warnings.Add(new Warning("EmptyDocument", Loc.T("The presentation has no slides to convert.")));
            return layout;
        }

        var source = sourcePath;
        if (includeHidden && slides.Any(s => s.Hidden))
        {
            source = Path.Combine(workDirectory, "slides.pptx");
            PptxTempCopy.CreateWithHiddenSlidesShown(sourcePath, source);
        }

        var pdf = Path.Combine(workDirectory, "document.pdf");
        await ExportAsync(work, source, pdf, cancellationToken).ConfigureAwait(false);

        var verdicts = PptxCrossExtractor.Evaluate(sourcePath);
        var pdfPages = (await PdfRenderer.GetPageCountAsync(pdf).ConfigureAwait(false));
        if (pdfPages != slides.Count)
        {
            layout.Warnings.Add(new Warning(
                "PageCountMismatch",
                Loc.T("The presentation has {0} slides to convert but the PDF has {1} pages.", slides.Count, pdfPages)));
        }

        for (var i = 0; i < Math.Min(pdfPages, slides.Count); i++)
        {
            layout.Pdf.Add(new PdfPageRef(pdf, i));
            layout.Labels.Add(PageLabel.Slide(slides[i].Number));
            layout.Sheets.Add(null);
            layout.Blocks.Add(new Block { Kind = BlockKind.SlideText, Markdown = slides[i].Markdown, PageIndex = i + 1 });
            if (verdicts.TryGetValue(slides[i].Number, out var verdict))
            {
                MarkDeleted(layout, i + 1, verdict, PageLabel.Slide(slides[i].Number));
            }
        }

        return layout;
    }

    // ---- xlsx: one temporary copy and one PDF per part of a sheet ----

    private static async Task<Layout> LayoutXlsxAsync(DocumentWork work, string sourcePath, string workDirectory,
        CancellationToken cancellationToken)
    {
        var document = work.Document;
        var layout = new Layout { Pictures = NewPictureCollector(work) };
        var sheets = XlsxReader.Read(sourcePath, work.Context.Options.IncludeHiddenSheets,
            work.Context.Options.Emphasis, layout.Pictures);
        var verdicts = XlsxCrossExtractor.Evaluate(sourcePath, sheets);

        var unitNumber = 0;
        foreach (var sheet in sheets)
        {
            foreach (var unit in ExcelUnitPlanner.Plan(sheet, work.Context.Options.ExcelRange))
            {
                cancellationToken.ThrowIfCancellationRequested();
                unitNumber++;
                var copy = Path.Combine(workDirectory, $"unit{unitNumber}.xlsx");
                ExcelTempCopy.Create(sourcePath, copy, sheet, unit, work.Context.Options.ExcelRange);
                var pdf = Path.Combine(workDirectory, $"unit{unitNumber}.pdf");
                await ExportAsync(work, copy, pdf, cancellationToken).ConfigureAwait(false);

                var pdfPages = await PdfRenderer.GetPageCountAsync(pdf).ConfigureAwait(false);
                var firstPageOfUnit = layout.Pdf.Count + 1;
                for (var i = 0; i < pdfPages; i++)
                {
                    layout.Pdf.Add(new PdfPageRef(pdf, i));
                    layout.Labels.Add(PageLabel.Sheet(sheet.Name));
                    layout.Sheets.Add(new SheetInfo(sheet.Name, unit.ColumnRange, unit.Part, unit.PartCount));
                    if (work.Context.Options.ExcelRange != ExcelRange.PrintArea
                        && ExcelUnitPlanner.DpiFactor(sheet, unit, work.Context.Options.ExcelRange) is var factor and > 1.0)
                    {
                        layout.DpiFactors[layout.Pdf.Count - 1] = factor;
                    }

                    if (verdicts.TryGetValue(sheet.Name, out var verdict))
                    {
                        // A "×" over the sheet deletes every part of the sheet. The warning is given once per sheet.
                        MarkDeleted(layout, layout.Pdf.Count, verdict, PageLabel.Sheet(sheet.Name), warn: unit.Part == 1 && i == 0);
                    }
                }

                if (pdfPages > 0)
                {
                    // A long sheet is printed on several pages, one below the other: the rows are put on the page they are on, so that each
                    // page has the
                    // table of its own rows (the text sent with the image of the page), and the Markdown of the document joins them again
                    // (FR-090).
                    int[]? rowPages = null;
                    if (pdfPages > 1)
                    {
                        try
                        {
                            rowPages = ExcelRowPages.Assign(sheet, unit.FromColumnIndex, unit.ToColumnIndex,
                                PdfTextExtractor.GetPageTexts(pdf));
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            work.Context.Logger.LogWarning("The pages of the rows of '{Sheet}' could not be found: {Message}",
                                sheet.Name, ex.Message);
                        }
                    }

                    int PageOf(int pageInUnit) => firstPageOfUnit + Math.Min(Math.Max(0, pageInUnit), pdfPages - 1);
                    PlaceSheetShapes(document, layout.Pictures, sheet, unit, work.Context.Options.ExcelRange, rowPages, PageOf, pdf);
                    foreach (var part in sheet.ToMarkdownParts(unit.FromColumnIndex, unit.ToColumnIndex, rowPages))
                    {
                        layout.Blocks.Add(new Block
                        {
                            Kind = part.IsTable ? BlockKind.SheetTable : BlockKind.Paragraph,
                            Markdown = part.Markdown,
                            PageIndex = PageOf(part.Page),
                            JoinedToPage = part.IsTable && part.Page != part.HeadPage ? PageOf(part.HeadPage) : null,
                        });
                    }
                }

                if (unit.PartCount > 1 && unit.Part == 1)
                {
                    layout.Warnings.Add(new Warning(
                        "SheetSplit",
                        Loc.T("The sheet '{0}' has too many columns for one image and was split into {1} parts.",
                            sheet.Name, unit.PartCount)));
                }
            }
        }

        if (layout.Pdf.Count == 0)
        {
            layout.Warnings.Add(new Warning("EmptyDocument", Loc.T("The workbook has no sheets with content to convert.")));
        }

        return layout;
    }

    // ---- common ----

    /// <summary>
    /// A collector of the pictures when they are saved (FR-133, FR-135): not when an extractor writes the Markdown (FR-110). A metafile is
    /// drawn at
    /// the DPI of the page images (FR-134).
    /// </summary>
    private static PictureCollector? NewPictureCollector(DocumentWork work, bool shapes = true)
    {
        var options = work.Context.Options;
        var cutShapes = shapes && options.ExtractShapes;
        return (options.ExtractPictures || cutShapes) && work.Context.ExtractorFor(work.Document.Kind) is null
            ? new PictureCollector(options.Dpi, options.ExtractPictures, cutShapes, options.GroupNearShapes, options.ShapeGroupGapPoints)
            : null;
    }

    /// <summary>
    /// Moves the worked-out places of the drawn shapes of the sheets onto the shapes as the PDF of their pages draws them (FR-136): the
    /// engine draws
    /// the columns and the rows a little differently from what their widths and heights say. A place that is not found in the PDF is kept.
    /// </summary>
    private static void SnapSheetShapes(DocumentRecord document, Layout layout)
    {
        if (document.Kind != DocumentKind.Xlsx || layout.Pictures is not { CutShapes: true } pictures)
        {
            return;
        }

        var opened = new Dictionary<string, UglyToad.PdfPig.PdfDocument?>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var picture in pictures.Pictures.Where(p => p.IsShape && p.Area?.Page is not null))
            {
                var index = picture.Area!.Page!.Value - 1;
                if (index < 0 || index >= layout.Pdf.Count)
                {
                    continue;
                }

                var reference = layout.Pdf[index];
                try
                {
                    if (!opened.TryGetValue(reference.PdfPath, out var pdf))
                    {
                        pdf = UglyToad.PdfPig.PdfDocument.Open(reference.PdfPath);
                        opened[reference.PdfPath] = pdf;
                    }

                    if (pdf is not null)
                    {
                        var before = picture.Area;
                        picture.Area = PdfShapeSnap.Snap(pdf.GetPage(reference.PageIndexInPdf + 1), before, ShapeAreas.SheetRoomPoints);
                        DocumentLog.Write(document, ReferenceEquals(before, picture.Area)
                            ? $"page {index + 1}: a drawn shape is not found in the drawing of the PDF; the worked-out place is used"
                            : $"page {index + 1}: a drawn shape is moved onto its drawing in the PDF: {Describe(picture.Area)}");
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                {
                    opened[reference.PdfPath] = null; // not readable: the worked-out places are used
                    DocumentLog.Write(document,
                        $"page {index + 1}: the drawing of the shapes could not be read from the PDF ({ex.GetType().Name}"
                        + $"); the worked-out place is used");
                }
            }
        }
        finally
        {
            foreach (var pdf in opened.Values)
            {
                pdf?.Dispose();
            }
        }
    }

    /// <summary>
    /// Puts the drawings of a docx that are cut out (FR-136) on their pages. A drawing is on one of the pages of its paragraph
    /// (<see cref="ShapePages"/>):
    /// the first page of them where it is found. A drawing that the document places on the page is found where drawn things fill its place,
    /// other than
    /// the drawings found before (<see cref="PdfShapeSnap.Fills"/>). One that follows its paragraph is looked for in the PDF near the text
    /// of the
    /// paragraph (<see cref="PdfShapeSnap.FindDown"/>, <see cref="PdfTextPlace"/>). A drawing that is not found for sure is not cut out:
    /// the pictures that
    /// are in it are written in its place (<see cref="CollectedPicture.Fallback"/>). When all the drawings of a paragraph are found, Step3
    /// does not read
    /// them again from the page image (FR-150).
    /// </summary>
    private static void PlaceDocxCrops(DocumentRecord document, Layout layout, DocxContent content,
        IReadOnlyList<int> effective, string pdfPath, int pageCount)
    {
        // Without shapes, the PDF tells the pages of the pictures, and which of them are laid over each other.
        if (layout.Pictures is not { CutShapes: true } pictures
            || (!content.Shapes.Any(s => s.Crops is { Count: > 0 })
                && !(pictures.GroupShapes && content.Shapes.Any(s => s.Pictures is { Count: > 0 }))))
        {
            return;
        }

        UglyToad.PdfPig.PdfDocument? pdf = null;
        try
        {
            pdf = UglyToad.PdfPig.PdfDocument.Open(pdfPath);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            DocumentLog.Write(document,
                $"the drawings could not be read from the PDF ({ex.GetType().Name}); "
                    + $"the drawings placed on the page are cut out where the document places them, the others are not");
        }

        try
        {
            var pages = new Dictionary<int, (double Width, double Height, IReadOnlyList<DrawnBox> Drawn, PdfTextPlace Text)?>();
            (double Width, double Height, IReadOnlyList<DrawnBox> Drawn, PdfTextPlace Text)? PageOf(int number)
            {
                if (pdf is null || number < 1 || number > pageCount)
                {
                    return null;
                }

                if (!pages.TryGetValue(number, out var read))
                {
                    try
                    {
                        var page = pdf.GetPage(number);
                        read = (page.Width, page.Height, PdfShapeSnap.Drawn(page), new PdfTextPlace(page));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                    {
                        read = null;
                        DocumentLog.Write(document, $"page {number}: the drawings could not be read from the PDF ({ex.GetType().Name})");
                    }

                    pages[number] = read;
                }

                return read;
            }

            var taken = new Dictionary<int, List<ShapeArea>>();
            // the places of the drawings found on a page: another drawing is not looked for there
            var cutOut = new List<(DocxCrop Crop, ShapeArea Area)>();
            var inlineHosts = new Dictionary<string, DocxShapes?>(); // the paragraph of each cut-out inline picture, by its mark
            var placedInOrder = new HashSet<DocxCrop>(ReferenceEqualityComparer.Instance); // only their order tells their places
            // by reference: the same picture twice in a paragraph is two equal records
            var imagePlaces = new Dictionary<DocxCrop, ShapeArea?>(ReferenceEqualityComparer.Instance);
            // where the drawings of a crop that a picture of it places begin, without room (parts of the page)
            var pictureOrigins = new Dictionary<DocxCrop, (double Left, double Top)>(ReferenceEqualityComparer.Instance);
            var inlineAnchors = new Dictionary<DocxShapes, (int Page, double Top)>();
            // the drawings of paragraphs (not of cells) that were found, in the order of the document
            List<ShapeArea> Taken(int number) => taken.TryGetValue(number, out var list) ? list : taken[number] = [];

            for (var s = 0; s < content.Shapes.Count; s++)
            {
                var shapes = content.Shapes[s];
                var (host, last) = ShapePages(content, effective, pageCount, shapes);
                var candidates = Enumerable.Range(host, last - host + 1).ToArray();
                ShapeArea? FindPicture(DocxCrop picture, int[] pages)
                {
                    if (ChoosePicture(pages, picture.Width, picture.Height, _ => picture.Left,
                            picture.FollowsParagraph ? null : picture.Top) is not { } match
                        || PageOf(match.Page) is not { } on)
                    {
                        return null;
                    }

                    return ShapeAreas.Of(match.Box.Left, match.Box.Top, match.Box.Right - match.Box.Left, match.Box.Bottom - match.Box.Top,
                        0, ShapeAreas.SheetRoomPoints, on.Width, on.Height, match.Page);
                }

                // Inline pictures first: an inline image in a textless paragraph fixes where that paragraph was laid out.
                // Without it, the previous page's table can look like the wide overlay rectangles, and a picture anchored
                // in the paragraph that is repeated on the page before cannot be told apart.
                foreach (var picture in (shapes.Pictures ?? []).Where(p => p.IsInlinePicture))
                {
                    imagePlaces[picture] = FindPicture(picture, candidates) ?? FindBetweenTexts(picture, candidates);
                }

                foreach (var picture in (shapes.Pictures ?? []).Where(p => p.IsInlinePicture && imagePlaces[p] is null))
                {
                    if (shapes.Row is null && FindInOrder(picture) is { } inOrder)
                    {
                        imagePlaces[picture] = inOrder;
                        placedInOrder.Add(picture);
                    }
                }

                // Pictures of the same size, one below the other: the one between the texts around its paragraph.
                ShapeArea? FindBetweenTexts(DocxCrop picture, int[] numbers)
                {
                    if (shapes.HostHasText || shapes.Row is not null || shapes.HostBlockIndex < 0 || pdf is null)
                    {
                        return null;
                    }

                    static bool IsBody(DocxBlock block) => !block.Floating && block.SearchText.Length > 0;
                    var before = content.Blocks.Take(shapes.HostBlockIndex + 1).LastOrDefault(IsBody)?.SearchText;
                    var after = content.Blocks.Skip(shapes.HostBlockIndex + 1).FirstOrDefault(IsBody)?.SearchText;
                    const double Touch = 3; // points: a picture and the letters around it
                    var matches = new List<ShapeArea>();
                    foreach (var number in numbers)
                    {
                        if (PageOf(number) is not { } on)
                        {
                            continue;
                        }

                        var from = before is null ? null : on.Text.BottomOfEnd(before) * on.Height - Touch;
                        var to = after is null ? null : on.Text.TopOf(after) * on.Height + Touch;
                        matches.AddRange(SafeBoxes(() => PdfShapeSnap.PictureBoxes(pdf.GetPage(number), picture.Width, picture.Height,
                                picture.Left, null, exact: true))
                            .Where(box => !(box.Top < from) && !(box.Bottom > to))
                            .Select(box => ShapeAreas.Of(box.Left, box.Top, box.Right - box.Left, box.Bottom - box.Top,
                                0, ShapeAreas.SheetRoomPoints, on.Width, on.Height, number)).OfType<ShapeArea>());
                    }

                    return matches.Count == 1 ? matches[0] : null;
                }

                var inline = (shapes.Pictures ?? []).Where(p => p.IsInlinePicture)
                    .Select(p => imagePlaces[p]).OfType<ShapeArea>().ToList();
                if (!shapes.HostHasText && inline.Count == 1 && PageOf(inline[0].Page!.Value) is { } imagePage)
                {
                    var area = inline[0];
                    inlineAnchors[shapes] = (area.Page!.Value, area.Top + ShapeAreas.SheetRoomPoints / imagePage.Height);
                    candidates = [area.Page.Value];
                }

                // Letters on the line of a picture are at its bottom: the paragraph begins where the picture does.
                if (shapes.HostHasText && inline.Count == 1 && inline[0].Page == host && PageOf(host) is { } hostPage
                    && inline[0].Top + ShapeAreas.SheetRoomPoints / hostPage.Height is var pictureTop
                    && AnchorTop(shapes, hostPage.Text) is { } textTop && pictureTop < textTop)
                {
                    inlineAnchors[shapes] = (host, pictureTop);
                }

                foreach (var picture in (shapes.Pictures ?? []).Where(p => !p.IsInlinePicture))
                {
                    imagePlaces[picture] = FindPicture(picture, candidates);
                }

                var found = 0;
                var inCell = new List<(DocxCrop Crop, ShapeArea Area)>();
                foreach (var crop in shapes.Crops ?? [])
                {
                    var area = Place(shapes, crop, host, candidates);
                    if (crop.OnInlinePicture && area is not null && !inline.Any(picture => IsOver(crop, area, picture)))
                    {
                        area = null; // beside the picture: only text
                    }

                    pictures.SetArea(crop.Mark, area);
                    if (area is null)
                    {
                        DocumentLog.Write(document, crop.OnInlinePicture
                            ? $"page {host}: boxes of words are not found over the picture of their paragraph; they are written as text"
                            : $"page {host}: a drawing is not found on its page in the PDF; it is not cut out, and the pictures in it are written as they are");
                        continue;
                    }

                    found++;
                    Taken(area.Page!.Value).Add(area);
                    if (crop.Block is not null)
                    {
                        cutOut.Add((crop, area));
                    }
                    else
                    {
                        inCell.Add((crop, area));
                    }

                    if (crop.Block is not null)
                    {
                        crop.Block.PageIndex = area.Page; // the picture is in the Markdown of the page it is on
                    }

                    DocumentLog.Write(document, $"page {area.Page}: a drawing is cut out at {Describe(area)}");
                }

                JoinInCell(shapes, inCell);
                if (shapes.CropsCoverAll && found > 0 && found == shapes.Crops!.Count && shapes.HostBlockIndex >= 0 && shapes.Row is null)
                {
                    content.Blocks[shapes.HostBlockIndex].Block.HasDrawing = false; // the drawing is a picture of its own now
                }
            }

            if (pictures.GroupShapes)
            {
                // Ordinary pictures retain their original Markdown unless the PDF identifies a single
                // placement overlapping a cut-out or another picture placed that way (a screenshot with a
                // dialog laid over it). This also handles inline pictures and separate anchors.
                var placed = imagePlaces.Where(p => p.Key.Block is not null && p.Value is not null)
                    .Select(p => (Picture: p.Key, Area: p.Value!)).ToList();
                foreach (var shapes in content.Shapes)
                {
                    // A paragraph of pictures only has no text that tells its page: it is where the PDF shows its first picture.
                    if (!shapes.HostHasText && shapes.Row is null
                        && (shapes.Pictures ?? []).FirstOrDefault(p => p.IsInlinePicture) is { Block: { } own } first
                        && imagePlaces.GetValueOrDefault(first) is { } ownArea)
                    {
                        own.PageIndex = ownArea.Page;
                    }

                    var originals = new List<string>(); // the pictures of the paragraph that stay as they are: one can be in it twice
                    foreach (var picture in shapes.Pictures ?? [])
                    {
                        if (picture.Block is null || picture.OriginalMarkdown is not { } original || pdf is null)
                        {
                            continue;
                        }

                        // What is only beside a picture that its order tells is not laid over it.
                        bool AreOver(ShapeArea a, ShapeArea b, bool inOrder) => a.Page == b.Page
                            && (inOrder ? PageOf(a.Page ?? 1) is { } on && OverlapsWithoutRoom(a, b, on.Width, on.Height) : Overlaps(a, b));
                        var isInOrder = placedInOrder.Contains(picture);
                        if (imagePlaces.GetValueOrDefault(picture) is not { } imageArea
                            || (!cutOut.Any(c => AreOver(c.Area, imageArea, isInOrder || placedInOrder.Contains(c.Crop)))
                                && !placed.Any(p => !ReferenceEquals(p.Picture, picture)
                                    && AreOver(p.Area, imageArea, isInOrder || placedInOrder.Contains(p.Picture)))))
                        {
                            originals.Add(original);
                            continue;
                        }

                        picture.Block.PageIndex = imageArea.Page; // the picture is in the Markdown of the page it is on

                        var mark = pictures.AddShape(imageArea);
                        pictures.SetFallback(mark, original);
                        var at = -1;
                        for (var skip = originals.Count(o => o == original); skip >= 0; skip--)
                        {
                            at = picture.Block.Markdown.IndexOf(original, at + 1, StringComparison.Ordinal);
                            if (at < 0)
                            {
                                break;
                            }
                        }

                        if (at < 0)
                        {
                            at = picture.Block.Markdown.IndexOf(original, StringComparison.Ordinal); // in a block of its own
                        }

                        if (at < 0)
                        {
                            pictures.SetArea(mark, null);
                            pictures.SetFallback(mark, null);
                            continue;
                        }

                        picture.Block.Markdown = picture.Block.Markdown[..at] + PictureCollector.Markdown(null, mark)
                            + picture.Block.Markdown[(at + original.Length)..];
                        var cutPicture = picture with { Mark = mark };
                        if (isInOrder)
                        {
                            placedInOrder.Add(cutPicture);
                        }

                        cutOut.Add((cutPicture, imageArea));
                        inlineHosts[mark] = picture.IsInlinePicture ? shapes : null;
                    }
                }

                JoinNear(document, pictures, cutOut, AreApart, number
                    => PageOf(number) is { } read ? (read.Width, read.Height) : (210 / 25.4 * 72, 297 / 25.4 * 72));
            }

            ShapeArea? Place(DocxShapes shapes, DocxCrop crop, int host, int[] candidates)
            {
                if (crop.Area is { } placed)
                {
                    if (pdf is null)
                    {
                        return placed with { Page = host }; // the PDF cannot be read: where the document places it
                    }

                    foreach (var number in candidates)
                    {
                        if (PageOf(number) is { } page && Safe(()
                            => PdfShapeSnap.Fills(page.Drawn, page.Width, page.Height, placed, ShapeAreas.SheetRoomPoints, Taken(number))))
                        {
                            return placed with { Page = number };
                        }
                    }

                    return null; // nothing is drawn there: a white picture would be of no use
                }

                if (crop.Width <= 0)
                {
                    return null; // not on the page at all
                }

                if (PlaceByPicture(crop, candidates) is { } byPicture)
                {
                    return byPicture;
                }

                foreach (var number in candidates)
                {
                    if (PageOf(number) is not { } page)
                    {
                        continue;
                    }

                    // How far down the drawing is meant to be: from the top of its paragraph (or the end of the block before it), or on the
                    // page. On a
                    // page after that of the paragraph, it is not known (where the paragraph went on to): it is found only where it is
                    // alone.
                    double? expected = crop.FollowsParagraph
                        ? (inlineAnchors.TryGetValue(shapes, out var inlineAnchor) && inlineAnchor.Page == number
                            ? inlineAnchor.Top : number == host ? AnchorTop(shapes, page.Text) : null) is { } anchor
                            ? anchor + crop.Top : null
                        : crop.Top;
                    var area = SafeArea(() => PdfShapeSnap.FindDown(page.Drawn, page.Width, page.Height, crop.Left,
                        crop.Width, crop.Height, crop.BandLeft, crop.BandRight, expected,
                        ShapeAreas.SheetRoomPoints, Taken(number)));
                    if (area is not null)
                    {
                        return area with { Page = number };
                    }
                }

                return null;
            }

            // Pictures of one size that nothing else tells apart: as many inline pictures in the document as pictures in the PDF, in the
            // same order, one below the other or in a row. Null when they are not so many, or stand in another way (columns).
            ShapeArea? FindInOrder(DocxCrop picture)
            {
                if (pdf is null)
                {
                    return null;
                }

                const double SameSize = 2 * PdfShapeSnap.ExactSizePoints;
                var all = content.Shapes.Where(x => x.Row is null).SelectMany(x => (x.Pictures ?? []).Where(p => p.IsInlinePicture)
                    .Select(p => (Crop: p, Pages: ShapePages(content, effective, pageCount, x), x.RightToLeft))).ToList();
                var me = all.FirstOrDefault(x => ReferenceEquals(x.Crop, picture));
                if (me.Crop is null || PageOf(me.Pages.First) is not { } size)
                {
                    return null;
                }

                bool IsSameSize(DocxCrop other) => Math.Abs(other.Width - picture.Width) * size.Width <= SameSize
                    && Math.Abs(other.Height - picture.Height) * size.Height <= SameSize;
                var same = all.Where(x => IsSameSize(x.Crop)).ToList();
                var (first, last) = me.Pages;
                for (var grown = true; grown;)
                {
                    var near = same.Where(x => x.Pages.First <= last && x.Pages.Last >= first).ToList();
                    var (from, to) = (near.Min(x => x.Pages.First), near.Max(x => x.Pages.Last));
                    grown = from < first || to > last;
                    (first, last) = (from, to);
                }

                same = [.. same.Where(x => x.Pages.First <= last && x.Pages.Last >= first)];
                var boxes = new List<(int Page, DrawnBox Box)>();
                for (var number = first; number <= last; number++)
                {
                    if (PageOf(number) is null)
                    {
                        return null;
                    }

                    var page = number;
                    boxes.AddRange(SafeBoxes(() => PdfShapeSnap.PictureBoxes(pdf.GetPage(page), picture.Width, picture.Height, null, null,
                        exact: true)).Select(box => (page, box)));
                }

                // An anchored picture of the size is not one of them, where its place across tells which it is.
                foreach (var shapes in content.Shapes)
                {
                    var (hostPage, lastPage) = ShapePages(content, effective, pageCount, shapes);
                    if (hostPage > last || lastPage < first)
                    {
                        continue;
                    }

                    var lefts = (shapes.Pictures ?? []).Where(p => !p.IsInlinePicture && p.Left is not null && IsSameSize(p))
                        .Select(p => p.Left!.Value * size.Width)
                        .Concat((shapes.Crops ?? []).Where(c => c.Left is not null).SelectMany(c => (c.Members ?? [])
                            .Where(m => m.Picture is { } own && IsSameSize(c with { Width = own.Width, Height = own.Height }))
                            .Select(m => (c.Left!.Value + m.Picture!.Value.Left) * size.Width + ShapeAreas.SheetRoomPoints)));
                    foreach (var left in lefts)
                    {
                        var own = boxes.Where(b => b.Page >= hostPage && b.Page <= lastPage && Math.Abs(b.Box.Left - left) <= SameSize).ToList();
                        if (own.Count != 1)
                        {
                            return null;
                        }

                        boxes.Remove(own[0]);
                    }
                }

                if (boxes.Count != same.Count)
                {
                    return null;
                }

                bool InARow(DrawnBox a, DrawnBox b) => Math.Abs(a.Top - b.Top) < (a.Bottom - a.Top) / 2;
                bool IsBelow(DrawnBox a, DrawnBox b) => Math.Min(a.Right, b.Right) > Math.Max(a.Left, b.Left);
                foreach (var (a, i) in boxes.Select((b, i) => (b, i)))
                {
                    if (boxes.Skip(i + 1).Any(b => b.Page == a.Page && !InARow(a.Box, b.Box) && !IsBelow(a.Box, b.Box)))
                    {
                        return null;
                    }
                }

                boxes.Sort((a, b) => a.Page != b.Page ? a.Page.CompareTo(b.Page)
                    : InARow(a.Box, b.Box) ? a.Box.Left.CompareTo(b.Box.Left) : a.Box.Top.CompareTo(b.Box.Top));

                // In a line from the right to the left, the order across is not known.
                if (Enumerable.Range(0, boxes.Count).Any(i => same[i].RightToLeft && boxes.Where((_, j) => j != i)
                    .Any(b => b.Page == boxes[i].Page && InARow(boxes[i].Box, b.Box))))
                {
                    return null;
                }

                ShapeArea? AreaOf((int Page, DrawnBox Box) b) => ShapeAreas.Of(b.Box.Left, b.Box.Top, b.Box.Right - b.Box.Left,
                    b.Box.Bottom - b.Box.Top, 0, ShapeAreas.SheetRoomPoints, size.Width, size.Height, b.Page);
                for (var i = 0; i < same.Count; i++)
                {
                    // Each is on a page of its paragraph, and where it was found in another way.
                    if (boxes[i].Page < same[i].Pages.First || boxes[i].Page > same[i].Pages.Last
                        || imagePlaces.GetValueOrDefault(same[i].Crop) is { } known && known != AreaOf(boxes[i]))
                    {
                        return null;
                    }
                }

                return AreaOf(boxes[same.FindIndex(x => ReferenceEquals(x.Crop, picture))]);
            }

            // The drawings of a paragraph of a cell that are over an inline picture of it are one picture with it, in its place.
            // Pictures that no drawing connects stay apart: a crop over several of them is split, each of its drawings with its picture.
            void JoinInCell(DocxShapes shapes, List<(DocxCrop Crop, ShapeArea Area)> crops)
            {
                var marked = (shapes.Pictures ?? []).Where(p => p.Block is null && p.Mark.Length > 0)
                    .Select(p => (Crop: p, Area: imagePlaces.GetValueOrDefault(p)))
                    .Where(p => p.Area is not null).Select(p => (p.Crop, Area: p.Area!)).ToList();
                if (marked.Count == 0)
                {
                    return;
                }

                var parts = crops.SelectMany(c => PartsOf(c.Crop, c.Area).Select(area => (c.Crop, Area: area))).ToList();

                // The first picture of the group of each picture and drawing (the drawings of one crop that meet are together).
                var groupOf = Enumerable.Range(0, marked.Count + parts.Count).ToArray();
                int GroupOf(int i)
                {
                    while (groupOf[i] != i)
                    {
                        i = groupOf[i] = groupOf[groupOf[i]];
                    }

                    return i;
                }

                void Connect(int a, int b)
                {
                    var (first, second) = (GroupOf(a), GroupOf(b));
                    groupOf[Math.Max(first, second)] = Math.Min(first, second);
                }

                for (var i = 0; i < parts.Count; i++)
                {
                    for (var p = 0; p < marked.Count; p++)
                    {
                        if (Meets(parts[i].Area, marked[p].Area))
                        {
                            Connect(p, marked.Count + i);
                        }
                    }

                    for (var k = i + 1; k < parts.Count; k++)
                    {
                        if (ReferenceEquals(parts[i].Crop, parts[k].Crop) && GroupOf(marked.Count + i) != GroupOf(marked.Count + k)
                            && Meets(parts[i].Area, parts[k].Area))
                        {
                            Connect(marked.Count + i, marked.Count + k);
                        }
                    }
                }

                var joined = new Dictionary<int, List<(DocxCrop Crop, ShapeArea Area)>>();
                foreach (var (crop, area) in crops)
                {
                    var own = parts.Select((part, i) => (part.Crop, part.Area, Group: GroupOf(marked.Count + i)))
                        .Where(part => ReferenceEquals(part.Crop, crop)).ToList();
                    var groups = own.Where(part => part.Group < marked.Count).Select(part => part.Group).Distinct().ToList();
                    foreach (var group in groups)
                    {
                        if (!joined.TryGetValue(group, out var list))
                        {
                            joined[group] = list = [.. marked.Where((_, p) => GroupOf(p) == group)];
                        }

                        // Over one group only: the whole crop is with it, as the drawings of a paragraph are one picture.
                        list.AddRange(groups.Count == 1 ? [(crop, area)]
                            : own.Where(part => part.Group == group).Select(part => (part.Crop, part.Area)));
                    }

                    if (groups.Count > 0)
                    {
                        var rest = groups.Count == 1 ? [] : own.Where(part => part.Group >= marked.Count).Select(part => part.Area).ToList();
                        pictures.SetArea(crop.Mark, rest.Count == 0 ? null : Around(rest)); // the drawings over no picture
                    }
                }

                // What a picture is written as when it is not cut out; a split crop is in each of its pictures (its words are not lost).
                var fallbacks = joined.ToDictionary(x => x.Key, x => string.Join(" ", x.Value.Select(y => y.Crop.Mark).Distinct()
                    .Select(mark => pictures.Pictures[PictureCollector.NumberOf(mark)].Fallback).OfType<string>()));
                foreach (var (group, list) in joined)
                {
                    foreach (var (crop, _) in list)
                    {
                        if (crop.IsInlinePicture)
                        {
                            pictures.SetArea(crop.Mark, null);
                        }

                        if (pictures.Pictures[PictureCollector.NumberOf(crop.Mark)].Area is null)
                        {
                            pictures.SetFallback(crop.Mark, null);
                        }
                    }

                    var around = Around([.. list.Select(x => x.Area)]);
                    pictures.SetArea(marked[group].Crop.Mark, around);
                    pictures.SetFallback(marked[group].Crop.Mark, fallbacks[group]);
                    DocumentLog.Write(document,
                        $"page {around.Page}: {list.Count} drawings over each other in a cell are one picture at {Describe(around)}");
                }
            }

            static ShapeArea Around(IReadOnlyList<ShapeArea> areas)
            {
                var left = areas.Min(a => a.Left);
                var top = areas.Min(a => a.Top);
                return new ShapeArea(left, top, areas.Max(a => a.Left + a.Width) - left, areas.Max(a => a.Top + a.Height) - top, areas[0].Page);
            }

            // The places of the drawings of a crop, each with its room; the whole crop when they are not known.
            IReadOnlyList<ShapeArea> PartsOf(DocxCrop crop, ShapeArea area)
            {
                if (PageOf(area.Page!.Value) is not { } page)
                {
                    return [area];
                }

                double roomX = ShapeAreas.SheetRoomPoints / page.Width, roomY = ShapeAreas.SheetRoomPoints / page.Height;
                ShapeArea With(double left, double top, double width, double height) =>
                    new(left - roomX, top - roomY, width + 2 * roomX, height + 2 * roomY, area.Page);
                if (crop.Area is not null)
                {
                    return crop.Parts is { Count: > 0 } parts ? [.. parts.Select(p => Clip(With(p.Left, p.Top, p.Width, p.Height)))] : [area];
                }

                // The place of a crop that follows its paragraph has room across twice (as it was read, and as it was found), but not when
                // a picture of it tells where it is.
                var (left, top) = pictureOrigins.TryGetValue(crop, out var origin) ? origin : (area.Left + 2 * roomX, area.Top + roomY);
                return crop.Members is { Count: > 0 } members
                    ? [.. members.Select(m => Clip(With(left + m.Left, top + m.Top, m.Width, m.Height)))]
                    : [area with { Left = area.Left + roomX, Width = area.Width - 2 * roomX }];

                static ShapeArea Clip(ShapeArea a)
                {
                    var left = Math.Clamp(a.Left, 0, 1);
                    var top = Math.Clamp(a.Top, 0, 1);
                    return a with { Left = left, Top = top,
                        Width = Math.Clamp(a.Left + a.Width, left, 1) - left, Height = Math.Clamp(a.Top + a.Height, top, 1) - top };
                }
            }

            // Two places meet without the room around them.
            bool Meets(ShapeArea a, ShapeArea b)
            {
                if (a.Page != b.Page || PageOf(a.Page!.Value) is not { } page)
                {
                    return false;
                }

                double roomX = ShapeAreas.SheetRoomPoints / page.Width, roomY = ShapeAreas.SheetRoomPoints / page.Height;
                return Math.Min(a.Left + a.Width, b.Left + b.Width) - roomX > Math.Max(a.Left, b.Left) + roomX
                    && Math.Min(a.Top + a.Height, b.Top + b.Height) - roomY > Math.Max(a.Top, b.Top) + roomY;
            }

            // Two figures with inline pictures of different paragraphs, that the text keeps apart: their paragraphs have text of their own
            // (the steps of a list), or a text of the body is between them.
            bool AreApart(IReadOnlyList<(DocxCrop Crop, ShapeArea Area)> a, IReadOnlyList<(DocxCrop Crop, ShapeArea Area)> b)
            {
                var hosts = a.Select(x => inlineHosts.GetValueOrDefault(x.Crop.Mark)).OfType<DocxShapes>().ToList();
                var others = b.Select(x => inlineHosts.GetValueOrDefault(x.Crop.Mark)).OfType<DocxShapes>().ToList();
                if (hosts.Count == 0 || others.Count == 0 || hosts.Any(h => others.Any(o => ReferenceEquals(h, o))))
                {
                    return false;
                }

                if (hosts.Concat(others).All(h => h.HostHasText))
                {
                    return true;
                }

                var number = a[0].Area.Page ?? 1;
                if (PageOf(number) is not { } page)
                {
                    return false;
                }

                var (upper, lower) = a.Min(x => x.Area.Top) <= b.Min(x => x.Area.Top) ? (a, b) : (b, a);
                var room = ShapeAreas.SheetRoomPoints / page.Height;
                var from = upper.Max(x => x.Area.Top + x.Area.Height) - room - 3 / page.Height; // a letter may touch the picture above it
                var to = lower.Min(x => x.Area.Top) + room;
                return content.Blocks.Any(block => !block.Floating && block.SearchText.Length > 0
                    && page.Text.TopOf(block.SearchText) is { } top && top >= from && top < to);
            }

            // A drawing of the crop is over the picture: their places without the room around them meet.
            bool IsOver(DocxCrop crop, ShapeArea area, ShapeArea picture)
            {
                if (area.Page != picture.Page || PageOf(area.Page!.Value) is not { } page)
                {
                    return false;
                }

                double roomX = ShapeAreas.SheetRoomPoints / page.Width, roomY = ShapeAreas.SheetRoomPoints / page.Height;
                // The place of a crop that follows its paragraph has room across twice: as it was read, and as it was found. A picture of it
                // that tells where it is says so without room.
                var (left, top) = pictureOrigins.TryGetValue(crop, out var origin) ? origin
                    : (area.Left + (crop.Area is null ? 2 : 1) * roomX, area.Top + roomY);
                var right = area.Left + area.Width - (left - area.Left);
                var bottom = area.Top + area.Height - roomY;
                bool Meets(double l, double t, double r, double b) =>
                    Math.Min(r, picture.Left + picture.Width - roomX) > Math.Max(l, picture.Left + roomX)
                    && Math.Min(b, picture.Top + picture.Height - roomY) > Math.Max(t, picture.Top + roomY);
                return crop.Members is { } members
                    ? members.Any(m => Meets(left + m.Left, top + m.Top, left + m.Left + m.Width, top + m.Top + m.Height))
                    : Meets(left, top, right, bottom);
            }

            // leftOf: the place across, from the width of the page in points.
            (int Page, DrawnBox Box)? ChoosePicture(int[] numbers, double width, double height, Func<double, double?> leftOf, double? top) =>
                PdfShapeSnap.ChoosePicture(numbers, (number, exact) => pdf is not null && PageOf(number) is { } page
                    ? SafeBoxes(() => PdfShapeSnap.PictureBoxes(pdf.GetPage(number), width, height, leftOf(page.Width), top, exact))
                    : []);

            // A picture of the crop that the PDF shows in one place only tells where the whole crop is: the document says where its
            // drawings are from one another. Nothing around them is taken in (a table just below). Null when there is no such picture,
            // when two of them do not agree, or when a drawing is not where it should be (Word moves one that would leave the page).
            ShapeArea? PlaceByPicture(DocxCrop crop, int[] candidates)
            {
                if (pdf is null || crop.Members is not { } members || crop.Left is not { } cropLeft)
                {
                    return null;
                }

                const double Agree = 3; // points
                (int Page, double Left, double Top)? origin = null;
                foreach (var member in members)
                {
                    if (member.Picture is not { } picture)
                    {
                        continue;
                    }

                    if (ChoosePicture(candidates, picture.Width, picture.Height,
                            width => cropLeft + ShapeAreas.SheetRoomPoints / width + picture.Left, null) is not { } chosen
                        || PageOf(chosen.Page) is not { } page)
                    {
                        continue;
                    }

                    var match = (chosen.Page, Left: chosen.Box.Left - picture.Left * page.Width,
                        Top: chosen.Box.Top - picture.Top * page.Height);
                    if (origin is { } known && (known.Page != match.Page || Math.Abs(known.Left - match.Left) > Agree
                        || Math.Abs(known.Top - match.Top) > Agree))
                    {
                        return null;
                    }

                    origin ??= match;
                }

                if (origin is not { } found || PageOf(found.Page) is not { } on)
                {
                    return null;
                }

                ShapeArea? AreaOf(double left, double top, double width, double height) => ShapeAreas.Of(
                    found.Left + left * on.Width, found.Top + top * on.Height, width * on.Width, height * on.Height,
                    0, ShapeAreas.SheetRoomPoints, on.Width, on.Height, found.Page);
                if (members.Any(m => m.IsDrawn && (AreaOf(m.Left, m.Top, m.Width, m.Height) is not { } place
                    || !Safe(() => PdfShapeSnap.Fills(on.Drawn, on.Width, on.Height, place, ShapeAreas.SheetRoomPoints,
                        Taken(found.Page))))))
                {
                    return null;
                }

                pictureOrigins[crop] = (found.Left / on.Width, found.Top / on.Height);
                return AreaOf(0, 0, members.Max(m => m.Left + m.Width), members.Max(m => m.Top + m.Height));
            }

            double? AnchorTop(DocxShapes shapes, PdfTextPlace text) =>
                shapes.AnchorText is { } own ? text.TopOf(own)
                : shapes.HostBlockIndex >= 0 && content.Blocks[shapes.HostBlockIndex].SearchText is { Length: > 0 } before
                    ? text.BottomOfEnd(before)
                : null;
        }
        finally
        {
            pdf?.Dispose();
        }

        static bool Safe(Func<bool> check)
        {
            try
            {
                return check();
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                return false;
            }
        }

        // More than a point: pictures that only touch do not overlap.
        static bool OverlapsWithoutRoom(ShapeArea a, ShapeArea b, double width, double height) =>
            Math.Min(a.Left + a.Width, b.Left + b.Width) - Math.Max(a.Left, b.Left) > (2 * ShapeAreas.SheetRoomPoints + 1) / width
            && Math.Min(a.Top + a.Height, b.Top + b.Height) - Math.Max(a.Top, b.Top) > (2 * ShapeAreas.SheetRoomPoints + 1) / height;

        static bool Overlaps(ShapeArea a, ShapeArea b) =>
            Math.Min(a.Left + a.Width, b.Left + b.Width) > Math.Max(a.Left, b.Left)
            && Math.Min(a.Top + a.Height, b.Top + b.Height) > Math.Max(a.Top, b.Top);

        static IReadOnlyList<DrawnBox> SafeBoxes(Func<IReadOnlyList<DrawnBox>> find)
        {
            try
            {
                return find();
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                return [];
            }
        }

        static ShapeArea? SafeArea(Func<ShapeArea?> find)
        {
            try
            {
                return find();
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// "Group nearby shapes" (FR-136): the drawings found on a page that are together by <see cref="ShapeGrouping"/> (as on a slide and a
    /// sheet) are
    /// one picture. A diagram is often drawn with shapes anchored in several paragraphs, each found
    /// apart. The first of them in the document is the picture of all, with the place around them all; the others write nothing (their
    /// pictures are
    /// written in the place of the first if it cannot be cut out).
    /// </summary>
    private static void JoinNear(DocumentRecord document, PictureCollector pictures, List<(DocxCrop Crop, ShapeArea Area)> cutOut,
        Func<IReadOnlyList<(DocxCrop Crop, ShapeArea Area)>, IReadOnlyList<(DocxCrop Crop, ShapeArea Area)>, bool> areApart,
        Func<int, (double Width, double Height)> sizeOf)
    {
        foreach (var page in cutOut.GroupBy(c => c.Area.Page))
        {
            var items = page.ToList();
            var (width, height) = sizeOf(page.Key ?? 1);
            // Two places without the room around them.
            double roomX = 2 * ShapeAreas.SheetRoomPoints / width, roomY = 2 * ShapeAreas.SheetRoomPoints / height;
            bool Meet(ShapeArea a, ShapeArea b) =>
                Math.Min(a.Left + a.Width, b.Left + b.Width) - Math.Max(a.Left, b.Left) > roomX
                && Math.Min(a.Top + a.Height, b.Top + b.Height) - Math.Max(a.Top, b.Top) > roomY;

            // First what is laid over each other: a figure. Then the figures that are near each other, unless the text keeps them apart.
            var figures = ShapeGrouping.Groups([.. items.Select(_ => (0.0, 0.0))], 0, alone: _ => true,
                    laidOver: (i, j) => Meet(items[i].Area, items[j].Area))
                .Select(g => g.Select(i => items[i]).ToList()).ToList();
            (double Top, double Bottom) Rows(List<(DocxCrop Crop, ShapeArea Area)> figure) =>
                (figure.Min(x => x.Area.Top) * height, figure.Max(x => x.Area.Top + x.Area.Height) * height);
            var groups = ShapeGrouping.Groups([.. figures.Select(_ => (0.0, 0.0))], 0, alone: _ => true,
                    laidOver: (i, j) => Rows(figures[i]) is var a && Rows(figures[j]) is var b
                        && ShapeGrouping.Together(a.Top, a.Bottom, b.Top, b.Bottom, pictures.GroupGapPoints)
                        && !areApart(figures[i], figures[j]))
                .Select(g => g.SelectMany(i => figures[i]).ToList());
            foreach (var group in groups.Where(g => g.Count > 1))
            {
                var ordered = group.OrderBy(g => cutOut.IndexOf(g)).ToList();
                var left = ordered.Min(g => g.Area.Left);
                var top = ordered.Min(g => g.Area.Top);
                var all = new ShapeArea(left, top, ordered.Max(g => g.Area.Left + g.Area.Width) - left,
                    ordered.Max(g => g.Area.Top + g.Area.Height) - top, page.Key);
                var first = ordered[0].Crop.Mark;
                pictures.SetArea(first, all);
                pictures.SetFallback(first, string.Join("\n\n", ordered.Select(g
                    => pictures.Pictures[PictureCollector.NumberOf(g.Crop.Mark)].Fallback).OfType<string>()));
                foreach (var (crop, _) in ordered.Skip(1))
                {
                    pictures.SetArea(crop.Mark, null);
                    pictures.SetFallback(crop.Mark, null);
                }

                DocumentLog.Write(document,
                    $"page {page.Key}: {ordered.Count} drawings near each other are one picture at {Describe(all)}");
            }
        }
    }

    /// <summary>
    /// The pages that the shapes of a paragraph can be on (1-based, first and last): in a table, the page of their row; in a paragraph with
    /// text, the
    /// pages of the paragraph; in a paragraph without text, from the last page of the block before it to the first page of the next block
    /// with text
    /// (empty paragraphs, which have no block, can fill pages in between).
    /// </summary>
    /// <param name="wholeRow">In a table, every page the row can be on (from its page to that of the next row), not only the page where it
    /// begins: a
    /// "×" anchored in a later paragraph of a cell is drawn where that paragraph is (the "×" check; a cut-out keeps the page of the
    /// row).</param>
    internal static (int First, int Last) ShapePages(DocxContent content, IReadOnlyList<int> effective,
        int pageCount, DocxShapes shapes, bool wholeRow = false)
    {
        var count = Math.Max(1, pageCount);
        int Clamp(int page) => Math.Clamp(page, 1, count);
        var index = shapes.HostBlockIndex;
        if (index < 0 || index >= content.Blocks.Count)
        {
            return (1, Clamp(content.Blocks.Count > 0 && index < 0 ? effective[0] : count));
        }

        var block = content.Blocks[index];
        if (shapes.Row is { } row)
        {
            var page = Clamp(block.RowPages is { } rows && row < rows.Count ? rows[row] : effective[index]);
            if (!wholeRow)
            {
                return (page, page);
            }

            // To the page of the next row, or to the last page of the table (or the page after it, where the last row may end).
            var rowEnd = block.RowPages is { } all && row + 1 < all.Count
                ? all[row + 1]
                : new[] { page }.Concat(block.RowPages ?? []).Concat(block.Segments?.Select(p => p.Page) ?? []).Max() + 1;
            return (page, Math.Max(page, Clamp(rowEnd)));
        }

        var start = Clamp(effective[index]);
        var end = Clamp(new[] { start }
            .Concat(block.RowPages ?? [])
            .Concat(block.Segments?.Select(p => p.Page) ?? [])
            .Concat(block.CodeLinePages ?? [])
            .Max());
        if (shapes.HostHasText)
        {
            return (start, Math.Max(start, end));
        }

        // The next block that has text, found in the PDF: a cut-out picture after the paragraph has no page of its own yet.
        var after = Enumerable.Range(index + 1, Math.Max(0, content.Blocks.Count - index - 1)).FirstOrDefault(i
            => content.Blocks[i].SearchText.Length > 0, -1);
        var next = after >= 0 && after < effective.Count ? Clamp(effective[after]) : count;
        return (end, Math.Max(end, next));
    }

    /// <summary>
    /// The deleted pages of a docx (FR-012). Each "×" of the document is the shapes of one paragraph that make one
    /// (<see cref="CrossShapeDetector"/>),
    /// or the lines over the page of paragraphs that can be on the same page (<see cref="ShapePages"/>) and make one together (two lines in
    /// two
    /// paragraphs): it can be on the pages of those paragraphs. Lines of several "×" (empty paragraphs on several pages) are as many "×" as
    /// pairs of
    /// lines the other way round. Each "×" deletes the first of its pages where the PDF draws a "×" (<see cref="PdfShapeSnap.HasCross"/>)
    /// that is
    /// not deleted by another one. When the PDF does not show where it is, no page is taken as deleted: a page is not lost because the
    /// place of a
    /// drawing was not found.
    /// </summary>
    private static void MarkDocxCrosses(DocumentRecord document, Layout layout, DocxContent content,
        IReadOnlyList<int> effective, string pdfPath, int pageCount)
    {
        var crosses = new List<(int First, int Last, CrossVerdict Verdict, List<(int First, int Last, bool AntiDiagonal)>? Lines,
            (bool Lines, bool Multiply) Kinds)>();
        var rest = new List<(int First, int Last, IReadOnlyList<ShapeBox> Boxes)>();
        foreach (var shapes in content.Shapes.Where(s => s.Boxes.Count > 0))
        {
            var (first, last) = ShapePages(content, effective, pageCount, shapes, wholeRow: true);
            var verdict = CrossShapeDetector.Evaluate(shapes.Boxes, CrossShapeDetector.WordCoverageThreshold);
            if (verdict.IsCross)
            {
                crosses.Add((first, last, verdict, null, CrossShapeDetector.Kinds(shapes.Boxes, CrossShapeDetector.WordCoverageThreshold)));
            }
            else
            {
                MarkDeleted(layout, first, verdict, PageLabel.Page(first)); // a freehand drawing over the page is warned about
                if (shapes.Boxes.Where(b
                    => CrossShapeDetector.IsLargeLine(b, CrossShapeDetector.WordCoverageThreshold)).ToList() is { Count: > 0 } lines)
                {
                    rest.Add((first, last, lines));
                }
            }
        }

        // The lines over the page of paragraphs whose pages overlap are taken together (other shapes do not make those pages fewer): a "×"
        // is a
        // line each way that can both be on its page (LineCrossPages).
        foreach (var group in Overlapping(rest))
        {
            var verdict = CrossShapeDetector.Evaluate(group.SelectMany(g => g.Boxes), CrossShapeDetector.WordCoverageThreshold);
            if (verdict.IsCross)
            {
                crosses.Add((group.Min(g => g.First), group.Max(g => g.Last), verdict,
                    [.. group.SelectMany(g => g.Boxes.Select(b => (g.First, g.Last, b.AntiDiagonal)))], (true, false)));
            }
        }

        crosses.Sort((a, b) => a.First != b.First ? a.First.CompareTo(b.First) : a.Last.CompareTo(b.Last));

        if (crosses.Count == 0)
        {
            return;
        }

        using var pdf = OpenForFit(pdfPath);
        foreach (var (first, last, verdict, lines, kinds) in crosses)
        {
            bool Deletable(int p) => !layout.DeletedPages.Contains(p) && HasCross(p, kinds);
            var pages = lines is null ? [.. Enumerable.Range(first, last - first + 1).Where(Deletable).Take(1)]
                : LineCrossPages(lines, Deletable);
            foreach (var page in pages)
            {
                MarkDeleted(layout, page, verdict, PageLabel.Page(page));
            }

            if (pages.Count == 0)
            {
                DocumentLog.Write(document,
                    $"pages {first} to {last}"
                    + $": shapes make a \"×\", but no \"×\" is found on those pages in the PDF; no page is taken as deleted");
            }
        }

        // The groups of the shapes whose pages overlap (one after another, by their first pages).
        static List<List<(int First, int Last, IReadOnlyList<ShapeBox> Boxes)>> Overlapping(List<(int First,
            int Last, IReadOnlyList<ShapeBox> Boxes)> all)
        {
            var groups = new List<List<(int First, int Last, IReadOnlyList<ShapeBox> Boxes)>>();
            var reach = int.MinValue;
            foreach (var item in all.OrderBy(a => a.First).ThenBy(a => a.Last))
            {
                if (groups.Count == 0 || item.First > reach)
                {
                    groups.Add([]);
                    reach = item.Last;
                }

                groups[^1].Add(item);
                reach = Math.Max(reach, item.Last);
            }

            return groups;
        }

        bool HasCross(int number, (bool Lines, bool Multiply) kinds)
        {
            try
            {
                return pdf is not null && number >= 1 && number <= pdf.NumberOfPages
                    && PdfShapeSnap.HasCross(pdf.GetPage(number), kinds.Lines, kinds.Multiply);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                return false;
            }
        }
    }

    private static string Describe(ShapeArea? area) => area is null
        ? "nowhere"
        : string.Create(CultureInfo.InvariantCulture,
            $"left {area.Left:0.###}, top {area.Top:0.###}, {area.Width:0.###} x {area.Height:0.###} of the page");

    /// <summary>
    /// Works out where the drawn shapes of one printed part of a sheet are on its pages (FR-136), from the widths of the columns, the
    /// heights of the
    /// rows and how much the part is shrunk to fit the A3 page (<see cref="ExcelTempCopy"/>). Not for a sheet that follows its own print
    /// setup.
    /// </summary>
    private static void PlaceSheetShapes(
        DocumentRecord document, PictureCollector? pictures, SheetContent sheet, ExcelUnit unit, ExcelRange range,
        IReadOnlyList<int>? rowPages, Func<int, int> pageOf, string pdfPath)
    {
        if (pictures is not { CutShapes: true } || range == ExcelRange.PrintArea || sheet.Shapes.Count == 0)
        {
            return;
        }

        var widths = sheet.ShapeColumnWidthsPoints;
        var heights = sheet.RowHeightsPoints;
        double Sum(double[] sizes, int from, int to) => sizes.Skip(from).Take(Math.Max(0, to - from)).Sum();
        var partLeft = Sum(widths, 0, unit.FromColumnIndex);
        var partWidth = Sum(widths, unit.FromColumnIndex, unit.ToColumnIndex + 1);
        var landscape = range != ExcelRange.Sheet || ExcelUnitPlanner.IsLandscape(sheet);
        var pageWidth = landscape ? ShapeAreas.A3LongPoints : ShapeAreas.A3ShortPoints;
        var pageHeight = landscape ? ShapeAreas.A3ShortPoints : ShapeAreas.A3LongPoints;
        var scale = ShapeAreas.SheetScale(partWidth, heights.Sum(), pageWidth, pageHeight, fitHeight: range == ExcelRange.Sheet);
        int PageInPart(int row) => rowPages is null || rowPages.Count == 0 ? 0 : rowPages[Math.Clamp(row, 0, rowPages.Count - 1)];

        bool InUnit(int column) => column >= unit.FromColumnIndex && column <= unit.ToColumnIndex;
        var shapes = sheet.Shapes.Where(s => s.Parts is { Count: > 1 } parts ? parts.Any(p => InUnit(p.Column))
            : InUnit(s.Column)).ToList();
        if (shapes.Count == 0)
        {
            return;
        }

        // From the top of the page, in points: where the rows of a page are worked out to be (its first row printed at the top margin).
        double TopOfPage(int page) => Sum(heights, 0, Enumerable.Range(0, heights.Length).FirstOrDefault(r => PageInPart(r) == page));
        double Worked(double sheetY, int page) => ShapeAreas.SheetMarginPoints + (sheetY - TopOfPage(page)) * scale;

        // The rows are printed a little taller or shorter than their heights say; the rows whose text is found on the page tell how
        // (PdfRowFit).
        var fits = new Dictionary<int, PdfRowFit?>();
        using var pdf = OpenForFit(pdfPath);
        PdfRowFit? FitOf(int page)
        {
            if (!fits.TryGetValue(page, out var fit))
            {
                var rows = Enumerable.Range(0, sheet.Rows.Length)
                    .Where(r => PageInPart(r) == page && heights[r] > 0)
                    .Select(r => (Text: Enumerable.Range(unit.FromColumnIndex, unit.ToColumnIndex - unit.FromColumnIndex + 1)
                        .Select(c => c < sheet.Rows[r].Length ? sheet.Rows[r][c].Trim() : string.Empty).FirstOrDefault(t
                            => t.Length > 0) ?? string.Empty,
                        Bottom: Worked(Sum(heights, 0, r + 1), page)))
                    .Where(r => r.Text.Length > 0)
                    .ToList();
                try
                {
                    fit = pdf is null || page >= pdf.NumberOfPages ? null : PdfRowFit.Fit(pdf.GetPage(page + 1), rows);
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                {
                    fit = null;
                }

                fits[page] = fit;
            }

            return fit;
        }

        ShapeArea? Place(double sheetX, double sheetY, double sheetWidth, double sheetHeight, double degrees, int page, out PdfRowFit? fit)
        {
            var x = ShapeAreas.SheetMarginPoints + (sheetX - partLeft) * scale;
            var y = Worked(sheetY, page);
            var height = sheetHeight * scale;
            fit = FitOf(page);
            if (fit is not null)
            {
                height *= fit.Scale;
                y = fit.Map(y);
            }

            return ShapeAreas.Of(x, y, sheetWidth * scale, height, degrees, ShapeAreas.SheetRoomPoints,
                pageWidth, pageHeight, pageOf(page));
        }

        void Log(double sheetX, double sheetY, double sheetWidth, double sheetHeight, PdfRowFit? fit,
            int page, ShapeArea? area, string what) => DocumentLog.Write(document,
            FormattableString.Invariant(
                $"sheet '{sheet.Name}': {what} at {sheetX:0.#},{sheetY:0.#} ({sheetWidth:0.#} x {sheetHeight:0.#} pt), part {partWidth:0.#} x {heights.Sum():0.#} pt shrunk to {scale:0.##}")
            + (fit is null ? ", rows not found in the PDF"
                : FormattableString.Invariant($", rows fitted by {fit.Rows} found in the PDF ({fit.Scale:0.###} x + {fit.Offset:0.#} pt)"))
            + FormattableString.Invariant($": page {pageOf(page)} at {Describe(area)}"));

        foreach (var shape in shapes)
        {
            // Shapes cut out together that are printed on more than one page, or in more than one part across: each page of each part is
            // cut out
            // on its own, and written at the cell of its top shape (so on its page), in place of the picture of them all (which goes).
            if (shape.Parts is { Count: > 1 } parts
                && (parts.Any(p => !InUnit(p.Column)) || parts.Select(p => PageInPart(p.Row)).Distinct().Count() > 1))
            {
                pictures.Pictures[shape.Mark].Area = null;
                var own = PictureCollector.MarkStart + shape.Mark.ToString(CultureInfo.InvariantCulture) + PictureCollector.MarkEnd;
                // The reference of the group: its link is its mark (the text of another picture may have the same characters).
                bool OfTheGroup(SheetPicture p) => p.Markdown.EndsWith("](" + own + ")", StringComparison.Ordinal);
                var described = !sheet.Pictures.Any(OfTheGroup); // a part before had its text
                var placed = new List<SheetPicture>();
                foreach (var onPage in parts.Where(p => InUnit(p.Column)).GroupBy(p => PageInPart(p.Row)).OrderBy(g => g.Key))
                {
                    var left = onPage.Min(p => p.X);
                    var top = onPage.Min(p => p.Y);
                    var width = onPage.Max(p => p.X + p.Width) - left;
                    var height = onPage.Max(p => p.Y + p.Height) - top;
                    if (width < PictureCollector.MinShapeSidePoints || height < PictureCollector.MinShapeSidePoints)
                    {
                        continue; // only a small arrow or line of them is on this page
                    }

                    var piece = Place(left, top, width, height, 0, onPage.Key, out var pieceFit);
                    placed.Add(new SheetPicture(onPage.Min(p => p.Row), onPage.Min(p => p.Column),
                        PictureCollector.Markdown(described ? null : shape.Description, pictures.AddShape(piece))));
                    described = true;
                    Log(left, top, width, height, pieceFit, onPage.Key, piece,
                        $"{onPage.Count()} of {parts.Count} drawn shapes cut out together (printed on more than one page)");
                }

                if (placed.Count > 0)
                {
                    sheet.Pictures = [.. sheet.Pictures.Where(p => !OfTheGroup(p)), .. placed];
                }

                continue; // nothing cut out (only small arrows or lines on each page): the group keeps its place, with its text
            }

            var page = PageInPart(shape.Row);
            var area = pictures.Pictures[shape.Mark].Area = Place(shape.X, shape.Y, shape.Width, shape.Height,
                shape.Degrees, page, out var fit);
            Log(shape.X, shape.Y, shape.Width, shape.Height, fit, page, area, "a drawn shape");
        }
    }

    private static UglyToad.PdfPig.PdfDocument? OpenForFit(string pdfPath)
    {
        try
        {
            return UglyToad.PdfPig.PdfDocument.Open(pdfPath);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>
    /// The pages that the lines over the page of a "×" drawn in several paragraphs delete (FR-012): each "×" is a line each way (down to
    /// the right,
    /// up to the right) that can both be on its page (the pages of their paragraphs), on a page where the PDF draws one
    /// (<paramref name="deletable"/>).
    /// A line goes into one "×" at most; page by page, the lines whose pages end first are taken first.
    /// </summary>
    internal static List<int> LineCrossPages(IReadOnlyList<(int First, int Last, bool AntiDiagonal)> lines, Func<int, bool> deletable)
    {
        var pages = new List<int>();
        if (lines.Count == 0)
        {
            return pages;
        }

        var used = new bool[lines.Count];
        int Free(int page, bool anti) => Enumerable.Range(0, lines.Count)
            .Where(i => !used[i] && lines[i].AntiDiagonal == anti && lines[i].First <= page && page <= lines[i].Last)
            .OrderBy(i => lines[i].Last)
            .DefaultIfEmpty(-1)
            .First();
        for (var page = lines.Min(l => l.First); page <= lines.Max(l => l.Last); page++)
        {
            int down = Free(page, false), up = Free(page, true);
            if (down >= 0 && up >= 0 && deletable(page))
            {
                used[down] = used[up] = true;
                pages.Add(page);
            }
        }

        return pages;
    }

    /// <summary>Records that a page is a deleted page, or warns about a drawing that cannot be judged.</summary>
    private static void MarkDeleted(Layout layout, int page, CrossVerdict verdict, string where, bool warn = true)
    {
        if (verdict.IsCross)
        {
            layout.DeletedPages.Add(page);
        }
        else if (verdict.HasUnsupportedLargeShape && warn)
        {
            layout.Warnings.Add(new Warning(
                "ShapeUnsupported",
                Loc.T(
                    "{0} has a freehand drawing over the whole page. If it is a \"×\" mark it cannot be recognised, so the page is converted as usual.",
                    PageLabel.Text(where, CultureInfo.CurrentUICulture)),
                page));
        }
    }

    /// <summary>
    /// A copy of the docx saved by Word with its fields updated, when the document has numbered figures or tables and the engine is Office;
    /// otherwise null (the original is read). The numbers in the file can be old, and the page images show the new ones.
    /// </summary>
    private static async Task<string?> UpdatedFieldsCopyAsync(DocumentWork work, string sourcePath, string workDirectory,
        CancellationToken cancellationToken)
    {
        if (work.Context.Engine is not IFieldUpdatingEngine updating || !DocxFieldProbe.HasCountingFields(sourcePath))
        {
            return null;
        }

        var copy = Path.Combine(workDirectory, "fields-updated.docx");
        try
        {
            if (await updating.TryUpdateFieldsAsync(sourcePath, copy, work.Context.EngineTimeout,
                cancellationToken).ConfigureAwait(false) && File.Exists(copy))
            {
                return copy;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the original is read
        }

        work.Context.Logger.LogInformation("The fields of {Source} could not be updated by Word; the numbers saved in the file are used.",
            work.Document.SourcePath);
        return null;
    }

    private static async Task ExportAsync(DocumentWork work, string source, string pdf, CancellationToken cancellationToken)
    {
        var kind = work.Document.Kind;
        await work.Context.Engine.ExportPdfAsync(
            new PdfExportRequest(source, kind, pdf, work.Context.EngineTimeout),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Renders the page images and fills the pages and blocks of the document.</summary>
    private static async Task BuildPagesAsync(DocumentRecord document, Layout layout, int dpi, CancellationToken cancellationToken)
    {
        var total = layout.Pdf.Count;
        var pages = new List<PageRecord>(total);
        var opened = new Dictionary<string, Windows.Data.Pdf.PdfDocument>(StringComparer.OrdinalIgnoreCase);
        var textSources = new Dictionary<string, UglyToad.PdfPig.PdfDocument?>(StringComparer.OrdinalIgnoreCase);

        try
        {
        for (var i = 0; i < total; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var index = i + 1;
            var imageFile = MarkdownRenderer.ImageFileName(index, total);
            var page = new PageRecord
            {
                Index = index,
                SourceLabel = layout.Labels[i],
                ImageFile = imageFile,
                Sheet = layout.Sheets[i],
                IsDeleted = layout.DeletedPages.Contains(index),
            };
            if (page.IsDeleted)
            {
                page.Step3 = PageStep3Status.Skipped; // a deleted page is never read by the VLM
            }

            try
            {
                var reference = layout.Pdf[i];
                if (!opened.TryGetValue(reference.PdfPath, out var pdfDocument))
                {
                    pdfDocument = await PdfRenderer.OpenAsync(reference.PdfPath).ConfigureAwait(false);
                    opened[reference.PdfPath] = pdfDocument;
                }

                var pageDpi = layout.DpiFactors.TryGetValue(i, out var factor)
                    ? Math.Clamp((int)Math.Round(dpi * factor), dpi, Math.Max(dpi, MaxRaisedDpi)) : dpi;
                var rendered = await PdfRenderer.RenderPageAsync(
                    pdfDocument,
                    reference.PageIndexInPdf,
                    pageDpi,
                    Path.Combine(document.OutputFolder, imageFile.Replace('/', Path.DirectorySeparatorChar)),
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                // A page with nothing on it is not sent to the VLM (FR-082).
                if (!page.IsDeleted && PageBlank.IsBlank(rendered.Path, ignoreHeaderAndFooter: document.Kind == DocumentKind.Docx))
                {
                    page.IsBlank = true;
                    page.Step3 = PageStep3Status.Skipped;
                }

                DocumentLog.Write(document, $"page {index} ({page.SourceLabel}): {rendered.Width} x {rendered.Height} px at {pageDpi} dpi"
                    + $" ({DocumentLog.PageSize(rendered.Width, rendered.Height, pageDpi)}), {imageFile}"
                    + (page.IsDeleted ? "; deleted page (a × over the whole page): its text is left out and the VLM does not read it"
                        : string.Empty)
                    + (page.IsBlank
                        ? (document.Kind == DocumentKind.Docx
                            ? "; blank page (nothing but the header and the footer): the VLM does not read it"
                            : "; blank page: the VLM does not read it")
                        : string.Empty));
            }
            catch (PageTooLargeException ex)
            {
                // One page that is too large does not stop the document (FR-029): the page is kept without an image.
                page.ImageFile = string.Empty;
                page.Error = ex.Message;
                layout.Warnings.Add(new Warning("ImageFailed", ex.Message, index));
                DocumentLog.Write(document, $"page {index} ({page.SourceLabel}): no image: {ex.Message}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                DocumentLog.Write(document,
                    $"page {index} ({page.SourceLabel}): the image could not be made: {ex.GetType().Name}: {ex.Message}");
                throw;
            }

            page.TextLines = TextLinesOf(layout.Pdf[i], textSources);
            pages.Add(page);
        }
        }
        finally
        {
            foreach (var source in textSources.Values)
            {
                source?.Dispose();
            }
        }

        // The text of a deleted page is not kept: it must not reach the Markdown (FR-012).
        var effective = DocxPageAssigner.EffectivePages(layout.Blocks, total);
        var kept = layout.Blocks.Where((_, i) => !layout.DeletedPages.Contains(effective[i])).ToList();

        // The note that a changed input made the file start over (FR-015) was added before this step; keep it.
        var carried = document.Warnings.Where(w => w.Code == Jobs.ResumePlanner.RestartedCode).ToList();

        document.Pages = pages;
        document.Blocks = kept;
        document.Warnings = [.. carried, .. layout.Warnings];
    }

    /// <summary>The lines of text of a page, from the PDF, for cutting the page into bands (FR-041); <c>null</c> when they cannot be
    /// read.</summary>
    private static List<LineSpan>? TextLinesOf(PdfPageRef reference, Dictionary<string, UglyToad.PdfPig.PdfDocument?> sources)
    {
        try
        {
            if (!sources.TryGetValue(reference.PdfPath, out var source))
            {
                source = UglyToad.PdfPig.PdfDocument.Open(reference.PdfPath);
                sources[reference.PdfPath] = source;
            }

            return source is null ? null : [.. PdfLineExtractor.GetLines(source, reference.PageIndexInPdf)];
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            sources[reference.PdfPath] = null; // not readable: the pages of this PDF are read whole
            return null;
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left behind in the state folder; it is removed with the job.
        }
    }
}
