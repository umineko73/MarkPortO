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

using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Markdown;
using MarkPortO.Core.Ooxml;
using MarkPortO.Core.Tests.Fixtures;
using TStyle = MarkPortO.Core.Jobs.Models.TableStyle;
using M = DocumentFormat.OpenXml.Math;

namespace MarkPortO.Core.Tests.Markdown;

/// <summary>FR-200: the equations of Word and PowerPoint as LaTeX, where they are written (specs/007-latex-math).</summary>
public class MathLatexTests
{
    private const string Ns = "xmlns:m=\"http://schemas.openxmlformats.org/officeDocument/2006/math\"";

    private static string R(string text) => $"<m:r><m:t xml:space=\"preserve\">{text}</m:t></m:r>";

    private static M.OfficeMath Fraction() => new(
        $"<m:oMath {Ns}>{R("y=")}<m:f><m:num>{R("a")}</m:num><m:den>{R("b")}</m:den></m:f></m:oMath>");

    private static M.OfficeMath Unsupported() => new($"<m:oMath {Ns}><m:unknownThing><m:e>{R("x")}</m:e></m:unknownThing></m:oMath>");

    private static string[] ReadDocx(Action<Body> fill)
    {
        using var dir = new TempDir();
        var path = dir.Combine("math.docx");
        using (var document = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            var body = new Body();
            fill(body);
            main.Document = new Document(body);
        }

        return [.. DocxReader.Read(path).Select(b => b.Block.Markdown)];
    }

    private static string Text(string raw) => MarkdownText.ResolveMarks(raw);

    private static string Latex(string raw) => MarkdownText.ResolveMarks(raw, TStyle.NotePm, MathStyle.Latex);

    [Fact]
    public void AnHtmlTable_PreservesTheBackslashesOfALatexSet()
    {
        var raw = Assert.Single(ReadDocx(b => b.Append(new Table(new TableRow(new TableCell(new Paragraph(
            new M.OfficeMath($"<m:oMath {Ns}>{R("{x}")}</m:oMath>"))))))));

        var html = MarkdownText.ResolveMarks(raw, TStyle.Html, MathStyle.Latex);
        Assert.Contains("$\\{x\\}$", html);
    }

    private static string Matrix2() =>
        $"<m:oMath {Ns}><m:m><m:mr><m:e>{R("a")}</m:e><m:e>{R("b")}</m:e></m:mr><m:mr><m:e>{R("c")}</m:e><m:e>{R("d")}</m:e></m:mr></m:m></m:oMath>";

