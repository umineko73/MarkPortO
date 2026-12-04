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
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Ooxml;
using MarkPortO.Core.Pdf;
using MarkPortO.Core.Pipeline;
using MarkPortO.Core.Tests.Fixtures;
using static MarkPortO.Core.Tests.Convert.ConvertTestHelper;

namespace MarkPortO.Core.Tests.Ooxml;

/// <summary>The drawings of a Word paragraph are cut out of the page image (FR-136).</summary>
public class DocxShapeCropTests
{
    private const double PageWidthPoints = 11906 / 20.0;
    private const double PageHeightPoints = 16838 / 20.0;
    private const double MarginPoints = 1134 / 20.0;

    private static string Text(DocxContent content) => string.Join("\n", content.Blocks.Select(b => b.Block.Markdown));

    private static int Marks(string text) => text.Count(c => c == PictureCollector.MarkStart);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PicturePlacement_RequiresAnUnambiguousImageOfTheDisplayedSize(bool repeated)
    {
        using var bitmap = new System.Drawing.Bitmap(40, 30);
        using var bytes = new MemoryStream();
        bitmap.Save(bytes, System.Drawing.Imaging.ImageFormat.Png);
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var page = builder.AddPage(600, 800);
        page.AddPng(bytes.ToArray(), new UglyToad.PdfPig.Core.PdfRectangle(80, 300, 380, 500));
        if (repeated)
        {
            page.AddPng(bytes.ToArray(), new UglyToad.PdfPig.Core.PdfRectangle(80, 50, 380, 250));
        }

        using var pdf = UglyToad.PdfPig.PdfDocument.Open(builder.Build());
        Assert.Equal(repeated, Choose(pdf, [1], 0.5, 0.25) is null);
        Assert.Null(Choose(pdf, [1], 0.2, 0.1));
    }

    private static (int Page, DrawnBox Box)? Choose(UglyToad.PdfPig.PdfDocument pdf, int[] pages, double width, double height) =>
        PdfShapeSnap.ChoosePicture(pages, (n, exact) => PdfShapeSnap.PictureBoxes(pdf.GetPage(n), width, height, null, null, exact));

    // The widths of the pictures of two pages of 600 x 800 points, each 270 high, where a picture of 367 x 270 is looked for.
    [Theory]
    [InlineData(367, 360, 1)] // one is exactly as large, the other nearly
    [InlineData(360, 367, 2)]
    [InlineData(367, 367, 0)] // both are exactly as large
    [InlineData(362, 360, 0)] // both are nearly as large
    [InlineData(362, 200, 1)] // only one is nearly as large
    [InlineData(200, 200, 0)]
    public void APictureOfExactlyTheSize_IsTakenBeforeOneNearlyAsLarge(double first, double second, int expected)
    {
        using var bitmap = new System.Drawing.Bitmap(40, 30);
        using var bytes = new MemoryStream();
        bitmap.Save(bytes, System.Drawing.Imaging.ImageFormat.Png);
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        foreach (var width in new[] { first, second })
        {
            builder.AddPage(600, 800).AddPng(bytes.ToArray(), new UglyToad.PdfPig.Core.PdfRectangle(36, 300, 36 + width, 570));
        }

        using var pdf = UglyToad.PdfPig.PdfDocument.Open(builder.Build());
        Assert.Equal(expected, Choose(pdf, [1, 2], 367 / 600.0, 270 / 800.0)?.Page ?? 0);
    }

    private static void CreatePictureWithOverlay(string path, bool inline, bool overlap)
    {
        DocxFactory.CreateWithShapes(path, [new DocPage(["above", "END"],
            [new DocShape("picture", 0.6, 0.4, XPoints: 80, YPoints: 100),
                new DocShape("rect", 0.4, 0.1, XPoints: 100, YPoints: overlap ? 120 : 600)])]);
        using var document = WordprocessingDocument.Open(path, true);
        var body = document.MainDocumentPart!.Document!.Body!;
        var drawing = body.Descendants<Drawing>().First();
        var run = (Run)drawing.Parent!;
        var paragraph = (Paragraph)run.Parent!;
        run.Remove();
        var imageParagraph = new Paragraph(run);
        paragraph.InsertAfterSelf(imageParagraph);
        if (inline)
        {
            var anchor = drawing.GetFirstChild<DocumentFormat.OpenXml.Drawing.Wordprocessing.Anchor>()!;
            var placement = new DocumentFormat.OpenXml.Drawing.Wordprocessing.Inline();
            foreach (var child in anchor.ChildElements.Where(e => e.LocalName is
                "extent" or "effectExtent" or "docPr" or "cNvGraphicFramePr" or "graphic"))
            {
                placement.AppendChild(child.CloneNode(true));
            }

            drawing.RemoveAllChildren();
            drawing.AppendChild(placement);
        }

        document.MainDocumentPart.Document.Save();
    }

    /// <summary>Two pictures of exactly the size are ambiguous: another that is only nearly as large is not taken instead.</summary>
    [Fact]
    public void RepeatedPicturesOfExactlyTheSize_AreNotTakenForOneNearlyAsLarge()
    {
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var first = builder.AddPage(600, 800);
        AddPicture(first, 80, 100, 300, 200);
        AddPicture(first, 80, 400, 300, 200);
        AddPicture(builder.AddPage(600, 800), 80, 100, 296, 200);
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(builder.Build());
        Assert.Null(Choose(pdf, [1, 2], 0.5, 0.25));
    }

