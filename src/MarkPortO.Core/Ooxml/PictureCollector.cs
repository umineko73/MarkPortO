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
using System.Security.Cryptography;
using DocumentFormat.OpenXml.Packaging;

namespace MarkPortO.Core.Ooxml;

/// <summary>A picture taken out of a document (FR-133): its bytes and the extension of its file (<c>.png</c>).</summary>
/// <param name="Hash">The SHA-256 of the picture as the document has it (before it is turned into a PNG, FR-134): the same picture is one
/// file.</param>
/// <param name="ConvertedFrom">The content type that it was turned into a PNG from; null when it is saved as it is.</param>
public sealed record CollectedPicture(byte[] Data, string Extension, string Hash, string? ConvertedFrom = null)
{
    /// <summary>
    /// For a drawn shape (FR-136): where it is on the image of its page, cut out when the file is written. Null for a picture that has its
    /// own file.
    /// It is set later for a shape of a sheet, whose place on the page is known once the pages are (null then: it is not cut out).
    /// </summary>
    public ShapeArea? Area { get; set; }

    /// <summary>The picture is a drawn shape, cut out of the image of its page (FR-136).</summary>
    public bool IsShape { get; init; }

    /// <summary>
    /// For a drawn shape: the Markdown written in the place of its mark when it is not cut out (its place is not known, the page has no
    /// image): the
    /// pictures that are in it, with their own marks. Null: nothing is written.
    /// </summary>
    public string? Fallback { get; set; }
}

/// <summary>Where a drawn shape is on the image of a page, in fractions of the page (0 to 1, from the top left) (FR-136).</summary>
/// <param name="Page">The page (1-based) whose image it is cut out of; null for the page of the block that has its mark.</param>
public sealed record ShapeArea(double Left, double Top, double Width, double Height, int? Page = null);

