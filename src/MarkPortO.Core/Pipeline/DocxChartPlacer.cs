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
using MarkPortO.Core.Ooxml;
using MarkPortO.Core.Pdf;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace MarkPortO.Core.Pipeline;

/// <summary>
/// Finds the charts of a docx on the pages of its PDF (FR-136). The PDF has a chart as a frame (its background, its border, or the
/// area that it is drawn in) of exactly the size that the document says. A chart is cut out only when one frame is sure to be it:
/// the only one of its size on the pages it can be on, or the one at its place in the order of the charts of that size. The values of
/// a chart that is not cut out are still written.
/// </summary>
internal static class DocxChartPlacer
{
    /// <summary>How much a frame may differ from the size of the chart, in points.</summary>
    private const double SameSize = 1;

    public static void Run(DocumentRecord document, PictureCollector? pictures, DocxContent content, IReadOnlyList<int> effective,
        string pdfPath, int pageCount)
    {
        if (pictures is not { CutShapes: true } || content.Charts.Count == 0)
        {
            return;
        }

        PdfDocument? pdf = null;
        try
        {
            pdf = PdfDocument.Open(pdfPath);
            Place(document, pictures, content, effective, pdf, pageCount);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            DocumentLog.Write(document, $"the charts could not be looked for in the PDF ({ex.GetType().Name}); they are not cut out");
        }
        finally
        {
            pdf?.Dispose();
        }
    }

    private sealed record Frame(int Page, double PageWidth, double PageHeight, DrawnBox Box);