    /// <summary>In a paragraph that runs from the right to the left, the first of two pictures of one size is not known to be the left one.
    /// </summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void PicturesOfOneSizeInARow_AreToldApartByTheirOrder_OnlyFromLeftToRight(bool rightToLeft, bool cut)
    {
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var page = builder.AddPage(600, 800);
        AddPicture(page, 80, 100, 100, 80);
        AddPicture(page, 300, 100, 100, 80);
        AddPicture(page, 310, 110, 30, 30);
        var pictures = new PictureCollector(cutShapes: true);
        var first = PictureCollector.Markdown("first", pictures.AddShape(null));
        var second = PictureCollector.Markdown("second", pictures.AddShape(null));
        var block = new Block { Markdown = first + " " + second, PageIndex = 1 };
        var overlayMark = pictures.AddShape(null);
        var overlayBlock = new Block { Markdown = PictureCollector.Markdown(null, overlayMark) };
        DocxCrop Inline(string markdown) => new(string.Empty, block, null, null, 100 / 600.0, 80 / 800.0,
            OriginalMarkdown: markdown, IsInlinePicture: true);
        var overlay = new DocxCrop(overlayMark, overlayBlock, ShapeAreas.Of(310, 110, 30, 30, 0, 6, 600, 800), null, 0, 0);
        PlaceCrops(builder, pictures, [new DocxBlock(block, string.Empty), new DocxBlock(overlayBlock, string.Empty)],
            [new DocxShapes(0, [], [overlay], HostHasText: false, Pictures: [Inline(first), Inline(second)], RightToLeft: rightToLeft)], [1, 1]);
        Assert.Contains(first, block.Markdown, StringComparison.Ordinal);
        Assert.Equal(cut, !block.Markdown.Contains(second, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("none", false)]
    [InlineData("own", true)]
    [InlineData("off", false)] // the paragraph sets aside what its style says
    [InlineData("style", true)]
    [InlineData("default", true)] // the style of paragraphs that name none
    [InlineData("run", true)]
    [InlineData("runStyle", true)]
    [InlineData("runOff", false)] // the run sets aside what its style says
    [InlineData("deep", true)] // the last of many styles, each based on the next
    [InlineData("loop", false)] // styles based on each other
    [InlineData("document", true)]
    public void TheDirectionOfAParagraphWithAPicture_IsRead(string from, bool expected)
    {
        using var dir = new TempDir();
        var path = dir.Combine("a.docx");
        DocxFactory.CreateWithShapes(path, [new DocPage(["text", "END"], [DocShape.InParagraph("picture", 0.3, 0.1, 0, 0)])]);
        using (var document = WordprocessingDocument.Open(path, true))
        {
            var main = document.MainDocumentPart!;
            var styles = (main.StyleDefinitionsPart ?? main.AddNewPart<DocumentFormat.OpenXml.Packaging.StyleDefinitionsPart>());
            styles.Styles ??= new Styles();
            foreach (var old in styles.Styles.Elements<Style>().Where(s => s.Default?.Value == true && s.Type?.Value == StyleValues.Paragraph))
            {
                old.Default = false;
            }

            styles.Styles.Append(new Style(new StyleName { Val = "Rtl" }, new StyleParagraphProperties(new BiDi()))
                { Type = StyleValues.Paragraph, StyleId = "Rtl", Default = from == "default" });
            var run = main.Document!.Body!.Descendants<Drawing>().First().Ancestors<Run>().First();
            var paragraph = run.Ancestors<Paragraph>().First();
            var properties = paragraph.ParagraphProperties ??= new ParagraphProperties();
            if (from is "style" or "off")
            {
                properties.ParagraphStyleId = new ParagraphStyleId { Val = "Rtl" };
            }

            if (from is "own" or "off")
            {
                properties.BiDi = new BiDi { Val = from == "own" };
            }

            if (from == "run")
            {
                run.RunProperties = new RunProperties(new RightToLeftText());
            }

            if (from is "runStyle" or "runOff")
            {
                styles.Styles.Append(new Style(new StyleName { Val = "RtlRun" }, new StyleRunProperties(new RightToLeftText()))
                    { Type = StyleValues.Character, StyleId = "RtlRun" });
                run.RunProperties = new RunProperties(new RunStyle { Val = "RtlRun" });
                if (from == "runOff")
                {
                    run.RunProperties.Append(new RightToLeftText { Val = false });
                }
            }

            if (from is "deep" or "loop")
            {
                for (var i = 0; i < 12; i++)
                {
                    styles.Styles.Append(new Style(new StyleName { Val = "S" + i },
                        new BasedOn { Val = i < 11 ? "S" + (i + 1) : from == "deep" ? "Rtl" : "S0" })
                        { Type = StyleValues.Paragraph, StyleId = "S" + i });
                }

                properties.ParagraphStyleId = new ParagraphStyleId { Val = "S0" };
            }

            if (from == "document")
            {
                styles.Styles.RemoveAllChildren<DocDefaults>();
                styles.Styles.PrependChild(new DocDefaults(new ParagraphPropertiesDefault(new ParagraphPropertiesBaseStyle(new BiDi()))));
            }

            styles.Styles.Save();
            main.Document.Save();
        }

        var pictures = new PictureCollector(cutShapes: true);
        var shapes = DocxReader.ReadContent(path, pictures: pictures).Shapes;
        Assert.Equal(expected, Assert.Single(shapes).RightToLeft);
    }

    /// <summary>Two pictures of a paragraph of a cell, each with a drawing over it, are two pictures in their own places.</summary>
    [Fact]
    public void PicturesOfACellWithADrawingEach_StayApart()
    {
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var page = builder.AddPage(600, 800);
        AddPicture(page, 40, 100, 70, 80);
        AddPicture(page, 450, 100, 90, 80);
        AddPicture(page, 55, 110, 30, 30);
        AddPicture(page, 480, 115, 30, 30);
        var pictures = new PictureCollector(cutShapes: true);
        string Mark(string fallback)
        {
            var mark = pictures.AddShape(null);
            pictures.SetFallback(mark, fallback);
            return mark;
        }

        string a = Mark("picture 1"), b = Mark("picture 2"), c = Mark("drawing 1"), d = Mark("drawing 2");
        var block = new Block { Markdown = string.Join(" ", new[] { a, b, c, d }.Select(m => PictureCollector.Markdown(null, m))), PageIndex = 1 };
        DocxCrop Over(string mark, double left, double top) => new(mark, null, ShapeAreas.Of(left, top, 30, 30, 0, 6, 600, 800), null, 0, 0,
            FollowsParagraph: false);
        DocxCrop Inline(string mark, double width) => new(mark, null, null, null, width / 600, 80 / 800.0, IsInlinePicture: true);
        PlaceCrops(builder, pictures, [new DocxBlock(block, "between") { RowPages = [1] }],
            [new DocxShapes(0, [], [Over(c, 55, 110), Over(d, 480, 115)], Row: 0, Pictures: [Inline(a, 70), Inline(b, 90)])], [1]);
        var found = pictures.Pictures;
        Assert.True(found[0].Area!.Width < 0.2);
        Assert.True(found[1].Area!.Left > 0.5);
        Assert.Equal("picture 1 drawing 1", found[0].Fallback);
        Assert.Equal("picture 2 drawing 2", found[1].Fallback);
        Assert.Null(found[2].Area);
        Assert.Null(found[3].Area);
    }

    /// <summary>A paragraph from the right to the left on another page, with one picture, says nothing of the pictures in a row.</summary>
    [Fact]
    public void AParagraphFromTheRightOnAnotherPage_DoesNotKeepPicturesInARowFromBeingToldApart()
    {
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var page = builder.AddPage(600, 800);
        AddPicture(page, 80, 100, 100, 80);
        AddPicture(page, 300, 100, 100, 80);
        AddPicture(page, 310, 110, 30, 30);
        AddPicture(builder.AddPage(600, 800), 80, 100, 100, 80);
        var pictures = new PictureCollector(cutShapes: true);
        string New(string name) => PictureCollector.Markdown(name, pictures.AddShape(null));
        string first = New("first"), second = New("second"), third = New("third");
        var block = new Block { Markdown = first + " " + second, PageIndex = 1 };
        var other = new Block { Markdown = third, PageIndex = 2 };
        var overlayMark = pictures.AddShape(null);
        var overlayBlock = new Block { Markdown = PictureCollector.Markdown(null, overlayMark) };
        DocxCrop Inline(Block own, string markdown) => new(string.Empty, own, null, null, 100 / 600.0, 80 / 800.0,
            OriginalMarkdown: markdown, IsInlinePicture: true);
        var overlay = new DocxCrop(overlayMark, overlayBlock, ShapeAreas.Of(310, 110, 30, 30, 0, 6, 600, 800), null, 0, 0);
        PlaceCrops(builder, pictures,
            [new DocxBlock(block, string.Empty), new DocxBlock(overlayBlock, string.Empty), new DocxBlock(other, string.Empty)],
            [new DocxShapes(0, [], [overlay], HostHasText: false, Pictures: [Inline(block, first), Inline(block, second)]),
                new DocxShapes(2, [], HostHasText: false, Pictures: [Inline(other, third)], RightToLeft: true)], [1, 1, 2]);
        Assert.Contains(first, block.Markdown, StringComparison.Ordinal);
        Assert.DoesNotContain(second, block.Markdown, StringComparison.Ordinal);
    }

    /// <summary>The drawings of a cell that are one cut, each over a picture of its own, are cut out with their pictures; one over no
    /// picture stays alone, and one over both pictures makes them one.</summary>
    [Theory]
    [InlineData("page", "each")]
    [InlineData("paragraph", "each")]
    [InlineData("page", "third")]
    [InlineData("page", "both")]
    [InlineData("page", "single")]
    public void DrawingsOfOneCutOverPicturesOfACell_AreSplitByPicture(string from, string how)
    {
        using var dir = new TempDir();
        var docx = dir.Combine("a.docx");
        var shape = (double x, double y, double w) => new DocShape("rect", w / PageWidthPoints, 40 / PageHeightPoints,
            HorizontalFrom: "page", VerticalFrom: from, XPoints: x, YPoints: y);
        var dy = from == "page" ? 0.0 : 100.0; // the paragraph begins 100 points down
        DocShape Rect(double x, double y, double w = 40) => shape(x, y - dy, w);
        DocShape[] drawn = how switch
        {
            "third" => [Rect(70, 110), Rect(410, 110), Rect(250, 300)],
            "both" => [Rect(70, 110), Rect(410, 110), Rect(100, 130, 330)],
            "single" => [Rect(70, 110), Rect(250, 300)],
            _ => [Rect(70, 110), Rect(410, 110)],
        };
        DocxFactory.CreateWithShapes(docx, [new DocPage(["START", "END"], drawn)]);
        using (var document = WordprocessingDocument.Open(docx, true))
        {
            var body = document.MainDocumentPart!.Document!.Body!;
            var cellParagraph = new Paragraph();
            foreach (var run in body.Descendants<Drawing>().Select(d => d.Ancestors<Run>().First()).Distinct().ToList())
            {
                run.Remove();
                cellParagraph.AppendChild(run);
            }

            body.Elements<Paragraph>().Single(p => p.InnerText == "END").InsertBeforeSelf(new Table(
                new TableGrid(new GridColumn { Width = "9000" }), new TableRow(new TableCell(cellParagraph))));
            document.MainDocumentPart.Document.Save();
        }

        var pictures = new PictureCollector(cutShapes: true);
        var crop = Assert.Single(DocxReader.ReadContent(docx, pictures: pictures).Shapes.Single(s => s.Row is not null).Crops!);

        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var page = builder.AddPage(PageWidthPoints, PageHeightPoints);
        foreach (var rect in drawn)
        {
            page.DrawRectangle(new UglyToad.PdfPig.Core.PdfPoint(rect.XPoints, PageHeightPoints - rect.YPoints - dy - 40),
                rect.WidthFraction * PageWidthPoints, 40);
        }

        page.AddText("cell", 10, new UglyToad.PdfPig.Core.PdfPoint(20, PageHeightPoints - 107),
            builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica));
        AddPicture(page, 60, 100, 70, 80);
        AddPicture(page, 400, 100, 90, 80);
        string a = pictures.AddShape(null), b = pictures.AddShape(null);
        pictures.SetFallback(a, "picture 1");
        pictures.SetFallback(b, "picture 2");
        DocxCrop Inline(string mark, double width) => new(mark, null, null, null, width / PageWidthPoints, 80 / PageHeightPoints,
            IsInlinePicture: true);
        var block = new Block { Markdown = string.Join(" ", new[] { a, b, crop.Mark }.Select(m => PictureCollector.Markdown(null, m))), PageIndex = 1 };
        PlaceCrops(builder, pictures, [new DocxBlock(block, "cell") { RowPages = [1] }],
            [new DocxShapes(0, [], [crop], AnchorText: "cell", Row: 0, Pictures: [Inline(a, 70), Inline(b, 90)])], [1]);
        ShapeArea? Area(string mark) => pictures.Pictures[PictureCollector.NumberOf(mark)].Area;
        if (how == "single")
        {
            Assert.NotNull(Area(a)); // the whole cut is with the only picture it is over
            Assert.Null(Area(crop.Mark));
            Assert.True(Area(a)!.Height * PageHeightPoints > 200);
        }
        else if (how == "both")
        {
            Assert.True(Area(a)!.Width * PageWidthPoints > 400);
            Assert.Null(Area(b));
            Assert.Null(Area(crop.Mark));
        }
        else
        {
            Assert.InRange(Area(a)!.Width * PageWidthPoints, 70, 110);
            Assert.InRange(Area(b)!.Width * PageWidthPoints, 90, 130);
            Assert.Equal(how == "third", Area(crop.Mark) is not null);
            if (how == "third")
            {
                Assert.InRange(Area(crop.Mark)!.Top * PageHeightPoints, 285, 300);
            }
        }
    }

    /// <summary>A cut placed by a floating picture of it: whether that is over a picture of the cell is told to the point.</summary>
    [Theory]
    [InlineData(125, true)] // over the right edge of the picture
    [InlineData(131, false)] // just right of it
    [InlineData(57, true)] // over the left edge
    [InlineData(54, false)] // just left of it
    public void ADrawingPlacedByAFloatingPicture_IsOverAPictureOfACell_OnlyWhereTheyMeet(double left, bool over)
    {
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var page = builder.AddPage(600, 800);
        AddPicture(page, 60, 100, 70, 80);
        AddPicture(page, 400, 100, 90, 80);
        AddPicture(page, left, 110, 4, 40);
        AddPicture(page, 420, 110, 30, 40);
        var pictures = new PictureCollector(cutShapes: true);
        string a = pictures.AddShape(null), b = pictures.AddShape(null), c = pictures.AddShape(null);
        DocxCropMember Member(double x, double width) =>
            new((x - left) / 600, 0, width / 600, 40 / 800.0, (((x - left) / 600), 0, width / 600, 40 / 800.0), true);
        var crop = new DocxCrop(c, null, null, (left - 6) / 600, (450 - left + 12) / 600, 40 / 800.0,
            Members: [Member(left, 4), Member(420, 30)]);
        DocxCrop Inline(string mark, double width) => new(mark, null, null, null, width / 600, 80 / 800.0, IsInlinePicture: true);
        var block = new Block { Markdown = string.Join(" ", new[] { a, b, c }.Select(m => PictureCollector.Markdown(null, m))), PageIndex = 1 };
        PlaceCrops(builder, pictures, [new DocxBlock(block, "cell") { RowPages = [1] }],
            [new DocxShapes(0, [], [crop], Row: 0, Pictures: [Inline(a, 70), Inline(b, 90)])], [1]);
        Assert.Equal(over, pictures.Pictures[0].Area is not null);
        Assert.NotNull(pictures.Pictures[1].Area);
    }

    /// <summary>Very many drawings in one place of a cell do not hold up the conversion.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VeryManyDrawingsOfACell_AreJoinedSoon(bool picture)
    {
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var page = builder.AddPage(600, 800);
        AddPicture(page, 60, 100, 70, 80);
        AddPicture(page, 70, 110, 30, 30);
        var pictures = new PictureCollector(cutShapes: true);
        string a = pictures.AddShape(null), c = pictures.AddShape(null);
        var crop = new DocxCrop(c, null, ShapeAreas.Of(70, 110, 30, 30, 0, 6, 600, 800), null, 0, 0, FollowsParagraph: false,
            Parts: [.. Enumerable.Range(0, 3000).Select(_ => new DocxCropPart(70 / 600.0, 110 / 800.0, 30 / 600.0, 30 / 800.0))]);
        var inline = new DocxCrop(a, null, null, null, 70 / 600.0, 80 / 800.0, IsInlinePicture: true);
        var block = new Block { Markdown = PictureCollector.Markdown(null, a) + PictureCollector.Markdown(null, c), PageIndex = 1 };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        PlaceCrops(builder, pictures, [new DocxBlock(block, "cell") { RowPages = [1] }],
            [new DocxShapes(0, [], [crop], Row: 0, Pictures: picture ? [inline] : [])], [1]);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(8), watch.Elapsed.ToString());
        Assert.Equal(picture, pictures.Pictures[0].Area is not null);
    }