/// <summary>
/// Collects the pictures of a docx, pptx or xlsx while it is read (FR-133 to FR-135). The page of a picture is not known yet (a docx is put
/// on its pages later),
/// so a picture is written in the Markdown as <c>![text](mark)</c>, and the mark is replaced by the name of its file once the pages are
/// known
/// (<see cref="Pipeline.PictureFiles"/>).
/// </summary>
/// <param name="dpi">The resolution at which a metafile (EMF, WMF) is drawn into a PNG (FR-134): the DPI of the page images.</param>
/// <param name="savePictures">The pictures are saved (FR-133).</param>
/// <param name="cutShapes">The drawn shapes are cut out of the page images (FR-136).</param>
/// <param name="groupShapes">Shapes and pictures that belong together are cut out as one picture; off, each shape is cut out alone.</param>
/// <param name="groupGapPoints">How near shapes and pictures of a slide are, in points, to be cut out together
/// (<see cref="GroupGapPoints"/>).</param>
/// <param name="chartPictures">A chart is cut out as a picture, before its values (Word); off, only its values are written.</param>
public sealed class PictureCollector(int dpi = 150, bool savePictures = true, bool cutShapes = false,
    bool groupShapes = true, double groupGapPoints = PictureCollector.DefaultGroupGapPoints, bool chartPictures = true)
{
    /// <summary>The default of <see cref="GroupGapPoints"/>: a third of an inch.</summary>
    public const double DefaultGroupGapPoints = 24;

    /// <summary>The largest <see cref="GroupGapPoints"/> that is taken; a larger value (or one that is not a number, or below 0) is the
    /// default.</summary>
    public const double MaxGroupGapPoints = 720;

    /// <summary>
    /// Drawn shapes and pictures of a slide whose heights are this near one another, in points, are cut out as one picture, however far
    /// apart they are across
    /// (pptx, with <see cref="GroupShapes"/>).
    /// </summary>
    public double GroupGapPoints { get; } = groupGapPoints is >= 0 and <= MaxGroupGapPoints ? groupGapPoints : DefaultGroupGapPoints;

    /// <summary>The smallest width and height of a drawn shape that is cut out, in points (half an inch): a small arrow or line is not
    /// (FR-136).</summary>
    public const double MinShapeSidePoints = 36;

    /// <summary>The pictures are saved (FR-133).</summary>
    public bool SavePictures { get; } = savePictures;

    /// <summary>The drawn shapes are cut out of the page images (FR-136).</summary>
    public bool CutShapes { get; } = cutShapes;

    /// <summary>Shapes and pictures that belong together are cut out as one picture.</summary>
    public bool GroupShapes { get; } = groupShapes;

    /// <summary>A chart is cut out as a picture, before its values (with <see cref="CutShapes"/>).</summary>
    public bool ChartPictures { get; } = chartPictures;

    /// <summary>The mark of a drawn shape that is cut out of the page image (FR-136); <paramref name="area"/> can be set later (a shape of
    /// a sheet).</summary>
    public string AddShape(ShapeArea? area)
    {
        _pictures.Add(new CollectedPicture([], ".png", "shape:" + _pictures.Count.ToString(CultureInfo.InvariantCulture)) { Area = area,
            IsShape = true });
        return Mark(_pictures.Count - 1);
    }

    /// <summary>Sets the place of a drawn shape (<see cref="AddShape"/>) once its page is known; null: it is not cut out.</summary>
    public void SetArea(string mark, ShapeArea? area) => _pictures[NumberOf(mark)].Area = area;

    /// <summary>What is written in the place of a drawn shape (<see cref="AddShape"/>) when it is not cut out
    /// (<see cref="CollectedPicture.Fallback"/>).</summary>
    public void SetFallback(string mark, string? fallback)
        => _pictures[NumberOf(mark)].Fallback = string.IsNullOrEmpty(fallback) ? null : fallback;

    /// <summary>The number in a mark (<see cref="AddShape"/>), to set the place of the shape later.</summary>
    public static int NumberOf(string mark) => int.Parse(mark.AsSpan(1, mark.Length - 2), CultureInfo.InvariantCulture);

    /// <summary>The characters around the number of a picture in its mark: private, so that no text of a document has them.</summary>
    public const char MarkStart = '';

    public const char MarkEnd = '';

    private static readonly Dictionary<string, string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/png"] = ".png",
        ["image/jpeg"] = ".jpg",
        ["image/jpg"] = ".jpg",
        ["image/gif"] = ".gif",
    };

    private readonly List<CollectedPicture> _pictures = [];

    // The same picture (in two parts of a document, or twice in one) is collected and turned into a PNG once.
    private readonly Dictionary<string, int> _byHash = new(StringComparer.Ordinal);

    private static string Mark(int number) => MarkStart + number.ToString(CultureInfo.InvariantCulture) + MarkEnd;

    /// <summary>The pictures, by the number in their mark.</summary>
    public IReadOnlyList<CollectedPicture> Pictures => _pictures;

    /// <summary>The pictures that are not saved, and why, for the log of the document.</summary>
    public List<string> Skipped { get; } = [];

    /// <summary>
    /// The mark of the picture in <paramref name="relationshipId"/> of <paramref name="owner"/>, or null when it is not saved (a link only,
    /// a format
    /// that is not shown by a browser, such as EMF); <paramref name="name"/> names it in the log.
    /// </summary>
    public string? Add(OpenXmlPart owner, string? relationshipId, string? name)
    {
        if (!SavePictures)
        {
            return null;
        }

        var what = string.IsNullOrWhiteSpace(name) ? "a picture" : $"the picture '{name.Trim()}'";
        if (string.IsNullOrEmpty(relationshipId))
        {
            Skipped.Add($"{what} is not saved: it is only a link to a file outside the document");
            return null;
        }

        if (owner.Parts.Where(p => p.RelationshipId == relationshipId).Select(p => p.OpenXmlPart).FirstOrDefault() is not ImagePart image)
        {
            Skipped.Add($"{what} is not saved: its file is not in the document");
            return null;
        }

        var saved = Extensions.TryGetValue(image.ContentType, out var extension);
        if (!saved && !PictureConverter.CanConvert(image.ContentType))
        {
            Skipped.Add(
                $"{what} is not saved: {image.ContentType}"
                + $" is not a format that is saved (PNG, JPEG, GIF) or turned into a PNG (EMF, WMF, BMP, TIFF)");
            return null;
        }

        byte[] data;
        using (var stream = image.GetStream(FileMode.Open, FileAccess.Read))
        using (var copy = new MemoryStream())
        {
            stream.CopyTo(copy);
            data = copy.ToArray();
        }

        var hash = System.Convert.ToHexString(SHA256.HashData(data));
        if (_byHash.TryGetValue(hash, out var known))
        {
            return Mark(known);
        }

        CollectedPicture picture;
        if (saved)
        {
            picture = new CollectedPicture(data, extension!, hash);
        }
        else
        {
            try
            {
                picture = new CollectedPicture(PictureConverter.ToPng(data, image.ContentType, dpi), ".png", hash, image.ContentType);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // GDI+ says "out of memory" (or ArgumentException) for a file that it cannot read.
                Skipped.Add(
                    $"{what} is not saved: the {image.ContentType} could not be turned into a PNG ({ex.GetType().Name}: {ex.Message})");
                return null;
            }
        }

        _pictures.Add(picture);
        _byHash[hash] = _pictures.Count - 1;
        return Mark(_pictures.Count - 1);
    }

    /// <summary>The resolution of the page images, in dots per inch (the size of a shape that is cut out of one).</summary>
    public int Dpi => dpi;

    /// <summary>The width in CSS pixels (96 to the inch) of something <paramref name="emu"/> wide (914400 to the inch); null when it is not
    /// known.</summary>
    public static int? PixelsOfEmu(double? emu) => emu is > 0 ? Math.Max(1, (int)Math.Round(emu.Value / 9525.0)) : null;

    /// <summary>
    /// A picture in Markdown: <c>![text](mark)</c>, or, without a mark, <c>![text]</c> (nothing without a text, FR-071).
    /// <paramref name="widthPixels"/>
    /// is the width of the picture in the document: it goes into the mark (<c>mark;width</c>), and the picture is then written as an
    /// <c>&lt;img&gt;</c> with that width (FR-148).
    /// </summary>
    public static string Markdown(string? description, string? mark, int? widthPixels = null)
    {
        var text = (description ?? string.Empty).Trim()
            .Replace("]", "\\]", StringComparison.Ordinal)
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal);
        if (mark is not null && widthPixels is > 0)
        {
            mark = mark[..^1] + ";" + widthPixels.Value.ToString(CultureInfo.InvariantCulture) + MarkEnd;
        }

        return mark is null ? (text.Length == 0 ? string.Empty : "![" + text + "]") : "![" + text + "](" + mark + ")";
    }
}
