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

/// <summary>Finds where the pictures and the drawings are on the pages of the PDF.</summary>
internal sealed partial class DocxCropPlacer
{
    private ShapeArea? FindPicture(DocxCrop picture, int[] pages)
    {
        if ((ChoosePicture(pages, picture.Width, picture.Height, _ => picture.Left,
                picture.FollowsParagraph ? null : picture.Top) ?? ChooseAmongLaidOver(picture, pages)) is not { } match
            || PageOf(match.Page) is not { } on)
        {
            return null;
        }

        return ShapeAreas.Of(match.Box.Left, match.Box.Top, match.Box.Right - match.Box.Left, match.Box.Bottom - match.Box.Top,
            0, ShapeAreas.SheetRoomPoints, on.Width, on.Height, match.Page);
    }

    /// <summary>The part of the smaller of two pictures of the same size that they must share to be laid over each other.</summary>
    private const double MinLaidOverShare = 0.5;

    // Pictures of the same size laid over each other (the same screenshot pasted twice, a little off): which is which does not matter,
    // as they are cut out as one. Each takes the one nearest to its place across that another picture has not taken.
    private (int Page, DrawnBox Box)? ChooseAmongLaidOver(DocxCrop picture, int[] numbers)
    {
        if (pdf is null)
        {
            return null;
        }

        var found = numbers.SelectMany(n => PageOf(n) is { } page
            ? SafeBoxes(() => PdfShapeSnap.PictureBoxes(pdf.GetPage(n), picture.Width, picture.Height, picture.Left,
                picture.FollowsParagraph ? null : picture.Top, exact: true)).Select(box => (Page: n, Box: box))
            : []).ToList();
        if (found.Count < 2 || found.Select(f => f.Page).Distinct().Count() > 1
            || !found.All(a => found.All(b => Shared(a.Box, b.Box) >= MinLaidOverShare)))
        {
            return null;
        }

        var page = found[0].Page;
        var taken = _imagePlaces.Values.OfType<ShapeArea>().Where(a => a.Page == page).ToList();
        var width = PageOf(page)!.Value.Width;
        var free = found.Where(f => !taken.Any(t => SameBox(t, f.Box, PageOf(page)!.Value))).ToList();
        return (free.Count > 0 ? free : found)
            .OrderBy(f => picture.Left is { } left ? Math.Abs(f.Box.Left - left * width) : 0).First();
    }

    // The part of the first box that the second covers.
    private static double Shared(DrawnBox a, DrawnBox b)
    {
        var across = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        var down = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
        var area = (a.Right - a.Left) * (a.Bottom - a.Top);
        return across <= 0 || down <= 0 || area <= 0 ? 0 : across * down / area;
    }

    // A place found before is this box (as FindPicture makes a place of a box).
    private static bool SameBox(ShapeArea area, DrawnBox box, (double Width, double Height, IReadOnlyList<DrawnBox> Drawn, PdfTextPlace Text) on) =>
        ShapeAreas.Of(box.Left, box.Top, box.Right - box.Left, box.Bottom - box.Top, 0, ShapeAreas.SheetRoomPoints, on.Width, on.Height,
            area.Page) is { } made
        && Math.Abs(made.Left - area.Left) < 1e-9 && Math.Abs(made.Top - area.Top) < 1e-9;

    // Pictures of the same size, one below the other: the one between the texts around its paragraph.
    private ShapeArea? FindBetweenTexts(DocxShapes shapes, DocxCrop picture, int[] numbers)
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

    // Pictures of one size that nothing else tells apart: as many inline pictures in the document as pictures in the PDF, in the
    // same order, one below the other or in a row. Null when they are not so many, or stand in another way (columns).
    private ShapeArea? FindInOrder(DocxCrop picture)
    {
        if (pdf is null)
        {
            return null;
        }

        const double SameSize = 2 * PdfShapeSnap.ExactSizePoints;
        var all = content.Shapes.Where(x => x.Row is null).SelectMany(x => (x.Pictures ?? []).Where(p => p.IsInlinePicture)
            .Select(p => (Crop: p, Pages: Step1Worker.ShapePages(content, effective, pageCount, x), x.RightToLeft))).ToList();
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
            var (hostPage, lastPage) = Step1Worker.ShapePages(content, effective, pageCount, shapes);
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
                || _imagePlaces.GetValueOrDefault(same[i].Crop) is { } known && known != AreaOf(boxes[i]))
            {
                return null;
            }
        }

        return AreaOf(boxes[same.FindIndex(x => ReferenceEquals(x.Crop, picture))]);
    }

    private ShapeArea? Place(DocxShapes shapes, DocxCrop crop, int host, int[] candidates)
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
                ? (_inlineAnchors.TryGetValue(shapes, out var inlineAnchor) && inlineAnchor.Page == number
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

    // A picture of the crop that the PDF shows in one place only tells where the whole crop is: the document says where its
    // drawings are from one another. Nothing around them is _taken in (a table just below). Null when there is no such picture,
    // when two of them do not agree, or when a drawing is not where it should be (Word moves one that would leave the page).
    private ShapeArea? PlaceByPicture(DocxCrop crop, int[] candidates)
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

        _pictureOrigins[crop] = (found.Left / on.Width, found.Top / on.Height);
        return AreaOf(0, 0, members.Max(m => m.Left + m.Width), members.Max(m => m.Top + m.Height));
    }

    // leftOf: the place across, from the width of the page in points.
    private (int Page, DrawnBox Box)? ChoosePicture(int[] numbers, double width, double height, Func<double, double?> leftOf, double? top) =>
        PdfShapeSnap.ChoosePicture(numbers, (number, exact) => pdf is not null && PageOf(number) is { } page
            ? SafeBoxes(() => PdfShapeSnap.PictureBoxes(pdf.GetPage(number), width, height, leftOf(page.Width), top, exact))
            : []);

    private double? AnchorTop(DocxShapes shapes, PdfTextPlace text) =>
        shapes.AnchorText is { } own ? text.TopOf(own)
        : shapes.HostBlockIndex >= 0 && content.Blocks[shapes.HostBlockIndex].SearchText is { Length: > 0 } before
            ? text.BottomOfEnd(before)
        : null;

    private static bool Safe(Func<bool> check)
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

    private static IReadOnlyList<DrawnBox> SafeBoxes(Func<IReadOnlyList<DrawnBox>> find)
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

    private static ShapeArea? SafeArea(Func<ShapeArea?> find)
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
