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

using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using MarkPortO.Core.Ooxml;
using MarkPortO.Core.Tests.Fixtures;
using Wp = DocumentFormat.OpenXml.Drawing.Wordprocessing;

namespace MarkPortO.Core.Tests.Ooxml;

/// <summary>
/// A picture with a shadow: Word writes the shadow to the PDF as a picture of its own, a little larger than the picture. The picture
/// is looked for in the PDF by its own size, without the room of its effects, or the two are not told apart and a shape laid over the
/// picture is cut out alone, beside the picture.
/// </summary>
public class DocxPictureEffectTests
{
    private const double PageWidthEmu = 11906 * 635.0;
    private const double PageHeightEmu = 16838 * 635.0;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APictureWithAShadow_IsLookedForWithoutIt(bool inline)
    {
        using var dir = new TempDir();
        var path = dir.Combine("shadow.docx");
        DocxFactory.CreateWithShapes(path, [new DocPage(["text"], [DocShape.InParagraph("picture", 0.6, 0.3, 0, 10)])]);
        long cx, cy;
        using (var document = WordprocessingDocument.Open(path, isEditable: true))
        {
            var drawing = document.MainDocumentPart!.Document!.Body!.Descendants<Drawing>().Single();
            var anchor = drawing.GetFirstChild<Wp.Anchor>()!;
            cx = anchor.GetFirstChild<Wp.Extent>()!.Cx!.Value;
            cy = anchor.GetFirstChild<Wp.Extent>()!.Cy!.Value;
            var effect = anchor.GetFirstChild<Wp.EffectExtent>()!;
            effect.RightEdge = 76200; // a shadow 6 points to the right and down
            effect.BottomEdge = 76200;
            if (inline)
            {
                var line = new Wp.Inline();
                foreach (var child in anchor.ChildElements.Where(e => e.LocalName is "extent" or "effectExtent" or "docPr"
                    or "cNvGraphicFramePr" or "graphic"))
                {
                    line.AppendChild(child.CloneNode(true));
                }

                drawing.RemoveAllChildren();
                drawing.AppendChild(line);
            }

            document.MainDocumentPart.Document.Save();
        }

        var content = DocxReader.ReadContent(path, pictures: new PictureCollector(cutShapes: true, groupShapes: true));

        var picture = Assert.Single(Assert.Single(content.Shapes).Pictures!);
        Assert.Equal(cx / PageWidthEmu, picture.Width, 6);
        Assert.Equal(cy / PageHeightEmu, picture.Height, 6);
    }
}