    [Fact]
    public void ATableOfAnyStyle_KeepsTheLatexAsItIs_AndTheEscapesOfPlainTextAsTheyWere()
    {
        // a cell with a matrix (\\ and &), a cell with a set (\{ \}), a cell with an underscore and a percent, a cell with a dollar of the
        // text, a cell with escapes of the text that are Markdown (an asterisk and a bracket)
        var cell = (string text) => new TableCell(new Paragraph(new Run(new DocumentFormat.OpenXml.Wordprocessing.Text(text))));
        var table = new Table(
            new TableRow(cell("matrix"), cell("set"), cell("under"), cell("text")),
            new TableRow(
                new TableCell(new Paragraph(new M.OfficeMath(Matrix2()))),
                new TableCell(new Paragraph(new M.OfficeMath($"<m:oMath {Ns}>{R("{x|x>0}")}</m:oMath>"))),
                new TableCell(new Paragraph(new M.OfficeMath($"<m:oMath {Ns}>{R("a_b%c#d")}</m:oMath>"))),
                new TableCell(new Paragraph(new Run(new DocumentFormat.OpenXml.Wordprocessing.Text("$5 *bold* [x] a_b"))))));
        var raw = Assert.Single(ReadDocx(b => b.Append(table)));

        const string matrix = "$\\begin{matrix} a & b \\\\ c & d \\end{matrix}$";
        const string set = "$\\{x\\vert x\\gt 0\\}$";
        const string under = "$a\\_b\\%c\\#d$";

        var html = MarkdownText.ResolveMarks(raw, TStyle.Html, MathStyle.Latex);
        Assert.Contains(matrix.Replace("&", "&amp;"), html, StringComparison.Ordinal); // HTML needs &amp; and nothing else
        Assert.Contains(set, html, StringComparison.Ordinal);
        Assert.Contains(under, html, StringComparison.Ordinal);
        Assert.Contains("\\$5 *bold* [x] a_b", html, StringComparison.Ordinal); // the dollar of the text stays \$; the rest is text

        var pipe = MarkdownText.ResolveMarks(raw, TStyle.Pipe, MathStyle.Latex);
        Assert.Contains(matrix, pipe, StringComparison.Ordinal);
        Assert.Contains(set, pipe, StringComparison.Ordinal);
        Assert.Contains(under, pipe, StringComparison.Ordinal);
        Assert.Contains("\\$5", pipe, StringComparison.Ordinal);

        var notePm = Latex(raw);
        Assert.Contains(matrix, notePm, StringComparison.Ordinal);
        Assert.Contains(set, notePm, StringComparison.Ordinal);

        // no mark is left in any style
        Assert.All(new[] { html, pipe, notePm }, text => Assert.False(MathText.HasMarks(text) || text.Any(c => c is >= '\uE010' and <= '\uE017')));

        // the text style: as every earlier version wrote it
        var text = MarkdownText.ResolveMarks(raw, TStyle.Html, MathStyle.Text);
        Assert.DoesNotContain("$\\", text, StringComparison.Ordinal);
        Assert.Contains("$5 *bold* [x] a_b", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\\begin", text, StringComparison.Ordinal); // the text of the equation only: no LaTeX, no mark
        Assert.DoesNotContain(text, c => c is >= '' and <= '');
    }

    [Fact]
    public void AnHtmlTableWithoutEquations_IsTheSameWhateverTheMathStyle()
    {
        var table = new Table(
            new TableRow(new TableCell(new Paragraph(new Run(new DocumentFormat.OpenXml.Wordprocessing.Text("a \\{b\\} <c> & d_e")))),
                new TableCell(new Paragraph(new Run(new DocumentFormat.OpenXml.Wordprocessing.Text("2"))))));
        var raw = Assert.Single(ReadDocx(b => b.Append(table)));

        Assert.Equal(MarkdownText.ResolveMarks(raw, TStyle.Html, MathStyle.Text), MarkdownText.ResolveMarks(raw, TStyle.Html, MathStyle.Latex));
    }

    [Fact]
    public void AnInlineEquation_IsALineOfText_ByDefault_AndLaTeXBetweenDollars_WhenAsked()
    {
        var raw = Assert.Single(ReadDocx(b => b.Append(new Paragraph(
            new Run(new DocumentFormat.OpenXml.Wordprocessing.Text("速度 ") { Space = DocumentFormat.OpenXml.SpaceProcessingModeValues.Preserve }),
            Fraction(),
            new Run(new DocumentFormat.OpenXml.Wordprocessing.Text(" です"))))));

        Assert.Equal("速度 y=a/b です", Text(raw));
        Assert.Equal("速度 $y=\\frac{a}{b}$ です", Latex(raw));
    }

    [Fact]
    public void AnEquationOnALineOfItsOwn_IsDisplay_OnlyWhenItWasAloneInItsParagraph()
    {
        var raw = ReadDocx(b =>
        {
            b.Append(new Paragraph(new M.Paragraph(Fraction())));
            b.Append(new Paragraph(Fraction())); // an inline equation that is the whole paragraph is not a display equation
        });

        Assert.Equal(["y=a/b", "y=a/b"], raw.Select(Text));
        Assert.Equal(["$$y=\\frac{a}{b}$$", "$y=\\frac{a}{b}$"], raw.Select(Latex));
    }

    [Fact]
    public void ADollarOfTheText_IsKeptAsItWas_ByDefault_AndEscaped_InLaTeX()
    {
        var raw = Assert.Single(ReadDocx(b => b.Append(new Paragraph(
            new Run(new DocumentFormat.OpenXml.Wordprocessing.Text("価格は$5と$10、式は ") { Space = DocumentFormat.OpenXml.SpaceProcessingModeValues.Preserve }),
            Fraction()))));

        Assert.Equal("価格は$5と$10、式は y=a/b", Text(raw));
        Assert.Equal("価格は\\$5と\\$10、式は $y=\\frac{a}{b}$", Latex(raw));
    }

    [Fact]
    public void ADocumentWithoutEquations_IsTheSameInBothStyles_AndADollarIsNotChangedByTheTextStyle()
    {
        var raw = ReadDocx(b =>
        {
            b.Append(new Paragraph(new Run(new DocumentFormat.OpenXml.Wordprocessing.Text("plain text"))));
            b.Append(new Paragraph(new Run(new DocumentFormat.OpenXml.Wordprocessing.Text("$100"))));
        });

        Assert.Equal(["plain text", "$100"], raw.Select(Text));
        Assert.Equal("plain text", Latex(raw[0]));
    }

    [Fact]
    public void AnEquationThatCannotBeWritten_StaysItsText_InLaTeX_AndIsCounted()
    {
        var raw = Assert.Single(ReadDocx(b => b.Append(new Paragraph(Unsupported(), Fraction()))));

        Assert.Equal("xy=a/b", Text(raw));
        // the one without LaTeX is its text (a $ in it is escaped), the other is LaTeX
        Assert.Equal("x$y=\\frac{a}{b}$", Latex(raw));
        Assert.Equal(1, MathText.FallbackCount(raw));
        Assert.True(MathText.HasLatex(raw));
    }

    [Fact]
    public void AnEquationAtTheStartOfALine_IsEscapedLikeTheLineOfTextOfEveryEarlierVersion()
    {
        // "1. " at the start of a line would be a list item: the text style escapes it, as before
        var raw = Assert.Single(ReadDocx(b => b.Append(new Paragraph(
            new Run(new DocumentFormat.OpenXml.Wordprocessing.Text("1. ") { Space = DocumentFormat.OpenXml.SpaceProcessingModeValues.Preserve }), Fraction()))));
        Assert.StartsWith("1\\.", Text(MarkdownText.Escape(raw)), StringComparison.Ordinal);

        // an equation of "1. " is the same
        var equation = new M.OfficeMath($"<m:oMath {Ns}>{R("1. a")}</m:oMath>");
        var start = Assert.Single(ReadDocx(b => b.Append(new Paragraph(equation))));
        var escaped = MarkdownText.Escape(start);
        Assert.Equal("1\\. a", Text(escaped));
        Assert.Equal("$1. a$", Latex(escaped)); // LaTeX starts with $: not a list item
    }

    [Fact]
    public void AnEquationInATableCell_KeepsTheTable_InEveryStyleOfTable()
    {
        var table = new Table(
            new TableRow(new TableCell(new Paragraph(new Run(new DocumentFormat.OpenXml.Wordprocessing.Text("式")))),
                new TableCell(new Paragraph(new Run(new DocumentFormat.OpenXml.Wordprocessing.Text("値")))))
            , new TableRow(new TableCell(new Paragraph(Fraction())),
                new TableCell(new Paragraph(new Run(new DocumentFormat.OpenXml.Wordprocessing.Text("$1"))))));
        var raw = Assert.Single(ReadDocx(b => b.Append(table)));

        var pipe = MarkdownText.ResolveMarks(raw, TStyle.Pipe, MathStyle.Latex);
        Assert.Contains("$y=\\frac{a}{b}$", pipe, StringComparison.Ordinal);
        Assert.Contains("\\$1", pipe, StringComparison.Ordinal);
        Assert.All(pipe.Split('\n', StringSplitOptions.RemoveEmptyEntries), line => Assert.StartsWith("|", line, StringComparison.Ordinal));

        var html = MarkdownText.ResolveMarks(raw, TStyle.Html, MathStyle.Latex);
        Assert.Contains("<table", html, StringComparison.Ordinal);
        Assert.Contains("$y=\\frac{a}{b}$", html, StringComparison.Ordinal);

        var notePm = Latex(raw);
        Assert.Contains("$y=\\frac{a}{b}$", notePm, StringComparison.Ordinal);

        // the text style is what it always was
        Assert.Contains("y=a/b", MarkdownText.ResolveMarks(raw, TStyle.Pipe, MathStyle.Text), StringComparison.Ordinal);
        Assert.Contains("$1", MarkdownText.ResolveMarks(raw, TStyle.Pipe, MathStyle.Text), StringComparison.Ordinal);
    }

    [Fact]
    public void ThePlainTextThatPagesAreFoundBy_HasNoMarksAndNoLaTeX()
    {
        using var dir = new TempDir();
        var path = dir.Combine("math.docx");
        using (var document = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            main.Document = new Document(new Body(new Paragraph(
                new Run(new DocumentFormat.OpenXml.Wordprocessing.Text("cost $5 ") { Space = DocumentFormat.OpenXml.SpaceProcessingModeValues.Preserve }), Fraction())));
        }

        var block = Assert.Single(DocxReader.Read(path));
        Assert.Equal("cost $5 y=ab", block.SearchText); // as before: the text of the runs of the equation
        Assert.False(MathText.HasMarks(block.SearchText));
    }

    [Fact]
    public void ACodeRun_KeepsItsDollar()
    {
        Assert.Equal("a $ b", Text(MathText.Dollar("a $ b")));
        Assert.Equal("a \\$ b", Latex(MathText.Dollar("a $ b")));
    }

    [Fact]
    public void AStrayMark_IsRemoved_AndNothingElseIsChanged()
    {
        Assert.Equal("ab", Latex("ab"));
        Assert.Equal("ab", Text("ab"));
        Assert.Equal("text with $ and \\ and ^", Latex("text with  and \\ and ^").Replace("\\$", "$"));
    }

    [Fact]
    public void TheLaTeXStyle_IsOnlyForWordAndPowerPoint_WithoutAnExtractor_AndOnlyWhenReadWithTheMarks()
    {
        DocumentRecord Doc(DocumentKind kind, bool read, string? extractor = null) => new()
        {
            Kind = kind,
            MathStyle = MathStyle.Latex,
            MathRead = read,
            Extractor = extractor,
        };

        Assert.Equal(MathStyle.Latex, MarkdownRenderer.MathStyleOf(Doc(DocumentKind.Docx, true)));
        Assert.Equal(MathStyle.Latex, MarkdownRenderer.MathStyleOf(Doc(DocumentKind.Pptx, true)));
        Assert.Equal(MathStyle.Text, MarkdownRenderer.MathStyleOf(Doc(DocumentKind.Xlsx, true)));
        Assert.Equal(MathStyle.Text, MarkdownRenderer.MathStyleOf(Doc(DocumentKind.Pdf, true)));
        Assert.Equal(MathStyle.Text, MarkdownRenderer.MathStyleOf(Doc(DocumentKind.Docx, false)));
        Assert.Equal(MathStyle.Text, MarkdownRenderer.MathStyleOf(Doc(DocumentKind.Docx, true, "markitdown")));
    }

    [Fact]
    public void TheWarnings_SayWhatStayedText_AndAnOldDocument_AndOnlyInTheLaTeXStyle()
    {
        var raw = MathText.Wrap(null, "x?y", display: false);
        var document = new DocumentRecord { Kind = DocumentKind.Docx, MathStyle = MathStyle.Latex, MathRead = true };
        document.Blocks.Add(new Block { Kind = BlockKind.Paragraph, Markdown = "a " + raw + " b" });

        MarkdownRenderer.MathWarnings(document);
        Assert.Single(document.Warnings, w => w.Code == MarkdownRenderer.MathFallbackWarning);

        // written again: not twice
        MarkdownRenderer.MathWarnings(document);
        Assert.Single(document.Warnings, w => w.Code == MarkdownRenderer.MathFallbackWarning);

        // an old document (read before the marks) is said to be read again
        document.MathRead = false;
        MarkdownRenderer.MathWarnings(document);
        Assert.DoesNotContain(document.Warnings, w => w.Code == MarkdownRenderer.MathFallbackWarning);
        Assert.Single(document.Warnings, w => w.Code == MarkdownRenderer.MathNeedsReadWarning);

        // the text style: no warning
        document.MathStyle = MathStyle.Text;
        MarkdownRenderer.MathWarnings(document);
        Assert.DoesNotContain(document.Warnings, w => w.Code is MarkdownRenderer.MathFallbackWarning or MarkdownRenderer.MathNeedsReadWarning);
    }
}
