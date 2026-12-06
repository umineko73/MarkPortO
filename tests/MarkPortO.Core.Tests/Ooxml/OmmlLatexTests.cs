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

using DocumentFormat.OpenXml.Math;
using MarkPortO.Core.Ooxml;

namespace MarkPortO.Core.Tests.Ooxml;

/// <summary>FR-200: an equation of Word (OMML) as LaTeX, structure by structure (specs/007-latex-math).</summary>
public class OmmlLatexTests
{
    private const string Ns = "xmlns:m=\"http://schemas.openxmlformats.org/officeDocument/2006/math\"";

    private static string R(string text, string properties = "") =>
        $"<m:r>{(properties.Length > 0 ? "<m:rPr>" + properties + "</m:rPr>" : string.Empty)}<m:t xml:space=\"preserve\">{text}</m:t></m:r>";

    private static string? Latex(string inner) => OmmlLatex.Of(new OfficeMath($"<m:oMath {Ns}>{inner}</m:oMath>"));

    [Fact]
    public void ASymbolInOneRun_DoesNotAbsorbTheFollowingRunIntoItsCommand()
    {
        var latex = Latex(R("α") + R("x"));
        Assert.NotNull(latex);
        Assert.Contains("\\alpha", latex);
        Assert.DoesNotContain("\\alphax", latex);
    }

    [Fact]
    public void AClosingDelimiter_DoesNotAbsorbTheFollowingVariable()
    {
        var latex = Latex($"<m:d><m:dPr><m:begChr m:val=\"⟨\"/><m:endChr m:val=\"⟩\"/></m:dPr><m:e>{R("a")}</m:e></m:d>" + R("x"));
        Assert.NotNull(latex);
        Assert.Contains("\\rangle", latex);
        Assert.DoesNotContain("\\ranglex", latex);
    }

    [Fact]
    public void AFraction_IsFrac_AndTheOtherKindsAreTheirOwn()
    {
        Assert.Equal("\\frac{a}{b}", Latex($"<m:f><m:num>{R("a")}</m:num><m:den>{R("b")}</m:den></m:f>"));
        Assert.Equal("{a}/{b}", Latex($"<m:f><m:fPr><m:type m:val=\"lin\"/></m:fPr><m:num>{R("a")}</m:num><m:den>{R("b")}</m:den></m:f>"));
        Assert.Equal("\\genfrac{}{}{0pt}{}{n}{k}",
            Latex($"<m:f><m:fPr><m:type m:val=\"noBar\"/></m:fPr><m:num>{R("n")}</m:num><m:den>{R("k")}</m:den></m:f>"));
    }

    [Fact]
    public void Scripts_KeepWhichIsAboveAndWhichIsBelow_AndAGroupedBaseIsBraced()
    {
        Assert.Equal("x^{2}", Latex($"<m:sSup><m:e>{R("x")}</m:e><m:sup>{R("2")}</m:sup></m:sSup>"));
        Assert.Equal("x_{i}", Latex($"<m:sSub><m:e>{R("x")}</m:e><m:sub>{R("i")}</m:sub></m:sSub>"));
        Assert.Equal("x_{i}^{2}", Latex($"<m:sSubSup><m:e>{R("x")}</m:e><m:sub>{R("i")}</m:sub><m:sup>{R("2")}</m:sup></m:sSubSup>"));
        Assert.Equal("{}_{a}^{b}C", Latex($"<m:sPre><m:sub>{R("a")}</m:sub><m:sup>{R("b")}</m:sup><m:e>{R("C")}</m:e></m:sPre>"));
        // the base of a script that is more than one thing is a group: (x+1)^2 is not x+(1^2)
        Assert.Equal("{x+1}^{2}", Latex($"<m:sSup><m:e>{R("x+1")}</m:e><m:sup>{R("2")}</m:sup></m:sSup>"));
        // a script of a script
        Assert.Equal("x^{y^{2}}", Latex($"<m:sSup><m:e>{R("x")}</m:e><m:sup><m:sSup><m:e>{R("y")}</m:e><m:sup>{R("2")}</m:sup></m:sSup></m:sup></m:sSup>"));
    }

    [Fact]
    public void ARoot_HasItsDegree_OrNot()
    {
        Assert.Equal("\\sqrt{x}", Latex($"<m:rad><m:radPr><m:degHide m:val=\"1\"/></m:radPr><m:deg/><m:e>{R("x")}</m:e></m:rad>"));
        Assert.Equal("\\sqrt[3]{x}", Latex($"<m:rad><m:deg>{R("3")}</m:deg><m:e>{R("x")}</m:e></m:rad>"));
        Assert.Equal("\\sqrt{x}", Latex($"<m:rad><m:deg/><m:e>{R("x")}</m:e></m:rad>"));
    }

