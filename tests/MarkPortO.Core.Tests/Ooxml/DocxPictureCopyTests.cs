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
using MarkPortO.Core.Ooxml;
using MarkPortO.Core.Tests.Fixtures;

namespace MarkPortO.Core.Tests.Ooxml;

/// <summary>The same picture pasted twice, one on the other, is one picture on the page: it is written once.</summary>
public class DocxPictureCopyTests
{
    [Theory]
    [InlineData(1.5, 0.8, false, 1)] // a little off: the page shows one picture
    [InlineData(1.5, 0.8, true, 1)]
    [InlineData(0, 60, false, 2)] // apart: two pictures
    [InlineData(0, 60, true, 2)]
    public void APictureOnACopyOfItself_IsWrittenOnce(double dx, double dy, bool cutShapes, int expected)
    {
        using var dir = new TempDir();
        var path = dir.Combine("copy.docx");
        DocxFactory.CreateWithShapes(path, [new DocPage(["text"],
            [DocShape.InParagraph("picture", 0.6, 0.4, 0, 10), DocShape.InParagraph("picture", 0.6, 0.4, dx, 10 + dy)])]);
        using (var document = WordprocessingDocument.Open(path, isEditable: true))
        {
            var blips = document.MainDocumentPart!.Document!.Body!.Descendants<DocumentFormat.OpenXml.Drawing.Blip>().ToList();
            Assert.Equal(2, blips.Count);
            blips[1].Embed = blips[0].Embed!.Value; // the same picture
            document.MainDocumentPart.Document.Save();
        }

        var content = DocxReader.ReadContent(path, pictures: new PictureCollector(cutShapes: cutShapes, groupShapes: true));

        var markdown = string.Join("\n", content.Blocks.Select(b => b.Block.Markdown));
        Assert.Equal(expected, System.Text.RegularExpressions.Regex.Matches(markdown, @"!\[[^\]]*\]\(").Count);
    }
}