    private static void AddPicture(UglyToad.PdfPig.Writer.PdfPageBuilder page, double left, double top, double width, double height)
    {
        using var bitmap = new System.Drawing.Bitmap(40, 30);
        using var bytes = new MemoryStream();
        bitmap.Save(bytes, System.Drawing.Imaging.ImageFormat.Png);
        page.AddPng(bytes.ToArray(), new UglyToad.PdfPig.Core.PdfRectangle(left, page.PageSize.Height - top - height, left + width, page.PageSize.Height - top));
    }

    private static void PlaceCrops(UglyToad.PdfPig.Writer.PdfDocumentBuilder builder, PictureCollector pictures,
        IReadOnlyList<DocxBlock> blocks, IReadOnlyList<DocxShapes> shapes, IReadOnlyList<int> pages)
    {
        using var dir = new TempDir();
        var path = dir.Combine("a.pdf");
        File.WriteAllBytes(path, builder.Build());
        DocxCropPlacer.Run(new DocumentRecord { OutputFolder = dir.Combine("out"), SourcePath = path }, pictures,
            new DocxContent(blocks, shapes), pages, path, pages.Max());
    }

    [Fact]
    public void AnInlinePicture_IsTrackedWithoutChangingItsMarkdown()
    {
        using var dir = new TempDir();
        var path = dir.Combine("overlay.docx");
        CreatePictureWithOverlay(path, inline: true, overlap: true);
        var content = DocxReader.ReadContent(path, pictures: new PictureCollector(cutShapes: true));
        var picture = Assert.Single(content.Shapes.SelectMany(s => s.Pictures ?? []));
        Assert.NotNull(picture.Block);
        Assert.Contains(picture.OriginalMarkdown!, picture.Block.Markdown);
        Assert.Equal(0.6, picture.Width, 3);
        Assert.Equal(0.4, picture.Height, 3);
    }