    [Fact]
    public void ASumAndAnIntegral_HaveTheirLimits_InTheirPlaces()
    {
        Assert.Equal("\\sum\\limits_{i=1}^{n}{a_i}".Replace("a_i", "a"),
            Latex($"<m:nary><m:naryPr><m:chr m:val=\"∑\"/><m:limLoc m:val=\"undOvr\"/></m:naryPr><m:sub>{R("i=1")}</m:sub><m:sup>{R("n")}</m:sup><m:e>{R("a")}</m:e></m:nary>"));
        Assert.Equal("\\int\\nolimits_{0}^{1}{f}",
            Latex($"<m:nary><m:naryPr><m:limLoc m:val=\"subSup\"/></m:naryPr><m:sub>{R("0")}</m:sub><m:sup>{R("1")}</m:sup><m:e>{R("f")}</m:e></m:nary>"));
        // no limits: no limit written
        Assert.Equal("\\int{f}", Latex($"<m:nary><m:naryPr><m:subHide m:val=\"1\"/><m:supHide m:val=\"1\"/></m:naryPr><m:sub/><m:sup/><m:e>{R("f")}</m:e></m:nary>"));
        // only a lower limit
        Assert.Equal("\\prod\\nolimits_{k}{k}",
            Latex($"<m:nary><m:naryPr><m:chr m:val=\"∏\"/><m:supHide m:val=\"1\"/></m:naryPr><m:sub>{R("k")}</m:sub><m:sup/><m:e>{R("k")}</m:e></m:nary>"));
    }

    [Fact]
    public void Delimiters_AreLeftAndRight_WithTheirSeparators_AndAnEmptySideIsADot()
    {
        Assert.Equal("\\left(a\\right)", Latex($"<m:d><m:e>{R("a")}</m:e></m:d>"));
        Assert.Equal("\\left[a\\right]", Latex($"<m:d><m:dPr><m:begChr m:val=\"[\"/><m:endChr m:val=\"]\"/></m:dPr><m:e>{R("a")}</m:e></m:d>"));
        Assert.Equal("\\left\\{a\\right.", Latex($"<m:d><m:dPr><m:begChr m:val=\"{{\"/><m:endChr m:val=\"\"/></m:dPr><m:e>{R("a")}</m:e></m:d>"));
        Assert.Equal("\\left\\vert a\\right\\vert", Latex($"<m:d><m:dPr><m:begChr m:val=\"|\"/><m:endChr m:val=\"|\"/></m:dPr><m:e>{R("a")}</m:e></m:d>"));
        Assert.Equal("\\left(a, b\\right)",
            Latex($"<m:d><m:dPr><m:sepChr m:val=\",\"/></m:dPr><m:e>{R("a")}</m:e><m:e>{R("b")}</m:e></m:d>"));
        // no separator written: the one of the standard (a vertical bar, ISO/IEC 29500-1 22.1.2.95)
        Assert.Equal("\\left(a \\middle\\vert b\\right)", Latex($"<m:d><m:e>{R("a")}</m:e><m:e>{R("b")}</m:e></m:d>"));
    }

    [Fact]
    public void AMatrix_IsAnEnvironment_AndItsBracketsChooseWhichOne()
    {
        const string matrix = "<m:m><m:mr><m:e>[0]</m:e><m:e>[1]</m:e></m:mr><m:mr><m:e>[2]</m:e><m:e>[3]</m:e></m:mr></m:m>";
        var body = matrix.Replace("[0]", R("a")).Replace("[1]", R("b")).Replace("[2]", R("c")).Replace("[3]", R("d"));
        Assert.Equal("\\begin{matrix} a & b \\\\ c & d \\end{matrix}", Latex(body));
        Assert.Equal("\\begin{pmatrix} a & b \\\\ c & d \\end{pmatrix}", Latex($"<m:d><m:e>{body}</m:e></m:d>"));
        Assert.Equal("\\begin{bmatrix} a & b \\\\ c & d \\end{bmatrix}",
            Latex($"<m:d><m:dPr><m:begChr m:val=\"[\"/><m:endChr m:val=\"]\"/></m:dPr><m:e>{body}</m:e></m:d>"));
        Assert.Equal("\\begin{vmatrix} a & b \\\\ c & d \\end{vmatrix}",
            Latex($"<m:d><m:dPr><m:begChr m:val=\"|\"/><m:endChr m:val=\"|\"/></m:dPr><m:e>{body}</m:e></m:d>"));
        // brackets that are none of these: the matrix between \left and \right
        Assert.Equal("\\left\\langle \\begin{matrix} a & b \\\\ c & d \\end{matrix}\\right\\rangle",
            Latex($"<m:d><m:dPr><m:begChr m:val=\"⟨\"/><m:endChr m:val=\"⟩\"/></m:dPr><m:e>{body}</m:e></m:d>"));
    }

