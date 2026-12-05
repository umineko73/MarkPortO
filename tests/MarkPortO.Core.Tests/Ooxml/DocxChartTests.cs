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
using MarkPortO.Core.Pipeline;
using MarkPortO.Core.Tests.Fixtures;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Writer;

namespace MarkPortO.Core.Tests.Ooxml;

/// <summary>The charts of a Word document: their values, their titles, and the pictures cut out of the page image.</summary>
public class DocxChartTests
{
    private static Paragraph ChartParagraph(MainDocumentPart main, string chartXml, double width = 200, double height = 100)
    {
        var part = main.AddNewPart<ChartPart>();
        part.ChartSpace = new DocumentFormat.OpenXml.Drawing.Charts.ChartSpace(chartXml);
        var id = main.GetIdOfPart(part);
        return new Paragraph("<w:p xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:r><w:drawing>"
            + "<wp:inline xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\">"
            + $"<wp:extent cx=\"{(long)(width * 12700)}\" cy=\"{(long)(height * 12700)}\"/><wp:docPr id=\"1\" name=\"c\"/>"
            + "<a:graphic xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/chart\">"
            + "<c:chart xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\""
            + $" r:id=\"{id}\"/></a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>");
    }

    private static DocxContent ReadTable(PictureCollector? pictures)
    {
        using var dir = new TempDir();
        var path = dir.Combine("a.docx");
        DocxFactory.CreatePaged(path, ["before"]);
        using (var document = WordprocessingDocument.Open(path, true))
        {
            var main = document.MainDocumentPart!;
            var table = new Table(
                new TableRow(new TableCell(new Paragraph(new Run(new Text("Figure 1"))))),
                new TableRow(new TableCell(ChartParagraph(main, XlsxReaderTests.BarChartXml))),
                new TableRow(new TableCell(new Paragraph(new Run(new Text("Source: us"))))));
            main.Document!.Body!.PrependChild(table);
        }

        return DocxReader.ReadContent(path, pictures: pictures);
    }