    [LibreOfficeFact]
    public async Task AnInlinePictureOnTheNextPage_KeepsItsOverlayAwayFromThePreviousTable()
    {
        using var dir = new TempDir();
        var source = dir.Combine("in", "next-page.docx");
        DocxFactory.CreateWithShapes(source,
            [new DocPage(["previous page"]), new DocPage(["", "END"],
                [DocShape.InParagraph("rect", 0.6, 0.12, 0, 40),
                    DocShape.InParagraph("picture", 0.7, 0.4, 0, 0)])]);
        using (var document = WordprocessingDocument.Open(source, true))
        {
            var body = document.MainDocumentPart!.Document!.Body!;
            var drawing = body.Descendants<Drawing>().Last();
            var anchor = drawing.GetFirstChild<DocumentFormat.OpenXml.Drawing.Wordprocessing.Anchor>()!;
            var inline = new DocumentFormat.OpenXml.Drawing.Wordprocessing.Inline();
            foreach (var child in anchor.ChildElements.Where(e => e.LocalName is
                "extent" or "effectExtent" or "docPr" or "cNvGraphicFramePr" or "graphic"))
            {
                inline.AppendChild(child.CloneNode(true));
            }

            drawing.RemoveAllChildren();
            drawing.AppendChild(inline);
            var table = new Table(new TableProperties(new TableBorders(
                new TopBorder { Val = BorderValues.Single }, new BottomBorder { Val = BorderValues.Single },
                new LeftBorder { Val = BorderValues.Single }, new RightBorder { Val = BorderValues.Single },
                new InsideHorizontalBorder { Val = BorderValues.Single })),
                new TableGrid(new GridColumn { Width = "7200" }));
            for (var i = 0; i < 3; i++)
            {
                table.AppendChild(new TableRow(new TableRowProperties(new TableRowHeight { Val = 600 }),
                    new TableCell(new Paragraph(new Run(new Text("row " + i))))));
            }

            body.Elements<Paragraph>().First().InsertAfterSelf(table);
            document.MainDocumentPart.Document.Save();
        }

        var options = Options();
        options.ExtractShapes = true;
        options.ExtractPictures = true;
        var result = await RunAsync(dir, Request(dir.Combine("out"), options, source));
        var output = Assert.Single(result.Documents).OutputFolder;
        var file = Assert.Single(Directory.GetFiles(Path.Combine(output, PictureFiles.Folder), "*.png"));
        Assert.StartsWith("page-002-", Path.GetFileName(file));
        var markdown = File.ReadAllText(Path.Combine(output, "next-page.md"));
        Assert.True(markdown.IndexOf("<!-- page: 2 -->", StringComparison.Ordinal)
            < markdown.IndexOf("pictures/page-002-", StringComparison.Ordinal));
        using var image = new System.Drawing.Bitmap(file);
        Assert.True(image.Height * 72.0 / options.Dpi >= 0.4 * 16838 / 20.0);
    }

    [LibreOfficeTheory]
    [InlineData(true, true, true, 1)]
    [InlineData(false, true, true, 1)]
    [InlineData(true, true, false, 2)]
    [InlineData(true, false, true, 2)]
    public async Task APictureAndItsOverlay_AreOneFullSizeImage(bool inline, bool overlap, bool group, int count)
    {
        using var dir = new TempDir();
        var source = dir.Combine("in", "overlay.docx");
        CreatePictureWithOverlay(source, inline, overlap);
        var options = Options();
        options.ExtractShapes = true;
        options.ExtractPictures = true;
        options.GroupNearShapes = group;
        var result = await RunAsync(dir, Request(dir.Combine("out"), options, source));
        var output = Assert.Single(result.Documents).OutputFolder;
        var files = Directory.GetFiles(Path.Combine(output, PictureFiles.Folder), "*.png");
        Assert.Equal(count, files.Length);
        var markdown = File.ReadAllText(Path.Combine(output, "overlay.md"));
        Assert.Equal(count, System.Text.RegularExpressions.Regex.Matches(markdown, @"pictures/page-\d{3}-\d+\.png").Count);
        if (count == 1)
        {
            using var image = new System.Drawing.Bitmap(files[0]);
            Assert.True(image.Height * 72.0 / options.Dpi >= 0.4 * 16838 / 20.0);
        }
    }