    [Fact]
    public void ABinomial_IsBinom()
    {
        Assert.Equal("\\binom{n}{k}",
            Latex($"<m:d><m:e><m:f><m:fPr><m:type m:val=\"noBar\"/></m:fPr><m:num>{R("n")}</m:num><m:den>{R("k")}</m:den></m:f></m:e></m:d>"));
    }

    [Fact]
    public void AnArrayOfEquations_IsAlignedAtItsPoints_OrCentred()
    {
        Assert.Equal("\\begin{aligned} x&=1 \\\\ y&=2 \\end{aligned}",
            Latex($"<m:eqArr><m:e>{R("x")}{R("=1", "<m:aln/>").Replace("<m:t xml:space=\"preserve\">=1", "<m:t xml:space=\"preserve\">=1")}</m:e><m:e>{R("y")}{R("=2", "<m:aln/>")}</m:e></m:eqArr>"));
        Assert.Equal("\\begin{gathered} a \\\\ b \\end{gathered}", Latex($"<m:eqArr><m:e>{R("a")}</m:e><m:e>{R("b")}</m:e></m:eqArr>"));
    }

    [Fact]
    public void AccentsBarsAndGroups_KeepTheirKind()
    {
        Assert.Equal("\\hat{x}", Latex($"<m:acc><m:e>{R("x")}</m:e></m:acc>"));
        Assert.Equal("\\vec{v}", Latex($"<m:acc><m:accPr><m:chr m:val=\"⃗\"/></m:accPr><m:e>{R("v")}</m:e></m:acc>"));
        Assert.Equal("\\tilde{x}", Latex($"<m:acc><m:accPr><m:chr m:val=\"̃\"/></m:accPr><m:e>{R("x")}</m:e></m:acc>"));
        Assert.Equal("\\overline{x}", Latex($"<m:bar><m:barPr><m:pos m:val=\"top\"/></m:barPr><m:e>{R("x")}</m:e></m:bar>"));
        Assert.Equal("\\underline{x}", Latex($"<m:bar><m:barPr><m:pos m:val=\"bot\"/></m:barPr><m:e>{R("x")}</m:e></m:bar>"));
        Assert.Equal("\\underbrace{a+b}", Latex($"<m:groupChr><m:e>{R("a+b")}</m:e></m:groupChr>"));
        Assert.Equal("\\overbrace{a+b}",
            Latex($"<m:groupChr><m:groupChrPr><m:chr m:val=\"⏞\"/><m:pos m:val=\"top\"/></m:groupChrPr><m:e>{R("a+b")}</m:e></m:groupChr>"));
    }

    [Fact]
    public void Functions_AreOperators_AndALimitHasItsLimitBelow()
    {
        Assert.Equal("\\sin{x}", Latex($"<m:func><m:fName>{R("sin", "<m:sty m:val=\"p\"/>")}</m:fName><m:e>{R("x")}</m:e></m:func>"));
        Assert.Equal("\\operatorname{sgn}{x}", Latex($"<m:func><m:fName>{R("sgn", "<m:sty m:val=\"p\"/>")}</m:fName><m:e>{R("x")}</m:e></m:func>"));
        Assert.Equal("\\lim\\limits_{x\\rightarrow0}{f}",
            Latex($"<m:func><m:fName><m:limLow><m:e>{R("lim", "<m:sty m:val=\"p\"/>")}</m:e><m:lim>{R("x")}{R("→")}{R("0")}</m:lim></m:limLow></m:fName><m:e>{R("f")}</m:e></m:func>"));
        Assert.Equal("\\underset{k}{a}", Latex($"<m:limLow><m:e>{R("a")}</m:e><m:lim>{R("k")}</m:lim></m:limLow>"));
        Assert.Equal("\\overset{k}{a}", Latex($"<m:limUpp><m:e>{R("a")}</m:e><m:lim>{R("k")}</m:lim></m:limUpp>"));
    }

    [Fact]
    public void BoxesAndPhantoms()
    {
        Assert.Equal("\\boxed{x}", Latex($"<m:borderBox><m:e>{R("x")}</m:e></m:borderBox>"));
        Assert.Equal("{x}", Latex($"<m:box><m:e>{R("x")}</m:e></m:box>"));
        Assert.Equal("\\phantom{x}", Latex($"<m:phant><m:phantPr><m:show m:val=\"0\"/></m:phantPr><m:e>{R("x")}</m:e></m:phant>"));
    }

