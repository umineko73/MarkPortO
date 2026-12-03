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

using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Markdown;
using MarkPortO.Core.Ooxml;
using MarkPortO.Core.Pdf;

namespace MarkPortO.Core.Pipeline;

/// <summary>
/// Puts the drawings of a docx that are cut out (FR-136) on their pages. A drawing is on one of the pages of its paragraph
/// (<see cref="Step1Worker.ShapePages"/>):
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
internal sealed partial class DocxCropPlacer(DocumentRecord document, PictureCollector pictures, DocxContent content,
    IReadOnlyList<int> effective, UglyToad.PdfPig.PdfDocument? pdf, int pageCount)
{
    private readonly Dictionary<int, (double Width, double Height, IReadOnlyList<DrawnBox> Drawn, PdfTextPlace Text)?> _pages = [];

    // The places of the drawings found on a page: another drawing is not looked for there.
    private readonly Dictionary<int, List<ShapeArea>> _taken = [];

    // The drawings of paragraphs (not of cells) that were found, in the order of the document.
    private readonly List<(DocxCrop Crop, ShapeArea Area)> _cutOut = [];

    // The paragraph of each cut-out inline picture, by its mark.
    private readonly Dictionary<string, DocxShapes?> _inlineHosts = [];

    // By reference: the same picture twice in a paragraph is two equal records.
    private readonly Dictionary<DocxCrop, ShapeArea?> _imagePlaces = new(ReferenceEqualityComparer.Instance);

    // The pictures whose place only their order tells.
    private readonly HashSet<DocxCrop> _placedInOrder = new(ReferenceEqualityComparer.Instance);

    // Where the drawings of a crop that a picture of it places begin, without room (parts of the page).
    private readonly Dictionary<DocxCrop, (double Left, double Top)> _pictureOrigins = new(ReferenceEqualityComparer.Instance);

    // Where a paragraph begins that an inline picture places.
    private readonly Dictionary<DocxShapes, (int Page, double Top)> _inlineAnchors = [];

    public static void Run(DocumentRecord document, PictureCollector? collected, DocxContent content, IReadOnlyList<int> effective,
        string pdfPath, int pageCount)
    {
        // Without shapes, the PDF tells the pages of the pictures, and which of them are laid over each other.
        if (collected is not { CutShapes: true } pictures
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
            new DocxCropPlacer(document, pictures, content, effective, pdf, pageCount).Run();
        }
        finally
        {
            pdf?.Dispose();
        }
    }

    private void Run()
    {
        foreach (var shapes in content.Shapes)
        {
            PlaceParagraph(shapes);
        }

        if (pictures.GroupShapes)
        {
            CutOutPicturesLaidOver();
        }
    }

    private void PlaceParagraph(DocxShapes shapes)
    {
        var (host, last) = Step1Worker.ShapePages(content, effective, pageCount, shapes);
        var candidates = Enumerable.Range(host, last - host + 1).ToArray();

        // Inline pictures first: an inline image in a textless paragraph fixes where that paragraph was laid out.
        // Without it, the previous page's table can look like the wide overlay rectangles, and a picture anchored
        // in the paragraph that is repeated on the page before cannot be told apart.
        foreach (var picture in (shapes.Pictures ?? []).Where(p => p.IsInlinePicture))
        {
            _imagePlaces[picture] = FindPicture(picture, candidates) ?? FindBetweenTexts(shapes, picture, candidates);
        }

        foreach (var picture in (shapes.Pictures ?? []).Where(p => p.IsInlinePicture && _imagePlaces[p] is null))
        {
            if (shapes.Row is null && FindInOrder(picture) is { } inOrder)
            {
                _imagePlaces[picture] = inOrder;
                _placedInOrder.Add(picture);
            }
        }

        var inline = (shapes.Pictures ?? []).Where(p => p.IsInlinePicture)
            .Select(p => _imagePlaces[p]).OfType<ShapeArea>().ToList();
        if (!shapes.HostHasText && inline.Count == 1 && PageOf(inline[0].Page!.Value) is { } imagePage)
        {
            var area = inline[0];
            _inlineAnchors[shapes] = (area.Page!.Value, area.Top + ShapeAreas.SheetRoomPoints / imagePage.Height);
            candidates = [area.Page.Value];
        }

        // Letters on the line of a picture are at its bottom: the paragraph begins where the picture does.
        if (shapes.HostHasText && inline.Count == 1 && inline[0].Page == host && PageOf(host) is { } hostPage
            && inline[0].Top + ShapeAreas.SheetRoomPoints / hostPage.Height is var pictureTop
            && AnchorTop(shapes, hostPage.Text) is { } textTop && pictureTop < textTop)
        {
            _inlineAnchors[shapes] = (host, pictureTop);
        }

        foreach (var picture in (shapes.Pictures ?? []).Where(p => !p.IsInlinePicture))
        {
            _imagePlaces[picture] = FindPicture(picture, candidates);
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
                _cutOut.Add((crop, area));
            }
            else
            {
                inCell.Add((crop, area));
            }

            if (crop.Block is not null)
            {
                crop.Block.PageIndex = area.Page; // the picture is in the Markdown of the page it is on
            }

            DocumentLog.Write(document, $"page {area.Page}: a drawing is cut out at {Step1Worker.Describe(area)}");
        }

        JoinInCell(shapes, inCell);
        if (shapes.CropsCoverAll && found > 0 && found == shapes.Crops!.Count && shapes.HostBlockIndex >= 0 && shapes.Row is null)
        {
            content.Blocks[shapes.HostBlockIndex].Block.HasDrawing = false; // the drawing is a picture of its own now
        }
    }

    private void CutOutPicturesLaidOver()
    {
        // Ordinary pictures retain their original Markdown unless the PDF identifies a single
        // placement overlapping a cut-out or another picture placed that way (a screenshot with a
        // dialog laid over it). This also handles inline pictures and separate anchors.
        var placed = _imagePlaces.Where(p => p.Key.Block is not null && p.Value is not null)
            .Select(p => (Picture: p.Key, Area: p.Value!)).ToList();
        foreach (var shapes in content.Shapes)
        {
            // A paragraph of pictures only has no text that tells its page: it is where the PDF shows its first picture.
            if (!shapes.HostHasText && shapes.Row is null
                && (shapes.Pictures ?? []).FirstOrDefault(p => p.IsInlinePicture) is { Block: { } own } first
                && _imagePlaces.GetValueOrDefault(first) is { } ownArea)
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
                    && (inOrder ? PageOf(a.Page ?? 1) is { } on && ShapeOverlap.WithoutRoom(a, b, on.Width, on.Height, ShapeOverlap.TouchPoints) : ShapeOverlap.WithRoom(a, b));
                var isInOrder = _placedInOrder.Contains(picture);
                if (_imagePlaces.GetValueOrDefault(picture) is not { } imageArea
                    || (!_cutOut.Any(c => AreOver(c.Area, imageArea, isInOrder || _placedInOrder.Contains(c.Crop)))
                        && !placed.Any(p => !ReferenceEquals(p.Picture, picture)
                            && AreOver(p.Area, imageArea, isInOrder || _placedInOrder.Contains(p.Picture)))))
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
                    _placedInOrder.Add(cutPicture);
                }

                _cutOut.Add((cutPicture, imageArea));
                _inlineHosts[mark] = picture.IsInlinePicture ? shapes : null;
            }
        }

        JoinNear();
    }

    private (double Width, double Height, IReadOnlyList<DrawnBox> Drawn, PdfTextPlace Text)? PageOf(int number)
    {
        if (pdf is null || number < 1 || number > pageCount)
        {
            return null;
        }

        if (!_pages.TryGetValue(number, out var read))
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

            _pages[number] = read;
        }

        return read;
    }

    private List<ShapeArea> Taken(int number) => _taken.TryGetValue(number, out var list) ? list : _taken[number] = [];
}