    /// <summary>A box with words (a number in a circle, a callout) on an inline picture of its paragraph is one picture with it; one
    /// beside the picture, or with "group" off, is only its text.</summary>
    [LibreOfficeTheory]
    [InlineData(0.05, 100, 60, true, true)]
    [InlineData(0.2, 230, 120, true, true)]
    [InlineData(0.2, 340, 60, true, false)]
    [InlineData(0.05, 310, 60, true, false)]
    [InlineData(0.05, 100, 60, false, false)]
    public async Task ABoxOfWordsOnAnInlinePicture_IsCutOutWithIt(double width, double x, double y, bool group, bool cut)
    {
        using var dir = new TempDir();
        var source = dir.Combine("in", "marks.docx");
        DocxFactory.CreateWithShapes(source, [new DocPage(["", "END"],
            [DocShape.InParagraph("picture", 0.5, 0.25, 0, 0), DocShape.InParagraph("rect", width, 0.05, x, y)])]);
        using (var document = WordprocessingDocument.Open(source, true))
        {
            var drawings = document.MainDocumentPart!.Document!.Body!.Descendants<Drawing>().ToList();
            var anchor = drawings[0].GetFirstChild<DocumentFormat.OpenXml.Drawing.Wordprocessing.Anchor>()!;
            var inline = new DocumentFormat.OpenXml.Drawing.Wordprocessing.Inline();
            foreach (var child in anchor.ChildElements.Where(e => e.LocalName is
                "extent" or "effectExtent" or "docPr" or "cNvGraphicFramePr" or "graphic"))
            {
                inline.AppendChild(child.CloneNode(true));
            }

            drawings[0].RemoveAllChildren();
            drawings[0].AppendChild(inline);
            var body = drawings[1].Descendants().Single(e => e.LocalName == "bodyPr");
            body.InsertBeforeSelf(new DocumentFormat.OpenXml.Office2010.Word.DrawingShape.TextBoxInfo2(
                new TextBoxContent(new Paragraph(new Run(new Text("7"))))));
            document.MainDocumentPart.Document.Save();
        }

        var options = Options();
        options.ExtractShapes = true;
        options.ExtractPictures = true;
        options.GroupNearShapes = group;
        var result = await RunAsync(dir, Request(dir.Combine("out"), options, source));
        var output = Assert.Single(result.Documents).OutputFolder;
        var file = Assert.Single(Directory.GetFiles(Path.Combine(output, PictureFiles.Folder), "*.png"));
        using var image = new System.Drawing.Bitmap(file);
        Assert.Equal(cut, image.Width > 40); // the picture itself is 40 pixels wide
        Assert.Contains("7", File.ReadAllLines(Path.Combine(output, "marks.md")));
    }

    /// <summary>An inline picture that does not fit under the text is on the next page, also in the Markdown.</summary>
    [LibreOfficeFact]
    public async Task AnInlinePictureMovedToTheNextPage_IsWrittenOnThatPage()
    {
        using var dir = new TempDir();
        var source = dir.Combine("in", "moved.docx");
        var lines = Enumerable.Range(0, 30).Select(i => "line " + i).ToList();
        DocxFactory.CreateWithShapes(source, [new DocPage([.. lines, "", "END"], [new DocShape("picture", 0.6, 0.5)])]);
        using (var document = WordprocessingDocument.Open(source, true))
        {
            var body = document.MainDocumentPart!.Document!.Body!;
            var drawing = body.Descendants<Drawing>().Single();
            var anchor = drawing.GetFirstChild<DocumentFormat.OpenXml.Drawing.Wordprocessing.Anchor>()!;
            var inline = new DocumentFormat.OpenXml.Drawing.Wordprocessing.Inline();
            foreach (var child in anchor.ChildElements.Where(e => e.LocalName is
                "extent" or "effectExtent" or "docPr" or "cNvGraphicFramePr" or "graphic"))
            {
                inline.AppendChild(child.CloneNode(true));
            }

            drawing.RemoveAllChildren();
            drawing.AppendChild(inline);
            var run = (Run)drawing.Parent!;
            run.Remove();
            body.Elements<Paragraph>().Single(p => p.InnerText == "END").InsertBeforeSelf(new Paragraph(run));
            document.MainDocumentPart.Document.Save();
        }

        var options = Options();
        options.ExtractShapes = true;
        options.ExtractPictures = true;
        var result = await RunAsync(dir, Request(dir.Combine("out"), options, source));
        var markdown = File.ReadAllText(Path.Combine(Assert.Single(result.Documents).OutputFolder, "moved.md"));
        var second = markdown.IndexOf("<!-- page: 2 -->", StringComparison.Ordinal);
        Assert.True(second >= 0);
        Assert.True(markdown.IndexOf("pictures/page-002-", StringComparison.Ordinal) > second);
        Assert.DoesNotContain("pictures/page-001-", markdown);
        Assert.True(markdown.IndexOf("line 29", StringComparison.Ordinal) < second);
    }

    /// <summary>Pictures of the same size one below the other, each with a frame on it: the texts around them, or the text of their own
    /// paragraph (a list), tell which is which, and keep them apart.</summary>
    [LibreOfficeTheory]
    [InlineData("between", 2)]
    [InlineData("own", 2)]
    public async Task FiguresOneBelowTheOther_AreCutOutApart(string text, int cut)
    {
        using var dir = new TempDir();
        var source = dir.Combine("in", "figures.docx");
        DocxFactory.CreateWithShapes(source, [new DocPage(["START", "END"],
            [DocShape.InParagraph("picture", 0.4, 0.15, 0, 0), DocShape.InParagraph("rect", 0.15, 0.04, 60, 50),
                DocShape.InParagraph("picture", 0.4, text == "own" ? 0.18 : 0.15, 0, 0), DocShape.InParagraph("rect", 0.15, 0.04, 60, 50)])]);
        using (var document = WordprocessingDocument.Open(source, true))
        {
            var body = document.MainDocumentPart!.Document!.Body!;
            var end = body.Elements<Paragraph>().Single(p => p.InnerText == "END");
            var drawings = body.Descendants<Drawing>().ToList();
            for (var i = 0; i < drawings.Count; i += 2)
            {
                var anchor = drawings[i].GetFirstChild<DocumentFormat.OpenXml.Drawing.Wordprocessing.Anchor>()!;
                var inline = new DocumentFormat.OpenXml.Drawing.Wordprocessing.Inline();
                foreach (var child in anchor.ChildElements.Where(e => e.LocalName is
                    "extent" or "effectExtent" or "docPr" or "cNvGraphicFramePr" or "graphic"))
                {
                    inline.AppendChild(child.CloneNode(true));
                }

                drawings[i].RemoveAllChildren();
                drawings[i].AppendChild(inline);
                var figure = new Paragraph();
                foreach (var run in new[] { (Run)drawings[i].Parent!, (Run)drawings[i + 1].Parent! })
                {
                    run.Remove();
                    figure.AppendChild(run);
                }

                if (text == "own")
                {
                    figure.AppendChild(new Run(new Text("step " + i)));
                }

                end.InsertBeforeSelf(figure);
                if (text == "between" && i == 0)
                {
                    end.InsertBeforeSelf(new Paragraph(new Run(new Text("the text between"))));
                }
            }

            document.MainDocumentPart.Document.Save();
        }

        var options = Options();
        options.ExtractShapes = true;
        options.ExtractPictures = true;
        var result = await RunAsync(dir, Request(dir.Combine("out"), options, source));
        var output = Assert.Single(result.Documents).OutputFolder;
        var whole = 0;
        foreach (var file in Directory.GetFiles(Path.Combine(output, PictureFiles.Folder), "*.png"))
        {
            using var image = new System.Drawing.Bitmap(file);
            // the width of the picture and of one only: a frame alone is narrower, the picture itself is 40 pixels wide
            whole += image.Width * 72.0 / options.Dpi >= 0.4 * PageWidthPoints ? 1 : 0;
            Assert.True(image.Height * 72.0 / options.Dpi < 0.25 * 16838 / 20.0);
        }

        Assert.Equal(cut, whole);
    }

