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

using System.Text.Json;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Math;
using MarkPortO.Core.Ooxml;

namespace MarkPortO.Core.Tests.Ooxml;

/// <summary>
/// FR-200: every structure, and the places where two pieces meet (runs, structures, symbols), written as LaTeX and checked for what a
/// string comparison cannot see: a control word that swallowed the letter after it. With <c>MARKPORTO_LATEX_DUMP</c> set to a path the
/// LaTeX is written there as JSON, for <c>tools/latex-check/check.mjs</c>, which has KaTeX and MathJax read it (they are not a dependency
/// of the app or of the tests).
/// </summary>
public class OmmlLatexCorpusTests
{
    private const string Ns = "xmlns:m=\"http://schemas.openxmlformats.org/officeDocument/2006/math\"";

    private static string R(string text, string properties = "") =>
        $"<m:r>{(properties.Length > 0 ? "<m:rPr>" + properties + "</m:rPr>" : string.Empty)}<m:t xml:space=\"preserve\">{text}</m:t></m:r>";

    private static string F(string n, string d, string type = "") =>
        $"<m:f>{(type.Length > 0 ? $"<m:fPr><m:type m:val=\"{type}\"/></m:fPr>" : string.Empty)}<m:num>{n}</m:num><m:den>{d}</m:den></m:f>";

    private static string D(string inner, string open = "", string close = "", string sep = "")
    {
        var properties = (open.Length > 0 ? $"<m:begChr m:val=\"{open}\"/>" : string.Empty)
            + (close.Length > 0 ? $"<m:endChr m:val=\"{close}\"/>" : string.Empty)
            + (sep.Length > 0 ? $"<m:sepChr m:val=\"{sep}\"/>" : string.Empty);
        return $"<m:d>{(properties.Length > 0 ? "<m:dPr>" + properties + "</m:dPr>" : string.Empty)}{inner}</m:d>";
    }

    private static string E(string x) => $"<m:e>{x}</m:e>";

    private static string Sup(string b, string s) => $"<m:sSup><m:e>{b}</m:e><m:sup>{s}</m:sup></m:sSup>";

    private static string Sub(string b, string s) => $"<m:sSub><m:e>{b}</m:e><m:sub>{s}</m:sub></m:sSub>";

    private static string Nary(string chr, string lo, string hi, string body, string loc = "") =>
        $"<m:nary><m:naryPr><m:chr m:val=\"{chr}\"/>{(loc.Length > 0 ? $"<m:limLoc m:val=\"{loc}\"/>" : string.Empty)}</m:naryPr><m:sub>{lo}</m:sub><m:sup>{hi}</m:sup><m:e>{body}</m:e></m:nary>";

    private static string Matrix(string[][] rows) =>
        "<m:m>" + string.Concat(rows.Select(r => "<m:mr>" + string.Concat(r.Select(c => E(R(c)))) + "</m:mr>")) + "</m:m>";

    private static string Fn(string name, string body) =>
        $"<m:func><m:fName>{R(name, "<m:sty m:val=\"p\"/>")}</m:fName><m:e>{body}</m:e></m:func>";

    /// <summary>The cases: a name and the inner XML of an <c>m:oMath</c>.</summary>
    internal static IReadOnlyList<(string Name, string Xml)> Cases { get; } =
    [
        // the places where two pieces meet
        ("run-symbol-then-run-letter", R("α") + R("x")),
        ("run-symbol-then-letters-in-one-run", R("αx")),
        ("run-symbol-then-run-digit", R("α") + R("2")),
        ("run-two-symbols", R("α") + R("β")),
        ("run-infinity-then-letter", R("∞") + R("n")),
        ("run-text-then-symbol", R("x") + R("π")),
        ("run-leq-then-letter", R("a≤b")),
        ("run-pm-then-letter", R("a±b")),
        ("run-times-then-letter", R("a×b")),
        ("run-arrow-then-letter", R("x→y")),
        ("run-mathbb-then-letter", R("ℝx")),
        ("run-ascii-vert", R("|") + R("a")),
        ("run-ascii-tilde", R("~") + R("a")),
        ("run-ascii-star", R("*") + R("a")),
        ("run-ascii-backslash-then-letter", R("\\") + R("a")),
        ("run-lt-gt-then-letter", R("&lt;") + R("a") + R("&gt;") + R("b")),
        ("run-japanese-between-symbols", R("α") + R("速度") + R("β")),
        ("run-nor-after-symbol", R("α") + R("if", "<m:nor/>")),
        ("run-style-after-symbol", R("α") + R("d", "<m:sty m:val=\"p\"/>") + R("x")),
        ("run-style-before-symbol", R("d", "<m:sty m:val=\"p\"/>") + R("α")),
        ("delimiter-angle-then-letter", D(E(R("a")), "⟨", "⟩") + R("x")),
        ("delimiter-vert-then-letter", D(E(R("a")), "|", "|") + R("x")),
        ("delimiter-double-vert-then-letter", D(E(R("a")), "‖", "‖") + R("x")),
        ("delimiter-ceil-floor-then-letter", D(E(R("a")), "⌈", "⌉") + D(E(R("b")), "⌊", "⌋") + R("x")),
        ("delimiter-angle-opens-with-letter", D(E(R("x")), "⟨", "⟩")),
        ("delimiter-then-delimiter", D(E(R("a")), "⟨", "⟩") + D(E(R("b")), "⟨", "⟩")),
        ("structure-sum-then-letter", Nary("∑", R("i=1"), R("n"), R("a"), "undOvr") + R("x")),
        ("structure-sum-no-limits-then-letter", $"<m:nary><m:naryPr><m:chr m:val=\"∑\"/><m:subHide m:val=\"1\"/><m:supHide m:val=\"1\"/></m:naryPr><m:sub/><m:sup/><m:e>{R("a")}</m:e></m:nary>"),
        ("structure-integral-then-letter", Nary("∫", R("0"), R("1"), R("f")) + R("dx")),
        ("structure-fraction-then-symbol-then-letter", F(R("a"), R("b")) + R("α") + R("x")),
        ("structure-sup-of-symbol", Sup(R("α"), R("2")) + R("x")),
        ("structure-sub-of-symbol", Sub(R("α"), R("i")) + R("x")),
        ("structure-sup-with-symbol-then-letter", Sup(R("x"), R("α") + R("y"))),
        ("structure-subsup", $"<m:sSubSup><m:e>{R("x")}</m:e><m:sub>{R("α")}</m:sub><m:sup>{R("β")}{R("y")}</m:sup></m:sSubSup>"),
        ("structure-sup-then-letter", Sup(R("x"), R("2")) + R("y")),
        ("structure-radical-then-letter", $"<m:rad><m:radPr><m:degHide m:val=\"1\"/></m:radPr><m:deg/><m:e>{R("x")}</m:e></m:rad>" + R("y")),
        ("structure-accent-then-letter", $"<m:acc><m:e>{R("x")}</m:e></m:acc>" + R("y")),
        ("structure-function-then-letter", Fn("sin", R("x")) + R("y")),
        ("structure-function-symbol-argument", Fn("sin", R("α"))),
        ("structure-function-lim", $"<m:func><m:fName><m:limLow><m:e>{R("lim", "<m:sty m:val=\"p\"/>")}</m:e><m:lim>{R("x")}{R("→")}{R("∞")}</m:lim></m:limLow></m:fName><m:e>{R("f")}</m:e></m:func>"),
        ("structure-matrix-then-letter", Matrix([["a", "b"], ["c", "d"]]) + R("x")),
        ("structure-matrix-symbols", Matrix([["α", "β"], ["γ", "δ"]])),

        // one case for each structure
        ("fraction", F(R("a"), R("b"))),
        ("fraction-linear", F(R("a"), R("b"), "lin")),
        ("fraction-skewed", F(R("a"), R("b"), "skw")),
        ("fraction-no-bar", F(R("n"), R("k"), "noBar")),
        ("superscript", Sup(R("x"), R("2"))),
        ("subscript", Sub(R("x"), R("i"))),
        ("sub-and-superscript", $"<m:sSubSup><m:e>{R("x")}</m:e><m:sub>{R("i")}</m:sub><m:sup>{R("2")}</m:sup></m:sSubSup>"),
        ("pre-script", $"<m:sPre><m:sub>{R("a")}</m:sub><m:sup>{R("b")}</m:sup><m:e>{R("C")}</m:e></m:sPre>"),
        ("radical", $"<m:rad><m:radPr><m:degHide m:val=\"1\"/></m:radPr><m:deg/><m:e>{R("x")}</m:e></m:rad>"),
        ("radical-with-degree", $"<m:rad><m:deg>{R("3")}</m:deg><m:e>{R("x")}</m:e></m:rad>"),
        ("sum-limits-above-below", Nary("∑", R("i=1"), R("n"), R("a"), "undOvr")),
        ("sum-limits-at-the-side", Nary("∑", R("i=1"), R("n"), R("a"), "subSup")),
        ("integral", Nary("∫", R("0"), R("1"), R("f(x)dx"), "subSup")),
        ("product", Nary("∏", R("k=1"), R("n"), R("k"), "undOvr")),
        ("double-integral", Nary("∬", R("D"), string.Empty, R("f"), "subSup")),
        ("contour-integral", Nary("∮", R("C"), string.Empty, R("f"), "subSup")),
        ("union", Nary("⋃", R("i"), string.Empty, R("A"), "undOvr")),
        ("parentheses", D(E(R("a+b")))),
        ("brackets", D(E(R("a")), "[", "]")),
        ("braces-left-only", D(E(R("a")), "{", "")),
        ("absolute-value", D(E(R("a")), "|", "|")),
        ("norm", D(E(R("a")), "‖", "‖")),
        ("separators-comma", D(E(R("a")) + E(R("b")), "(", ")", ",")),
        ("separators-bar", D(E(R("a")) + E(R("b")))),
        ("separators-vert", D(E(R("a")) + E(R("b")), "(", ")", "|")),
        ("matrix", Matrix([["a", "b"], ["c", "d"]])),
        ("matrix-parentheses", D(E(Matrix([["a", "b"], ["c", "d"]])))),
        ("matrix-brackets", D(E(Matrix([["a", "b"], ["c", "d"]])), "[", "]")),
        ("matrix-braces", D(E(Matrix([["a", "b"], ["c", "d"]])), "{", "}")),
        ("matrix-determinant", D(E(Matrix([["a", "b"], ["c", "d"]])), "|", "|")),
        ("matrix-angle", D(E(Matrix([["a", "b"], ["c", "d"]])), "⟨", "⟩")),
        ("binomial", D(E(F(R("n"), R("k"), "noBar")))),
        ("equation-array-aligned", $"<m:eqArr><m:e>{R("x")}{R("=1", "<m:aln/>")}</m:e><m:e>{R("y")}{R("=2", "<m:aln/>")}</m:e></m:eqArr>"),
        ("equation-array-centred", $"<m:eqArr><m:e>{R("a")}</m:e><m:e>{R("b")}</m:e></m:eqArr>"),
        ("accent-hat", $"<m:acc><m:e>{R("x")}</m:e></m:acc>"),
        ("accent-vec", $"<m:acc><m:accPr><m:chr m:val=\"⃗\"/></m:accPr><m:e>{R("v")}</m:e></m:acc>"),
        ("accent-tilde", $"<m:acc><m:accPr><m:chr m:val=\"̃\"/></m:accPr><m:e>{R("x")}</m:e></m:acc>"),
        ("accent-dot", $"<m:acc><m:accPr><m:chr m:val=\"̇\"/></m:accPr><m:e>{R("x")}</m:e></m:acc>"),
        ("accent-bar", $"<m:acc><m:accPr><m:chr m:val=\"̄\"/></m:accPr><m:e>{R("x")}</m:e></m:acc>"),
        ("overline", $"<m:bar><m:barPr><m:pos m:val=\"top\"/></m:barPr><m:e>{R("x")}</m:e></m:bar>"),
        ("underline", $"<m:bar><m:barPr><m:pos m:val=\"bot\"/></m:barPr><m:e>{R("x")}</m:e></m:bar>"),
        ("underbrace", $"<m:groupChr><m:e>{R("a+b")}</m:e></m:groupChr>"),
        ("overbrace", $"<m:groupChr><m:groupChrPr><m:chr m:val=\"⏞\"/><m:pos m:val=\"top\"/></m:groupChrPr><m:e>{R("a+b")}</m:e></m:groupChr>"),
        ("function-sin", Fn("sin", R("x"))),
        ("function-log", Fn("log", R("x"))),
        ("function-unknown-name", Fn("sgn", R("x"))),
        ("limit-below", $"<m:limLow><m:e>{R("a")}</m:e><m:lim>{R("k")}</m:lim></m:limLow>"),
        ("limit-above", $"<m:limUpp><m:e>{R("a")}</m:e><m:lim>{R("k")}</m:lim></m:limUpp>"),
        ("border-box", $"<m:borderBox><m:e>{R("x")}</m:e></m:borderBox>"),
        ("box", $"<m:box><m:e>{R("x")}</m:e></m:box>"),
        ("phantom", $"<m:phant><m:phantPr><m:show m:val=\"0\"/></m:phantPr><m:e>{R("x")}</m:e></m:phant>"),

        // nested
        ("quadratic-formula", R("x=") + F(R("−b±") + $"<m:rad><m:radPr><m:degHide m:val=\"1\"/></m:radPr><m:deg/><m:e>{Sup(R("b"), R("2"))}{R("−4ac")}</m:e></m:rad>", R("2a"))),
        ("nested-fractions", F(F(R("a"), R("b")), F(R("c"), F(R("d"), R("e"))))),
        ("sum-of-fractions-with-scripts", Nary("∑", R("n=0"), R("∞"), F(Sup(R("x"), R("n")), R("n!")), "undOvr")),
        ("exponent-of-exponent", Sup(R("e"), Sup(R("x"), Sup(R("y"), R("2"))))),
        ("integral-of-sqrt", Nary("∫", R("−∞"), R("∞"), $"<m:rad><m:radPr><m:degHide m:val=\"1\"/></m:radPr><m:deg/><m:e>{R("x")}</m:e></m:rad>{R("dx")}", "subSup")),
        ("matrix-of-fractions", $"<m:m><m:mr>{E(F(R("a"), R("b")))}{E(R("c"))}</m:mr><m:mr>{E(R("d"))}{E(Sup(R("e"), R("2")))}</m:mr></m:m>"),
        ("delimiter-in-delimiter", D(E(D(E(R("a")), "[", "]") + R("+") + D(E(R("b")), "{", "}")))),
        ("function-of-fraction", Fn("cos", F(R("π"), R("2")))),
        ("greek-and-relations", R("α+β≤γ≠δ≈ε∈ζ⊂η")),
        ("derivative", F(R("d"), R("dx")) + D(E(R("f(x)")))),

        // escapes
        ("escape-specials", R("a_b%c#d&amp;e{f}g$h^i~j\\k&lt;l&gt;m|n*o")),
        ("escape-in-text-mode", R("50% &amp; {more} #1 $5 a_b", "<m:nor/>")),
        ("escape-braces-alone", R("{x}")),
        ("escape-percent-then-letter", R("%") + R("a")),
        ("escape-hash-then-letter", R("#") + R("a")),

        // text, Unicode and styles
        ("japanese-text", R("x=速度×時間")),
        ("japanese-in-script", Sup(R("x"), R("最大"))),
        ("japanese-nor", R("単位：", "<m:nor/>") + R("m")),
        ("accented-letter", R("é")),
        ("emoji", R("😀")),
        ("style-roman", R("d", "<m:sty m:val=\"p\"/>")),
        ("style-bold", R("v", "<m:sty m:val=\"b\"/>")),
        ("style-bold-italic", R("v", "<m:sty m:val=\"bi\"/>")),
        ("script-double-struck", R("R", "<m:scr m:val=\"double-struck\"/>")),
        ("script-calligraphic", R("L", "<m:scr m:val=\"script\"/>")),
        ("script-fraktur", R("g", "<m:scr m:val=\"fraktur\"/>")),
        ("script-sans-serif", R("S", "<m:scr m:val=\"sans-serif\"/>")),
        ("script-monospace", R("T", "<m:scr m:val=\"monospace\"/>")),
        ("blackboard-letters", R("ℝℕℤℚℂ")),
        ("operators", R("a−b·c÷d")),
        ("dots", R("a…b⋯c")),
        ("degree", R("90°")),
    ];

    private static string? Latex(string xml) => OmmlLatex.Of(new OfficeMath($"<m:oMath {Ns}>{xml}</m:oMath>"));

    [Fact]
    public void EveryCase_IsWrittenAsLaTeX_WithoutAControlWordThatSwallowsTheNextLetter()
    {
        // every control word of the output is a command that the writer knows: one that swallowed a letter is not (\alphax)
        var known = KnownCommands();
        var results = new List<(string Name, string Latex)>();
        foreach (var (name, xml) in Cases)
        {
            var latex = Latex(xml);
            Assert.True(latex is not null, name + ": no LaTeX");
            foreach (Match command in Regex.Matches(Regex.Replace(latex, @"\\\\", string.Empty), @"\\([A-Za-z]+)"))
            {
                Assert.True(known.Contains(command.Groups[1].Value), name + ": \\" + command.Groups[1].Value + " in " + latex);
            }
            Assert.DoesNotContain('\n', latex);
            Assert.DoesNotContain('|', latex);
            results.Add((name, latex));
        }

        if (Environment.GetEnvironmentVariable("MARKPORTO_LATEX_DUMP") is { Length: > 0 } path)
        {
            File.WriteAllText(path, JsonSerializer.Serialize(results.Select(r => new { name = r.Name, latex = r.Latex })));
        }
    }

    /// <summary>The control words that the writer can write: the ones of its tables and of its structures.</summary>
    private static HashSet<string> KnownCommands() =>
    [
        "alpha", "beta", "gamma", "delta", "epsilon", "zeta", "eta", "theta", "pi", "infty", "pm", "mp", "times", "le", "ge", "ne", "in",
        "rightarrow", "leftarrow", "vert", "Vert", "rangle", "langle", "rceil", "lceil", "rfloor", "lfloor", "sim", "lt", "gt", "ast",
        "ldots", "cdots", "cdot", "div", "approx", "subset", "supset", "backslash", "mathbb", "mathcal", "mathfrak", "mathsf", "mathtt",
        "mathrm", "mathbf", "boldsymbol", "text", "textbackslash", "textasciicircum", "textasciitilde", "textbar", "textless",
        "textgreater", "frac", "genfrac", "sqrt", "sum", "prod", "int", "iint", "iiint", "oint", "bigcup", "bigcap", "limits", "nolimits",
        "left", "right", "middle", "begin", "end", "hat", "tilde", "bar", "dot", "ddot", "dddot", "vec", "acute", "grave", "breve", "check",
        "overline", "underline", "overbrace", "underbrace", "sin", "cos", "tan", "log", "ln", "exp", "lim", "operatorname", "mathop", "binom", "varepsilon", "varphi", "vartheta",
        "underset", "overset", "boxed", "phantom", "circ", "partial", "nabla", "Delta", "Sigma", "Omega", "mu", "lambda", "sigma", "omega",
        "phi", "psi", "rho", "tau", "kappa", "nu", "xi", "chi", "to", "mapsto", "Rightarrow", "Leftarrow", "Leftrightarrow",
        "leftrightarrow", "uparrow", "downarrow", "longrightarrow", "vdots", "ddots", "therefore", "forall", "exists", "cup", "cap",
        "emptyset", "notin", "ni", "propto", "equiv", "cong", "leq", "geq", "neq", "prime", "angle", "perp", "parallel", "mid",
    ];

    [Theory]
    [InlineData("run-symbol-then-run-letter", "\\alpha x")]
    [InlineData("run-symbol-then-letters-in-one-run", "\\alpha x")]
    [InlineData("run-symbol-then-run-digit", "\\alpha2")]
    [InlineData("run-two-symbols", "\\alpha\\beta")]
    [InlineData("run-infinity-then-letter", "\\infty n")]
    [InlineData("delimiter-angle-then-letter", "\\left\\langle a\\right\\rangle x")]
    [InlineData("delimiter-vert-then-letter", "\\left\\vert a\\right\\vert x")]
    [InlineData("structure-sum-then-letter", "\\sum\\limits_{i=1}^{n}{a}x")]
    [InlineData("structure-function-then-letter", "\\sin{x}y")]
    [InlineData("structure-sup-of-symbol", "\\alpha^{2}x")]
    [InlineData("structure-sub-of-symbol", "\\alpha_{i}x")]
    [InlineData("structure-sup-with-symbol-then-letter", "x^{\\alpha y}")]
    [InlineData("run-ascii-vert", "\\vert a")]
    [InlineData("escape-percent-then-letter", "\\%a")]
    public void TheBoundaries_AreWrittenAsTheyAre(string name, string expected) =>
        Assert.Equal(expected, Latex(Cases.Single(c => c.Name == name).Xml));
}
