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

using MarkPortO.Core.Ooxml;
using MarkPortO.Core.Pdf;

namespace MarkPortO.Core.Pipeline;

/// <summary>Whether two places on a page, each with the room of a cut-out around it, meet.</summary>
internal static class ShapeOverlap
{
    /// <summary>Pictures that overlap by no more than this, in points, only touch.</summary>
    public const double TouchPoints = 1;

    public static bool WithRoom(ShapeArea a, ShapeArea b) => Meet(a, b, 0, 0);

    /// <param name="width">The width of the page, in points.</param>
    /// <param name="height">The height of the page, in points.</param>
    /// <param name="morePoints">By how much more than this they must overlap, in points.</param>
    public static bool WithoutRoom(ShapeArea a, ShapeArea b, double width, double height, double morePoints = 0) =>
        Meet(a, b, (2 * ShapeAreas.SheetRoomPoints + morePoints) / width, (2 * ShapeAreas.SheetRoomPoints + morePoints) / height);

    /// <summary>The place around all of them, on the page of the first.</summary>
    public static ShapeArea Around(IReadOnlyList<ShapeArea> areas)
    {
        var left = areas.Min(a => a.Left);
        var top = areas.Min(a => a.Top);
        return new ShapeArea(left, top, areas.Max(a => a.Left + a.Width) - left, areas.Max(a => a.Top + a.Height) - top, areas[0].Page);
    }

    private static bool Meet(ShapeArea a, ShapeArea b, double x, double y) =>
        Math.Min(a.Left + a.Width, b.Left + b.Width) - Math.Max(a.Left, b.Left) > x
        && Math.Min(a.Top + a.Height, b.Top + b.Height) - Math.Max(a.Top, b.Top) > y;
}
