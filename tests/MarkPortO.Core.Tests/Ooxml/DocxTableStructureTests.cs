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

using System.Text;
using DocumentFormat.OpenXml.Packaging;
using MarkPortO.Core.Ooxml;

namespace MarkPortO.Core.Tests.Ooxml;

/// <summary>The rows and the cells of a Word table that are not directly in it, and the columns a row leaves out.</summary>
public class DocxTableStructureTests
{
    private const string W = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";

    private static string Cell(string text) => $"<w:tc><w:p><w:r><w:t>{text}</w:t></w:r></w:p></w:tc>";

    private static string Row(string cells, string properties = "") =>
        $"<w:tr>{(properties.Length > 0 ? $"<w:trPr>{properties}</w:trPr>" : string.Empty)}{cells}</w:tr>";

    // A content control (w:sdt) around a row or a cell.
    private static string Control(string content) =>
        $"<w:sdt><w:sdtPr><w:alias w:val=\"field\"/></w:sdtPr><w:sdtContent>{content}</w:sdtContent></w:sdt>";

    private static string Table(string rows) =>
        $"<w:tbl><w:tblPr><w:tblW w:w=\"0\" w:type=\"auto\"/></w:tblPr><w:tblGrid><w:gridCol w:w=\"3000\"/><w:gridCol w:w=\"3000\"/>"
        + $"<w:gridCol w:w=\"3000\"/></w:tblGrid>{rows}</w:tbl>";

    // The Markdown of the table that is read from a body of one table.
    private static string Read(string body)
    {
        var path = Path.Combine(Path.GetTempPath(), "markporto-table-" + Guid.NewGuid().ToString("N") + ".docx");
        try
        {
            using (var document = WordprocessingDocument.Create(path, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
            {
                var main = document.AddMainDocumentPart();
                using var data = new MemoryStream(Encoding.UTF8.GetBytes($"<w:document {W}><w:body>{body}</w:body></w:document>"));
                main.FeedData(data);
            }

            return Assert.Single(DocxReader.Read(path)).Block.Markdown;
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ARowInAContentControl_IsRead()
    {
        var markdown = Read(Table(Row(Cell("A1") + Cell("B1") + Cell("C1"))
            + Control(Row(Cell("A2") + Cell("B2") + Cell("C2")))));

        Assert.Equal("|  |  |  |\n|---|---|---|\n| A1 | B1 | C1 |\n| A2 | B2 | C2 |", markdown);
    }

    [Fact]
    public void ACellInAContentControl_IsReadInItsColumn()
    {
        var markdown = Read(Table(Row(Cell("A1") + Cell("B1") + Cell("C1"))
            + Row(Control(Cell("A2")) + Cell("B2") + Cell("C2"))));

        Assert.Equal("|  |  |  |\n|---|---|---|\n| A1 | B1 | C1 |\n| A2 | B2 | C2 |", markdown);
    }

    [Fact]
    public void ARowAndACellInCustomXml_AreRead()
    {
        var markdown = Read(Table(Row(Cell("A1") + Cell("B1") + Cell("C1"))
            + "<w:customXml w:element=\"line\">" + Row("<w:customXml w:element=\"item\">" + Cell("A2") + "</w:customXml>"
                + Cell("B2") + Cell("C2")) + "</w:customXml>"));

        Assert.Equal("|  |  |  |\n|---|---|---|\n| A1 | B1 | C1 |\n| A2 | B2 | C2 |", markdown);
    }

    [Fact]
    public void ARowThatStartsOrEndsLater_KeepsItsCellsInTheirColumns()
    {
        var markdown = Read(Table(Row(Cell("A1") + Cell("B1") + Cell("C1"))
            + Row(Cell("B2") + Cell("C2"), "<w:gridBefore w:val=\"1\"/>")
            + Row(Cell("A3"), "<w:gridAfter w:val=\"2\"/>")));

        Assert.Equal("|  |  |  |\n|---|---|---|\n| A1 | B1 | C1 |\n|  | B2 | C2 |\n| A3 |  |  |", markdown);
    }

    [Fact]
    public void ATableInACellWithARowInAContentControl_IsReadWhole()
    {
        var inner = "<w:tbl>" + Row(Cell("x1") + Cell("y1")) + Control(Row(Cell("x2") + Cell("y2"))) + "</w:tbl>";
        var markdown = Read(Table(Row($"<w:tc>{inner}<w:p/></w:tc>" + Cell("B1") + Cell("C1"))));

        Assert.Equal("|  |  |  |\n|---|---|---|\n| x1 ｜ y1<br>x2 ｜ y2 | B1 | C1 |", markdown);
    }
}