    [Fact]
    public void TextIsEscaped_ForLaTeX()
    {
        // every character that LaTeX reads as something else is written as itself
        var latex = Latex(R("a_b%c#d&amp;e{f}g$h^i~j\\k&lt;l&gt;m|n*o"))!;
        Assert.Equal("a\\_b\\%c\\#d\\&e\\{f\\}g\\$h\\hat{}i\\sim j\\backslash k\\lt l\\gt m\\vert n\\ast o", latex);
        Assert.DoesNotContain('|', latex);
        Assert.DoesNotContain('\n', latex);
        // a backtick is not safe in a Markdown line: no LaTeX for it
        Assert.Null(Latex(R("a`b")));
    }

    [Fact]
    public void SymbolsAndLetters_AreCommands_AndJapaneseIsText()
    {
        Assert.Equal("\\alpha\\le\\infty", Latex(R("α≤∞"))); // a command is ended by the next backslash: no space is needed
        Assert.Equal("\\mathbb{R}\\in\\mathbb{N}", Latex(R("ℝ∈ℕ")));
        Assert.Equal("x=\\text{速度}", Latex(R("x=速度")));
        Assert.Equal("a-b", Latex(R("a−b")));
        // an emoji and an accented letter are kept
        Assert.Equal("\\text{é}", Latex(R("é")));
        Assert.Contains("😀", Latex(R("😀"))!, StringComparison.Ordinal);
    }

    [Fact]
    public void RunStyles_AreKept()
    {
        Assert.Equal("\\mathrm{d}", Latex(R("d", "<m:sty m:val=\"p\"/>")));
        Assert.Equal("\\mathbf{v}", Latex(R("v", "<m:sty m:val=\"b\"/>")));
        Assert.Equal("\\boldsymbol{v}", Latex(R("v", "<m:sty m:val=\"bi\"/>")));
        Assert.Equal("\\mathbb{R}", Latex(R("R", "<m:scr m:val=\"double-struck\"/>")));
        Assert.Equal("\\mathcal{L}", Latex(R("L", "<m:scr m:val=\"script\"/>")));
        Assert.Equal("\\text{if }x", Latex(R("if ", "<m:nor/>") + R("x")));
        Assert.Equal("\\text{50\\% \\& more}", Latex(R("50% &amp; more", "<m:nor/>")));
    }

    [Fact]
    public void WhatCannotBeWritten_IsNull_NotAGuess()
    {
        // an element that is not known
        Assert.Null(Latex($"<m:unknownThing><m:e>{R("x")}</m:e></m:unknownThing>"));
        // a box with a line through it, an accent without a command, a delimiter without a command, a group character that is not a brace
        Assert.Null(Latex($"<m:borderBox><m:borderBoxPr><m:strikeH m:val=\"1\"/></m:borderBoxPr><m:e>{R("x")}</m:e></m:borderBox>"));
        Assert.Null(Latex($"<m:acc><m:accPr><m:chr m:val=\"☺\"/></m:accPr><m:e>{R("x")}</m:e></m:acc>"));
        Assert.Null(Latex($"<m:d><m:dPr><m:begChr m:val=\"☺\"/></m:dPr><m:e>{R("x")}</m:e></m:d>"));
        Assert.Null(Latex($"<m:groupChr><m:groupChrPr><m:chr m:val=\"→\"/></m:groupChrPr><m:e>{R("x")}</m:e></m:groupChr>"));
        // a private character (a mark of MarkPortO, or a symbol font) in a run
        Assert.Null(Latex(R("ab")));
        // an empty equation
        Assert.Null(Latex(string.Empty));
        // nested without end
        var deep = R("x");
        for (var i = 0; i < 60; i++)
        {
            deep = $"<m:sSup><m:e>{deep}</m:e><m:sup>{R("2")}</m:sup></m:sSup>";
        }

        Assert.Null(Latex(deep));
    }

    [Fact]
    public void ANestedEquation_KeepsItsStructure()
    {
        // x = (-b ± √(b²-4ac)) / 2a
        var root = $"<m:rad><m:radPr><m:degHide m:val=\"1\"/></m:radPr><m:deg/><m:e><m:sSup><m:e>{R("b")}</m:e><m:sup>{R("2")}</m:sup></m:sSup>{R("−4ac")}</m:e></m:rad>";
        var latex = Latex($"{R("x=")}<m:f><m:num>{R("−b±")}{root}</m:num><m:den>{R("2a")}</m:den></m:f>");
        Assert.Equal("x=\\frac{-b\\pm\\sqrt{b^{2}-4ac}}{2a}", latex);
    }

    [Fact]
    public void AnEquationParagraph_OfOneEquation_IsThatEquation()
    {
        var latex = OmmlLatex.Of(new DocumentFormat.OpenXml.Math.Paragraph(
            $"<m:oMathPara {Ns}><m:oMath>{R("a=b")}</m:oMath></m:oMathPara>"));
        Assert.Equal("a=b", latex);
    }
}