    [Fact]
    public void AChartInATableCell_IsWrittenAfterTheTable()
    {
        var blocks = ReadTable(null).Blocks;
        var at = blocks.ToList().FindIndex(b => b.Table is not null);
        Assert.StartsWith("#### Chart: Sales by year (bar)\n\n|  | Tokyo |", blocks[at + 1].Block.Markdown, StringComparison.Ordinal);
        Assert.Equal(1, blocks[at + 1].TableRow);
        Assert.Single(blocks, b => b.Block.Markdown.Contains("#### Chart", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AChart_HasAPictureBeforeItsValues_OnlyWhenShapesAreCutOut(bool cut)
    {
        var content = ReadTable(new PictureCollector(cutShapes: cut));
        Assert.Equal(cut ? 1 : 0, content.Charts.Count);
        if (!cut)
        {
            return;
        }

        var chart = content.Charts[0];
        var at = content.Blocks.ToList().FindIndex(b => ReferenceEquals(b.Block, chart.Picture));
        Assert.Same(chart.Values, content.Blocks[at + 1].Block);
        Assert.Equal((200.0, 100.0), (chart.WidthPoints, chart.HeightPoints));
        Assert.True(chart.Picture.IsChartPicture);
    }

    /// <summary>Without chart pictures (for RAG), a chart is only its values, also when shapes are cut out.</summary>
    [Fact]
    public void WithoutChartPictures_AChartIsOnlyItsValues()
    {
        var content = ReadTable(new PictureCollector(cutShapes: true, chartPictures: false));

        Assert.Empty(content.Charts);
        Assert.DoesNotContain(content.Blocks, b => b.Block.IsChartPicture);
        Assert.Contains(content.Blocks, b => b.Block.Markdown.Contains("Tokyo", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("<c:title><c:overlay val=\"0\"/></c:title><c:autoTitleDeleted val=\"0\"/>", "Tokyo")]
    [InlineData("<c:title><c:overlay val=\"0\"/></c:title>", "Tokyo")]
    [InlineData("<c:title><c:overlay val=\"0\"/></c:title><c:autoTitleDeleted val=\"1\"/>", "(untitled)")]
    [InlineData("<c:autoTitleDeleted val=\"0\"/>", "(untitled)")] // it shows no title
    public void AnAutomaticTitle_IsTheNameOfTheOnlySeries(string title, string expected)
    {
        var from = XlsxReaderTests.BarChartXml.IndexOf("<c:title>", StringComparison.Ordinal);
        var to = XlsxReaderTests.BarChartXml.IndexOf("</c:title>", StringComparison.Ordinal) + "</c:title>".Length;
        using var dir = new TempDir();
        var path = dir.Combine("a.docx");
        DocxFactory.CreatePaged(path, ["before"]);
        using (var document = WordprocessingDocument.Open(path, true))
        {
            var main = document.MainDocumentPart!;
            main.Document!.Body!.PrependChild(ChartParagraph(main,
                XlsxReaderTests.BarChartXml[..from] + title + XlsxReaderTests.BarChartXml[to..]));
        }

        Assert.Contains(DocxReader.Read(path), b => b.Block.Markdown.StartsWith($"#### Chart: {expected} (bar)", StringComparison.Ordinal));
    }

    // The frames (left, top) of 200 x 100 points on a page; the paragraph of each chart; whether each is found, and which frame it is.
    [Theory]
    [InlineData("50,50", "0", "0")]
    [InlineData("50,50 50,300", "0 1", "0 1")] // one below the other
    [InlineData("50,50 300,50", "0 0", "0 1")] // in a row
    [InlineData("50,50 50,300 300,300", "0 1 1", "0 1 2")] // the two of one paragraph are in a row
    [InlineData("50,50 50,300 300,300", "0 1 2", "- - -")] // it can be columns
    [InlineData("50,50 50,300 300,50 300,300", "0 1 2 3", "- - - -")] // columns
    [InlineData("50,50 50,300", "0", "-")] // more frames than charts
    [InlineData("50,50", "0 1", "- -")] // fewer
    [InlineData("", "0", "-")]
    public void ACharts_PictureIsCutOut_OnlyWhereItsFrameIsSure(string frames, string hosts, string expected)
    {
        var builder = new PdfDocumentBuilder();
        var page = builder.AddPage(600, 800);
        var places = frames.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(f => f.Split(',').Select(double.Parse).ToArray()).ToList();
        foreach (var place in places)
        {
            page.DrawRectangle(new PdfPoint(place[0], 800 - place[1] - 100), 200, 100, 1);
        }

        var pictures = new PictureCollector(cutShapes: true);
        var blocks = new List<DocxBlock>();
        var charts = new List<DocxChart>();
        for (var i = 0; i < 4; i++)
        {
            blocks.Add(new DocxBlock(new Block { Markdown = "t", PageIndex = 1 }, "text " + i));
        }

        foreach (var host in hosts.Split(' ').Select(int.Parse))
        {
            charts.Add(new DocxChart(pictures.AddShape(null), new Block(), new Block(), new DocxShapes(host, []), 200, 100, Inline: true));
        }

        using var dir = new TempDir();
        var path = dir.Combine("a.pdf");
        File.WriteAllBytes(path, builder.Build());
        DocxChartPlacer.Run(new DocumentRecord { OutputFolder = dir.Combine("out"), SourcePath = path }, pictures,
            new DocxContent(blocks, []) { Charts = charts }, [1, 1, 1, 1], path, 1);

        var found = charts.Select(c => pictures.Pictures[PictureCollector.NumberOf(c.Mark)].Area is { } area
            ? places.FindIndex(p => Math.Abs(area.Left * 600 - p[0]) < 3 && Math.Abs(area.Top * 800 - p[1]) < 3).ToString() : "-");
        Assert.Equal(expected, string.Join(' ', found));
    }

    [Theory]
    [InlineData(80, 30, 80)] // a title over the top edge
    [InlineData(60, 40, 100)] // a row that only touches it
    public void ABoxOverTheEdgeOfAChart_IsNotCutThrough(double boxTop, double boxHeight, double expectedTop)
    {
        var builder = new PdfDocumentBuilder();
        var page = builder.AddPage(600, 800);
        page.DrawRectangle(new PdfPoint(50, 600), 200, 100, 1);
        page.DrawRectangle(new PdfPoint(100, 800 - boxTop - boxHeight), 80, boxHeight, 1);
        var pictures = new PictureCollector(cutShapes: true);
        var chart = new DocxChart(pictures.AddShape(null), new Block(), new Block(), new DocxShapes(0, []), 200, 100, Inline: true);
        using var dir = new TempDir();
        var path = dir.Combine("a.pdf");
        File.WriteAllBytes(path, builder.Build());
        DocxChartPlacer.Run(new DocumentRecord { OutputFolder = dir.Combine("out"), SourcePath = path }, pictures,
            new DocxContent([new DocxBlock(new Block { PageIndex = 1 }, "text")], []) { Charts = [chart] }, [1], path, 1);
        Assert.InRange(pictures.Pictures[0].Area!.Top * 800, expectedTop - 3, expectedTop + 1);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public void ThePictureOfAChartWithValues_IsNotReadInStep3(bool hasValues, int read)
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(dir.Combine("pictures"));
        File.WriteAllBytes(dir.Combine("pictures", "page-1-1.png"), [1]);
        var document = new DocumentRecord { OutputFolder = dir.Combine(), Kind = DocumentKind.Docx, Step3Mode = Step3Mode.Supplement };
        document.Blocks.Add(new Block { Markdown = "![](pictures/page-1-1.png)", PageIndex = 1, IsChartPicture = hasValues });
        document.Blocks.Add(new Block { Markdown = new string('a', 2000), PageIndex = 1 });
        var plan = ReadingPlanner.For(document, new PageRecord { Index = 1 }, [1, 1]);
        Assert.Equal(read, plan.Pictures.Count);
    }
}
