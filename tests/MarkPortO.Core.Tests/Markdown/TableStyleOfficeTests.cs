// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 umineko73

using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Markdown;
using MarkPortO.Core.Ooxml;
using MarkPortO.Core.Tests.Fixtures;

namespace MarkPortO.Core.Tests.Markdown;

/// <summary>FR-160: the tables that the readers of PowerPoint, Excel and charts write go through the same styles as those of Word.</summary>
public class TableStyleOfficeTests
{
    [Fact]
    public void ThePowerPointTable_WithMergedCells_IsWrittenInEveryStyle()
    {
        using var dir = new TempDir();
        var path = dir.Combine("m.pptx");
        PptxFactory.Create(path, new SlideSpec("Merged", Table: [["Title", "<h>", "X"], ["A", "b", "c"], ["<v>", "d", ""]]));

        var markdown = PptxReader.Read(path, false).Single().Markdown;

        Assert.Contains("| A | b | c |\n| ^ | d |  |", MarkdownText.ResolveMarks(markdown, TableStyle.NotePm), StringComparison.Ordinal);
        Assert.Contains("| Title | Title | X |\n|---|---|---|\n| A | b | c |\n| A | d |  |", MarkdownText.ResolveMarks(markdown, TableStyle.Pipe), StringComparison.Ordinal);
        var html = MarkdownText.ResolveMarks(markdown, TableStyle.Html);
        Assert.Contains("<tr><th>Title</th><th>Title</th><th>X</th></tr>", html, StringComparison.Ordinal); // the header cannot be merged
        Assert.Contains("<tr><td rowspan=\"2\">A</td><td>b</td><td>c</td></tr>\n<tr><td>d</td><td></td></tr>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void TheExcelTable_WithAMergedHeader_IsAnHtmlTableWithNoHeader_AndTheFoldedColumns()
    {
        using var dir = new TempDir();
        var path = dir.Combine("x.xlsx");
        XlsxFactory.Create(path, new SheetSpec("S", [["Item", "", "Qty"], ["Paper", "", "10"]], Merges: ["A1:B1", "A2:B2"]));

        var markdown = XlsxReader.Read(path, false).Single().ToMarkdown();

        var pipe = MarkdownText.ResolveMarks(markdown, TableStyle.Pipe);
        Assert.Contains("| Item | Qty |", pipe, StringComparison.Ordinal);
        Assert.DoesNotContain("<", pipe, StringComparison.Ordinal);
        var html = MarkdownText.ResolveMarks(markdown, TableStyle.Html);
        Assert.Contains("<tr><td>Item</td><td>Qty</td></tr>", html, StringComparison.Ordinal);
        Assert.Contains("<td>Paper</td><td>10</td>", html, StringComparison.Ordinal);
        Assert.DoesNotContain(MarkdownText.MergedLeft, html, StringComparison.Ordinal);
    }

    [Fact]
    public void AChartTable_AfterItsHeading_IsAnOrdinaryTableInEveryStyle()
    {
        var text = "**Chart**\n\n" + MarkdownText.Table([["Year", "Sales"], ["2025", "10"], ["2026", "12"]]);

        Assert.Equal(MarkdownText.ResolveMarks(text), MarkdownText.ResolveMarks(text, TableStyle.Pipe));
        var html = MarkdownText.ResolveMarks(text, TableStyle.Html);
        Assert.StartsWith("**Chart**\n\n<table>", html, StringComparison.Ordinal);
        Assert.Contains("<tr><td>2026</td><td>12</td></tr>", html, StringComparison.Ordinal);
    }
}