    /// <summary>A frame over an inline picture in a table cell is one picture with it; beside it, or with "group" off, both are written.
    /// </summary>
    [LibreOfficeTheory]
    [InlineData(60, true, 1)]
    [InlineData(260, true, 2)]
    [InlineData(60, false, 2)]
    public async Task AFrameOnAnInlinePictureInACell_IsCutOutWithIt(double x, bool group, int count)
    {
        using var dir = new TempDir();
        var source = dir.Combine("in", "cell.docx");
        DocxFactory.CreateWithShapes(source, [new DocPage(["START", "END"],
            [DocShape.InParagraph("picture", 0.4, 0.15, 0, 0), DocShape.InParagraph("rect", 0.15, 0.04, x, 50)])]);
        using (var document = WordprocessingDocument.Open(source, true))
        {
            var body = document.MainDocumentPart!.Document!.Body!;
            var drawings = body.Descendants<Drawing>().ToList();
            var anchor = drawings[0].GetFirstChild<DocumentFormat.OpenXml.Drawing.Wordprocessing.Anchor>()!;
            var inline = new DocumentFormat.OpenXml.Drawing.Wordprocessing.Inline();
            foreach (var child in anchor.ChildElements.Where(e => e.LocalName is
                "extent" or "effectExtent" or "docPr" or "cNvGraphicFramePr" or "graphic"))
            {
                inline.AppendChild(child.CloneNode(true));
            }

            drawings[0].RemoveAllChildren();
            drawings[0].AppendChild(inline);
            var figure = new Paragraph();
            foreach (var run in drawings.Select(d => (Run)d.Parent!))
            {
                run.Remove();
                figure.AppendChild(run);
            }

            body.Elements<Paragraph>().Single(p => p.InnerText == "END").InsertBeforeSelf(new Table(
                new TableGrid(new GridColumn { Width = "1200" }, new GridColumn { Width = "8000" }),
                new TableRow(new TableCell(new Paragraph(new Run(new Text("left")))), new TableCell(figure))));
            document.MainDocumentPart.Document.Save();
        }

        var options = Options();
        options.ExtractShapes = true;
        options.ExtractPictures = true;
        options.GroupNearShapes = group;
        var result = await RunAsync(dir, Request(dir.Combine("out"), options, source));
        var output = Assert.Single(result.Documents).OutputFolder;
        var files = Directory.GetFiles(Path.Combine(output, PictureFiles.Folder), "*.png");
        Assert.Equal(count, files.Length);
        var row = File.ReadAllLines(Path.Combine(output, "cell.md")).Single(line => line.StartsWith("| left", StringComparison.Ordinal));
        Assert.Contains("left", row);
        Assert.Equal(count, System.Text.RegularExpressions.Regex.Matches(row, "pictures/page-001-").Count);
        if (count == 1)
        {
            using var image = new System.Drawing.Bitmap(files[0]);
            Assert.True(image.Width * 72.0 / options.Dpi >= 0.4 * PageWidthPoints);
        }
    }

