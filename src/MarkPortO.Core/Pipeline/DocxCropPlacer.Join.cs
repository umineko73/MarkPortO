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

/// <summary>Tells what is laid over each other, and makes one picture of it.</summary>
internal sealed partial class DocxCropPlacer
{
    // The drawings of a paragraph of a cell that are over an inline picture of it are one picture with it, in its place.
    // Pictures that no drawing connects stay apart: a crop over several of them is split, each of its drawings with its picture.
    private void JoinInCell(DocxShapes shapes, List<(DocxCrop Crop, ShapeArea Area)> crops)
    {
        var marked = (shapes.Pictures ?? []).Where(p => p.Block is null && p.Mark.Length > 0)
            .Select(p => (Crop: p, Area: _imagePlaces.GetValueOrDefault(p)))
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
                pictures.SetArea(crop.Mark, rest.Count == 0 ? null : ShapeOverlap.Around(rest)); // the drawings over no picture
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

            var around = ShapeOverlap.Around([.. list.Select(x => x.Area)]);
            pictures.SetArea(marked[group].Crop.Mark, around);
            pictures.SetFallback(marked[group].Crop.Mark, fallbacks[group]);
            DocumentLog.Write(document,
                $"page {around.Page}: {list.Count} drawings over each other in a cell are one picture at {Step1Worker.Describe(around)}");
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
    private void JoinNear()
    {
        foreach (var page in _cutOut.GroupBy(c => c.Area.Page))
        {
            var items = page.ToList();
            var (width, height) = PageOf(page.Key ?? 1) is { } read
                ? (read.Width, read.Height) : (210 / 25.4 * 72, 297 / 25.4 * 72);
            bool Meet(ShapeArea a, ShapeArea b) => ShapeOverlap.WithoutRoom(a, b, width, height);

            // First what is laid over each other: a figure. Then the figures that are near each other, unless the text keeps them apart.
            var figures = ShapeGrouping.Groups([.. items.Select(_ => (0.0, 0.0))], 0, alone: _ => true,
                    laidOver: (i, j) => Meet(items[i].Area, items[j].Area))
                .Select(g => g.Select(i => items[i]).ToList()).ToList();
            (double Top, double Bottom) Rows(List<(DocxCrop Crop, ShapeArea Area)> figure) =>
                (figure.Min(x => x.Area.Top) * height, figure.Max(x => x.Area.Top + x.Area.Height) * height);
            var groups = ShapeGrouping.Groups([.. figures.Select(_ => (0.0, 0.0))], 0, alone: _ => true,
                    laidOver: (i, j) => Rows(figures[i]) is var a && Rows(figures[j]) is var b
                        && ShapeGrouping.Together(a.Top, a.Bottom, b.Top, b.Bottom, pictures.GroupGapPoints)
                        && !AreApart(figures[i], figures[j]))
                .Select(g => g.SelectMany(i => figures[i]).ToList());
            foreach (var group in groups.Where(g => g.Count > 1))
            {
                var ordered = group.OrderBy(g => _cutOut.IndexOf(g)).ToList();
                var all = ShapeOverlap.Around([.. ordered.Select(g => g.Area)]);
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
                    $"page {page.Key}: {ordered.Count} drawings near each other are one picture at {Step1Worker.Describe(all)}");
            }
        }
    }

    // Two figures with inline pictures of different paragraphs, that the text keeps apart: their paragraphs have text of their own
    // (the steps of a list), or a text of the body is between them.
    private bool AreApart(IReadOnlyList<(DocxCrop Crop, ShapeArea Area)> a, IReadOnlyList<(DocxCrop Crop, ShapeArea Area)> b)
    {
        var hosts = a.Select(x => _inlineHosts.GetValueOrDefault(x.Crop.Mark)).OfType<DocxShapes>().ToList();
        var others = b.Select(x => _inlineHosts.GetValueOrDefault(x.Crop.Mark)).OfType<DocxShapes>().ToList();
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
    private bool IsOver(DocxCrop crop, ShapeArea area, ShapeArea picture)
    {
        if (area.Page != picture.Page || PageOf(area.Page!.Value) is not { } page)
        {
            return false;
        }

        double roomX = ShapeAreas.SheetRoomPoints / page.Width, roomY = ShapeAreas.SheetRoomPoints / page.Height;
        var (left, top) = OriginOf(crop, area, page.Width, page.Height);
        var right = area.Left + area.Width - (left - area.Left);
        var bottom = area.Top + area.Height - roomY;
        bool Meets(double l, double t, double r, double b) =>
            Math.Min(r, picture.Left + picture.Width - roomX) > Math.Max(l, picture.Left + roomX)
            && Math.Min(b, picture.Top + picture.Height - roomY) > Math.Max(t, picture.Top + roomY);
        return crop.Members is { } members
            ? members.Any(m => Meets(left + m.Left, top + m.Top, left + m.Left + m.Width, top + m.Top + m.Height))
            : Meets(left, top, right, bottom);
    }

    // Two places meet without the room around them.
    private bool Meets(ShapeArea a, ShapeArea b) => a.Page == b.Page && PageOf(a.Page!.Value) is { } page
        && ShapeOverlap.WithoutRoom(a, b, page.Width, page.Height);

    // The places of the drawings of a crop, each with its room; the whole crop when they are not known.
    private IReadOnlyList<ShapeArea> PartsOf(DocxCrop crop, ShapeArea area)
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

        var (left, top) = OriginOf(crop, area, page.Width, page.Height);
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

    // Where the drawings of a crop begin, without room. The place of a crop that follows its paragraph has room across twice (as it was
    // read, and as it was found), but a picture of it that tells where it is says so without room.
    private (double Left, double Top) OriginOf(DocxCrop crop, ShapeArea area, double width, double height) =>
        _pictureOrigins.TryGetValue(crop, out var origin) ? origin
            : (area.Left + (crop.Area is null ? 2 : 1) * ShapeAreas.SheetRoomPoints / width, area.Top + ShapeAreas.SheetRoomPoints / height);
}