    private static void Place(DocumentRecord document, PictureCollector pictures, DocxContent content, IReadOnlyList<int> effective,
        PdfDocument pdf, int pageCount)
    {
        var all = content.Charts
            .Select(c => (Chart: c, Pages: Step1Worker.ShapePages(content, effective, pageCount, c.Host, wholeRow: true)))
            .ToList();
        var frames = new Dictionary<int, (double Width, double Height, List<DrawnBox> Boxes, IReadOnlyList<DrawnBox> Drawn)?>();
        foreach (var size in all.GroupBy(c => (Math.Round(c.Chart.WidthPoints), Math.Round(c.Chart.HeightPoints))))
        {
            var sample = size.First().Chart;

            // Charts of nearly one size are told apart together: a frame can be of either.
            var alike = all.Where(c => Math.Abs(c.Chart.WidthPoints - sample.WidthPoints) <= 2 * SameSize
                && Math.Abs(c.Chart.HeightPoints - sample.HeightPoints) <= 2 * SameSize).ToList();
            foreach (var group in Clusters(alike))
            {
                var found = new List<Frame>();
                for (var page = group.Min(c => c.Pages.First); page <= group.Max(c => c.Pages.Last); page++)
                {
                    if (PageFrames(page) is { } on)
                    {
                        found.AddRange(on.Boxes.Where(b => alike.Any(c => IsOfSize(b, c.Chart)))
                            .Select(b => new Frame(page, on.Width, on.Height, b)));
                    }
                }

                var matches = Match(group, found);
                for (var i = 0; i < group.Count; i++)
                {
                    if (matches[i] is { } frame)
                    {
                        Cut(group[i].Chart, frame);
                    }
                }
            }
        }

        foreach (var (chart, pages) in all.Where(c => pictures.Pictures[PictureCollector.NumberOf(c.Chart.Mark)].Area is null))
        {
            DocumentLog.Write(document, $"page {pages.First}: a chart is not found for sure in the PDF; only its values are written");
        }

        (double Width, double Height, List<DrawnBox> Boxes, IReadOnlyList<DrawnBox> Drawn)? PageFrames(int number)
        {
            if (!frames.TryGetValue(number, out var read))
            {
                try
                {
                    var page = pdf.GetPage(number);
                    read = (page.Width, page.Height, Boxes(page), PdfShapeSnap.Drawn(page));
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                {
                    read = null;
                    DocumentLog.Write(document, $"page {number}: the charts could not be read from the PDF ({ex.GetType().Name})");
                }

                frames[number] = read;
            }

            return read;
        }

        void Cut(DocxChart chart, Frame frame)
        {
            var box = WithBoxesOverEdge(frame.Box, frames[frame.Page]!.Value.Drawn);
            var area = ShapeAreas.Of(box.Left, box.Top, box.Right - box.Left, box.Bottom - box.Top,
                0, 1, frame.PageWidth, frame.PageHeight, frame.Page);
            if (area is null)
            {
                return;
            }

            pictures.SetArea(chart.Mark, area);
            chart.Picture.PageIndex = frame.Page;
            chart.Values.PageIndex = frame.Page;
            DocumentLog.Write(document, $"page {frame.Page}: a chart is cut out at {Step1Worker.Describe(area)}");
        }
    }

    /// <summary>The largest height of a box over the edge of a chart that is taken into its picture, in points.</summary>
    private const double MaxBoxOverEdge = 60;

    // A box laid over the top or the bottom edge of the chart (a text box with its title) is not cut through. What only touches the
    // edge (a row of a table) is another thing.
    private static DrawnBox WithBoxesOverEdge(DrawnBox chart, IReadOnlyList<DrawnBox> drawn)
    {
        const double over = 4;
        var boxes = drawn.Where(b => b.Bottom - b.Top <= MaxBoxOverEdge && b.Right - b.Left >= over
            && b.Right - b.Left <= 2 * (chart.Right - chart.Left)
            && b.Left < chart.Right && b.Right > chart.Left).ToList();
        var top = boxes.Where(b => b.Top < chart.Top && b.Bottom > chart.Top + over).Select(b => b.Top).Append(chart.Top).Min();
        var bottom = boxes.Where(b => b.Bottom > chart.Bottom && b.Top < chart.Bottom - over).Select(b => b.Bottom)
            .Append(chart.Bottom).Max();
        return new DrawnBox(chart.Left, top, chart.Right, bottom);
    }

    // The charts whose pages meet, directly or through one another, in the order of the document.
    private static List<List<(DocxChart Chart, (int First, int Last) Pages)>> Clusters(
        List<(DocxChart Chart, (int First, int Last) Pages)> charts)
    {
        var result = new List<List<(DocxChart Chart, (int First, int Last) Pages)>>();
        var last = -1;
        foreach (var chart in charts.OrderBy(c => c.Pages.First))
        {
            if (result.Count == 0 || chart.Pages.First > last)
            {
                result.Add([]);
            }

            result[^1].Add(chart);
            last = Math.Max(last, chart.Pages.Last);
        }

        return [.. result.Select(c => c.OrderBy(x => charts.IndexOf(x)).ToList())];
    }

    // The frame of each chart of a cluster; null when it is not sure.
    private static Frame?[] Match(List<(DocxChart Chart, (int First, int Last) Pages)> charts, List<Frame> frames)
    {
        var result = new Frame?[charts.Count];
        bool Can(int chart, Frame frame) => frame.Page >= charts[chart].Pages.First && frame.Page <= charts[chart].Pages.Last
            && IsOfSize(frame.Box, charts[chart].Chart);

        // As many frames as charts, each chart in the line: they are drawn in the order of the document.
        if (frames.Count == charts.Count && (charts.Count == 1 || charts.All(c => c.Chart.Inline)))
        {
            var ordered = frames.OrderBy(f => f.Page).ThenBy(f => f, Comparer<Frame>.Create(InReadingOrder)).ToList();

            // Charts that are neither in a row nor one below the other can be in columns, in another order. A chart of the same
            // paragraph, in a row with the one and above or below the other, tells that they are not.
            bool InRowOf(int i, int j) => Enumerable.Range(0, ordered.Count).Any(k => k != i
                && charts[k].Chart.Host.HostBlockIndex == charts[i].Chart.Host.HostBlockIndex && charts[k].Chart.Host.Row is null
                && ordered[k].Page == ordered[i].Page && IsRow(ordered[k], ordered[i]) && IsBelow(ordered[k], ordered[j]));
            var isOrder = Enumerable.Range(0, ordered.Count).All(i => Enumerable.Range(0, i).All(j =>
                ordered[i].Page != ordered[j].Page || IsRow(ordered[i], ordered[j]) || IsBelow(ordered[i], ordered[j])
                || InRowOf(i, j) || InRowOf(j, i)));
            if (isOrder && Enumerable.Range(0, charts.Count).All(i => Can(i, ordered[i])))
            {
                return [.. ordered];
            }
        }

        // Otherwise only a chart and a frame that nothing else can be.
        for (var i = 0; i < charts.Count; i++)
        {
            var own = frames.Where(f => Can(i, f)).ToList();
            if (own.Count == 1 && Enumerable.Range(0, charts.Count).Count(j => Can(j, own[0])) == 1)
            {
                result[i] = own[0];
            }
        }

        return result;
    }

    private static bool IsRow(Frame a, Frame b) => Math.Abs(a.Box.Top - b.Box.Top) < (a.Box.Bottom - a.Box.Top) / 2;

    private static bool IsBelow(Frame a, Frame b) =>
        Math.Min(a.Box.Right, b.Box.Right) > Math.Max(a.Box.Left, b.Box.Left);

    private static int InReadingOrder(Frame a, Frame b) =>
        IsRow(a, b) ? a.Box.Left.CompareTo(b.Box.Left) : a.Box.Top.CompareTo(b.Box.Top);

    private static bool IsOfSize(DrawnBox box, DocxChart chart) =>
        Math.Abs(box.Right - box.Left - chart.WidthPoints) <= SameSize && Math.Abs(box.Bottom - box.Top - chart.HeightPoints) <= SameSize;

    // The frames of a page: what is drawn, and the areas that drawing is limited to (a chart without a background and a border has
    // only those). A frame that is drawn several times is one.
    private static List<DrawnBox> Boxes(Page page)
    {
        var boxes = PdfShapeSnap.Drawn(page).Concat(page.Paths.Where(p => p.IsClipping).Select(p => p.GetBoundingRectangle())
            .Where(r => r is not null).Select(r => new DrawnBox(r!.Value.Left, page.Height - r.Value.Top, r.Value.Right,
                page.Height - r.Value.Bottom)));
        var result = new List<DrawnBox>();
        foreach (var box in boxes)
        {
            if (box.Right - box.Left >= PictureCollector.MinShapeSidePoints / 2 && !result.Any(b
                => Math.Abs(b.Left - box.Left) <= 2 * SameSize && Math.Abs(b.Top - box.Top) <= 2 * SameSize
                    && Math.Abs(b.Right - box.Right) <= 2 * SameSize && Math.Abs(b.Bottom - box.Bottom) <= 2 * SameSize))
            {
                result.Add(box);
            }
        }

        return result;
    }
}