    /// <summary>The same picture twice in a paragraph, with a frame on one of them or on none: their order tells which is which, and the
    /// other one stays as it is, also where they touch.</summary>
    [LibreOfficeTheory]
    [InlineData(40, 2)]
    [InlineData(260, 2)]
    [InlineData(null, 1)]
    public async Task TheSamePictureTwice_IsCutOutOnlyWhereTheFrameIs(int? frame, int files)
    {
        using var dir = new TempDir();
        var source = dir.Combine("in", "twice.docx");
        DocShape[] shapes = [DocShape.InParagraph("picture", 0.35, 0.15, 0, 0), DocShape.InParagraph("rect", 0.15, 0.04, frame ?? 0, 40)];
        DocxFactory.CreateWithShapes(source, [new DocPage(["START", "END"], frame is null ? shapes[..1] : shapes)]);
        using (var document = WordprocessingDocument.Open(source, true))
        {
            var body = document.MainDocumentPart!.Document!.Body!;
            var drawings = body.Descendants<Drawing>().ToList();
            var anchor = drawings[0].GetFirstChild<DocumentFormat.OpenXml.Drawing.Wordprocessing.Anchor>()!;
            var inline = new DocumentFormat.OpenXml.Drawing.Wordprocessing.Inline();
            foreach (var child in anchor.ChildElements.Where(e => e.LocalName is
                "extent" or "effectExtent" or "docPr" or "cNvGraphicFramePr" or "graphic"))
            {
                inline.AppendChild(child.CloneNode(true));
            }

            drawings[0].RemoveAllChildren();
            drawings[0].AppendChild(inline);
            var figure = new Paragraph();
            foreach (var run in drawings.Select(d => (Run)d.Parent!))
            {
                run.Remove();
                figure.AppendChild(run);
            }

            figure.PrependChild(figure.Elements<Run>().First().CloneNode(true));
            body.Elements<Paragraph>().Single(p => p.InnerText == "END").InsertBeforeSelf(figure);
            document.MainDocumentPart.Document.Save();
        }

        var options = Options();
        options.ExtractShapes = true;
        options.ExtractPictures = true;
        var result = await RunAsync(dir, Request(dir.Combine("out"), options, source));
        var output = Assert.Single(result.Documents).OutputFolder;
        var pictures = Directory.GetFiles(Path.Combine(output, PictureFiles.Folder), "*.png");
        Assert.Equal(files, pictures.Length);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(Path.Combine(output, "twice.md")),
            @"pictures/page-001-\d+\.png").Count);
        foreach (var file in pictures)
        {
            using var image = new System.Drawing.Bitmap(file);
            // the picture itself (40 pixels wide), or one of the two with the frame on it: not both
            Assert.True(image.Width == 40 || (image.Width * 72.0 / options.Dpi >= 0.35 * PageWidthPoints
                && image.Width * 72.0 / options.Dpi < 0.5 * PageWidthPoints));
        }
    }

    /// <summary>The same screenshot pasted twice, the second a little across and down from the first: one picture of both, as the
    /// page shows them. (Both have the same Markdown, so each must be replaced in its own place.)</summary>
    [LibreOfficeTheory]
    [InlineData(32, 9)]
    [InlineData(1.6, 2.9)] // so near that the PDF does not tell which is which
    public async Task TheSamePictureTwice_LaidOverEachOther_IsOnePicture(double dx, double dy)
    {
        using var dir = new TempDir();
        var source = dir.Combine("in", "twice.docx");
        DocxFactory.CreateWithShapes(source, [new DocPage(["text", "END"],
            [DocShape.InParagraph("picture", 0.6, 0.3, 0, 10), DocShape.InParagraph("picture", 0.6, 0.3, dx, 10 + dy)])]);
        using (var document = WordprocessingDocument.Open(source, true))
        {
            var blips = document.MainDocumentPart!.Document!.Body!.Descendants<DocumentFormat.OpenXml.Drawing.Blip>().ToList();
            blips[1].Embed = blips[0].Embed!.Value; // the same picture
            document.MainDocumentPart.Document.Save();
        }

        var options = Options();
        options.ExtractShapes = true;
        options.ExtractPictures = true;
        options.GroupNearShapes = true;
        var result = await RunAsync(dir, Request(dir.Combine("out"), options, source));
        var output = Assert.Single(result.Documents).OutputFolder;
        var markdown = File.ReadAllText(Path.Combine(output, "twice.md"));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(markdown, @"<img src=""pictures/"));
        var file = Assert.Single(Directory.GetFiles(Path.Combine(output, PictureFiles.Folder)));
        using var image = new System.Drawing.Bitmap(file);
        Assert.True(image.Width * 72.0 / options.Dpi >= 0.6 * PageWidthPoints + dx - 1); // both, not one of them
    }

    /// <summary>A screenshot with a dialog laid over it, and no shape: one picture, on its own page. The dialog
    /// is also on the page before at the same size and across, so only the screenshot tells its page.</summary>
    [LibreOfficeTheory]
    [InlineData(true, 2)]
    [InlineData(false, 3)]
    public async Task PicturesLaidOverEachOther_AreOnePictureOnTheirPage(bool group, int count)
    {
        using var dir = new TempDir();
        var source = dir.Combine("in", "pictures.docx");
        DocxFactory.CreateWithShapes(source,
            [new DocPage(["previous page"], [DocShape.InParagraph("picture", 0.4, 0.2, 60, 20)]),
                new DocPage(["", "END"],
                    [DocShape.InParagraph("picture", 0.7, 0.4, 0, 0), DocShape.InParagraph("picture", 0.4, 0.2, 60, 60)])]);
        using (var document = WordprocessingDocument.Open(source, true))
        {
            var screenshot = document.MainDocumentPart!.Document!.Body!.Descendants<Drawing>()
                .Single(d => d.Descendants<DocumentFormat.OpenXml.Drawing.Wordprocessing.Extent>().First().Cx!.Value
                    > 0.6 * 11906 * 635);
            var anchor = screenshot.GetFirstChild<DocumentFormat.OpenXml.Drawing.Wordprocessing.Anchor>()!;
            var inline = new DocumentFormat.OpenXml.Drawing.Wordprocessing.Inline();
            foreach (var child in anchor.ChildElements.Where(e => e.LocalName is
                "extent" or "effectExtent" or "docPr" or "cNvGraphicFramePr" or "graphic"))
            {
                inline.AppendChild(child.CloneNode(true));
            }

            screenshot.RemoveAllChildren();
            screenshot.AppendChild(inline);
            document.MainDocumentPart.Document.Save();
        }

        var options = Options();
        options.ExtractShapes = true;
        options.ExtractPictures = true;
        options.GroupNearShapes = group;
        var result = await RunAsync(dir, Request(dir.Combine("out"), options, source));
        var output = Assert.Single(result.Documents).OutputFolder;
        var markdown = File.ReadAllText(Path.Combine(output, "pictures.md"));
        Assert.Equal(count, System.Text.RegularExpressions.Regex.Matches(markdown, @"<img src=""pictures/").Count);
        if (group)
        {
            Assert.True(markdown.IndexOf("<!-- page: 2 -->", StringComparison.Ordinal)
                < markdown.IndexOf("pictures/page-002-", StringComparison.Ordinal));
            var file = Assert.Single(Directory.GetFiles(Path.Combine(output, PictureFiles.Folder), "page-002-*.png"));
            using var image = new System.Drawing.Bitmap(file);
            Assert.True(image.Height * 72.0 / options.Dpi >= 0.4 * 16838 / 20.0);
        }
    }

    /// <summary>A picture with a frame on it, and a wide table that begins 6 points below: the place of the picture tells the place of
    /// the cut, so the table is not in it. (It begins too near for the drawn lines alone to tell it apart.)</summary>
    [LibreOfficeFact]
    public async Task ATableJustBelowAPictureWithAFrame_IsNotInTheCut()
    {
        const double offset = 20, height = 0.4, pageHeight = 16838 / 20.0;
        using var dir = new TempDir();
        var source = dir.Combine("in", "table.docx");
        DocxFactory.CreateWithShapes(source, [new DocPage(["", "END"],
            [DocShape.InParagraph("picture", 0.6, height, 0, offset), DocShape.InParagraph("rect", 0.2, 0.1, 100, 100)])]);
        using (var document = WordprocessingDocument.Open(source, true))
        {
            var paragraph = document.MainDocumentPart!.Document!.Body!.Descendants<Drawing>().First().Ancestors<Paragraph>().First();
            paragraph.ParagraphProperties ??= new ParagraphProperties();
            var after = offset + height * pageHeight + 6 - 12; // the line of the paragraph itself is 12 points
            paragraph.ParagraphProperties.SpacingBetweenLines = new SpacingBetweenLines
            {
                Before = "0", Line = "240", LineRule = LineSpacingRuleValues.Exact,
                After = ((int)(after * 20)).ToString(System.Globalization.CultureInfo.InvariantCulture),
            };
            BorderType Line(BorderType b)
            {
                b.Val = BorderValues.Single;
                b.Size = 8;
                return b;
            }

            var table = new Table(
                new TableProperties(new TableWidth { Width = "9600", Type = TableWidthUnitValues.Dxa },
                    new TableBorders(Line(new TopBorder()), Line(new LeftBorder()), Line(new BottomBorder()), Line(new RightBorder()))),
                new TableGrid(new GridColumn { Width = "9600" }),
                new TableRow(new TableRowProperties(new TableRowHeight { Val = 400, HeightType = HeightRuleValues.Exact }),
                    new TableCell(new Paragraph(new Run(new Text("cell"))))));
            paragraph.InsertAfterSelf(table);
            document.MainDocumentPart.Document.Save();
        }

        var options = Options();
        options.ExtractShapes = true;
        options.ExtractPictures = true;
        var result = await RunAsync(dir, Request(dir.Combine("out"), options, source));
        var output = Assert.Single(result.Documents).OutputFolder;
        var file = Assert.Single(Directory.GetFiles(Path.Combine(output, PictureFiles.Folder), "*.png"));
        using var image = new System.Drawing.Bitmap(file);
        Assert.InRange(image.Height * 72.0 / options.Dpi, height * pageHeight + 10, height * pageHeight + 15);
        Assert.InRange(image.Width * 72.0 / options.Dpi, 0.6 * PageWidthPoints + 10, 0.6 * PageWidthPoints + 15);
    }

    /// <summary>Small shapes in a row are cut out together, though each is too small to be a drawing alone.</summary>
    [LibreOfficeFact]
    public async Task SmallShapesInARow_AreOnePicture()
    {
        using var dir = new TempDir();
        var source = dir.Combine("in", "small.docx");
        DocxFactory.CreateWithShapes(source, [new DocPage(["text", "END"],
            [.. Enumerable.Range(0, 3).Select(i => DocShape.InParagraph("triangle", 0.036, 0.022, 60 + 80 * i, 60))])]);
        var options = Options();
        options.ExtractShapes = true;
        options.ExtractPictures = true;

        var result = await RunAsync(dir, Request(dir.Combine("out"), options, source));
        var output = Assert.Single(result.Documents).OutputFolder;
        var file = Assert.Single(Directory.GetFiles(Path.Combine(output, PictureFiles.Folder), "*.png"));
        using var image = new System.Drawing.Bitmap(file);
        Assert.InRange(image.Width * 72.0 / options.Dpi, 160 + 0.036 * PageWidthPoints, 160 + 0.036 * PageWidthPoints + 40);
    }

    /// <summary>The place of a drawing from another is known only when all are placed from the paragraph.</summary>
    [Theory]
    [InlineData("paragraph", true)]
    [InlineData("line", false)]
    public void TheDrawingsOfACut_ArePlacedFromOneAnother_OnlyFromTheParagraph(string from, bool known)
    {
        using var dir = new TempDir();
        var path = dir.Combine("diagram.docx");
        DocxFactory.CreateWithShapes(path, [new DocPage(["diagram"],
            [DocShape.InParagraph("picture", 0.6, 0.4, 0, 20), DocShape.InParagraph("rect", 0.2, 0.1, 100, 100) with { VerticalFrom = from }])]);

        var content = DocxReader.ReadContent(path, pictures: new PictureCollector(cutShapes: true));

        var members = Assert.Single(Assert.Single(content.Shapes).Crops!).Members;
        Assert.Equal(known, members is not null);
        if (members is not null)
        {
            Assert.Equal(0.6, Assert.Single(members, m => m.Picture is not null).Picture!.Value.Width, 3);
        }
    }

    [Fact]
    public void ShapesPlacedFromTheParagraph_AreOneCut_WhosePlaceDownIsFoundLater()
    {
        using var dir = new TempDir();
        var path = dir.Combine("diagram.docx");
        DocxFactory.CreateWithShapes(path, [new DocPage(["diagram"],
            [DocShape.InParagraph("rect", 0.2, 0.1, 0, 10), DocShape.InParagraph("roundRect", 0.2, 0.1, 200, 10)])]);

        var content = DocxReader.ReadContent(path, pictures: new PictureCollector(cutShapes: true));

        var crop = Assert.Single(Assert.Single(content.Shapes).Crops!);
        Assert.Null(crop.Area);
        Assert.NotNull(crop.Left);
        Assert.Equal(MarginPoints - 6, crop.Left!.Value * PageWidthPoints, 1);
        Assert.Equal(200 + 0.2 * PageWidthPoints + 12, crop.Width * PageWidthPoints, 0);
        Assert.Equal(0.1, crop.Height, 3);
        Assert.Equal(1, Marks(Text(content)));
    }

    [Fact]
    public void APictureOfACutDrawing_IsKeptToBeWrittenWhenTheDrawingIsNotFound()
    {
        using var dir = new TempDir();
        var path = dir.Combine("diagram.docx");
        DocxFactory.CreateWithShapes(path, [new DocPage(["diagram"],
            [DocShape.InParagraph("rect", 0.2, 0.1, 0, 10), DocShape.InParagraph("rect", 0.2, 0.1, 200, 10), DocShape.InParagraph("picture", 0.1, 0.05, 130, 20)])]);
        var pictures = new PictureCollector(cutShapes: true);

        var content = DocxReader.ReadContent(path, pictures: pictures);

        var crop = Assert.Single(Assert.Single(content.Shapes).Crops!);
        var fallback = pictures.Pictures[PictureCollector.NumberOf(crop.Mark)].Fallback;
        Assert.NotNull(fallback);
        Assert.Equal(1, Marks(fallback));
        Assert.Equal(1, Marks(Text(content))); // only the cut: the picture is in it
        Assert.Contains(pictures.Pictures, p => !p.IsShape);
    }

    [Fact]
    public void APictureThatIsNotInTheCut_StaysAPicture()
    {
        // The shapes are placed on the page, the picture from the paragraph: the cut is of the shapes, the picture is written as it is.
        using var dir = new TempDir();
        var path = dir.Combine("diagram.docx");
        DocxFactory.CreateWithShapes(path, [new DocPage(["diagram"],
            [new DocShape("rect", 0.2, 0.1, XPoints: 72, YPoints: 300), new DocShape("rect", 0.2, 0.1, XPoints: 300, YPoints: 300), DocShape.InParagraph("picture", 0.1, 0.05, 0, 0)])]);

        var pictures = new PictureCollector(cutShapes: true);
        var content = DocxReader.ReadContent(path, pictures: pictures);

        var crop = Assert.Single(Assert.Single(content.Shapes).Crops!);
        Assert.NotNull(crop.Area);
        Assert.Null(pictures.Pictures[PictureCollector.NumberOf(crop.Mark)].Fallback);
        Assert.Equal(2, Marks(Text(content))); // the cut and the picture
    }

    [Fact]
    public void NotGrouped_EachShapeIsCutAlone_AndThePictureStaysAPicture()
    {
        using var dir = new TempDir();
        var path = dir.Combine("diagram.docx");
        DocxFactory.CreateWithShapes(path, [new DocPage(["diagram"],
            [DocShape.InParagraph("rect", 0.2, 0.1, 0, 10), DocShape.InParagraph("rect", 0.2, 0.1, 200, 10), DocShape.InParagraph("picture", 0.1, 0.05, 130, 20)])]);

        var content = DocxReader.ReadContent(path, pictures: new PictureCollector(cutShapes: true, groupShapes: false));

        Assert.Equal(2, Assert.Single(content.Shapes).Crops!.Count);
        Assert.Equal(3, Marks(Text(content))); // two cuts and the picture
    }

    [Fact]
    public void ACutPlacedOnThePage_HasSixPointsOfRoom()
    {
        using var dir = new TempDir();
        var path = dir.Combine("diagram.docx");
        DocxFactory.CreateWithShapes(path, [new DocPage(["diagram"], [new DocShape("rect", 0.2, 0.1, XPoints: 100, YPoints: 200)])]);

        var content = DocxReader.ReadContent(path, pictures: new PictureCollector(cutShapes: true));

        var area = Assert.Single(Assert.Single(content.Shapes).Crops!).Area!;
        Assert.Equal(94, area.Left * PageWidthPoints, 1);
        Assert.Equal(0.2 * PageWidthPoints + 12, area.Width * PageWidthPoints, 1);
    }

    [Theory]
    [InlineData(50, 50)]
    [InlineData(0, 0)]
    [InlineData(-1, PictureCollector.DefaultGroupGapPoints)]
    [InlineData(double.NaN, PictureCollector.DefaultGroupGapPoints)]
    [InlineData(10000, PictureCollector.DefaultGroupGapPoints)]
    public void TheGapOfTheShapesOfASlide_IsTakenFromTheSettings_WhenItMakesSense(double given, double taken) =>
        Assert.Equal(taken, new PictureCollector(groupGapPoints: given).GroupGapPoints);

    [LibreOfficeFact]
    public async Task ADiagramPlacedFromItsParagraph_IsFoundInThePdf_AndCutOutAsOnePicture()
    {
        using var dir = new TempDir();
        var source = dir.Combine("in", "diagram.docx");
        DocxFactory.CreateWithShapes(source, [new DocPage(["text above the diagram", "text below"],
            [DocShape.InParagraph("rect", 0.2, 0.1, 0, 30), DocShape.InParagraph("roundRect", 0.2, 0.1, 200, 30), DocShape.InParagraph("picture", 0.1, 0.05, 130, 40)])]);
        var options = Options();
        options.ExtractShapes = true;
        options.ExtractPictures = true;

        var result = await RunAsync(dir, Request(dir.Combine("out"), options, source));
        var output = Assert.Single(result.Documents).OutputFolder;
        var files = Directory.GetFiles(Path.Combine(output, PictureFiles.Folder), "*.png");
        var markdown = File.ReadAllText(Path.Combine(output, "diagram.md"));

        // One picture: the cut, which has the picture in it (the picture itself is not written).
        var file = Assert.Single(files);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(markdown, @"pictures/page-\d{3}-\d+\.png"));
        using var image = new System.Drawing.Bitmap(file);
        var widthPoints = image.Width * 72.0 / options.Dpi;
        var heightPoints = image.Height * 72.0 / options.Dpi;
        Assert.InRange(widthPoints, 0.85 * (200 + 0.2 * PageWidthPoints + 12), 1.15 * (200 + 0.2 * PageWidthPoints + 12));
        Assert.InRange(heightPoints, 0.75 * (0.1 * 842 + 12), 1.5 * (0.1 * 842 + 12));
    }
}
