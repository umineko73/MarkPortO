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
using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;

namespace MarkPortO.Core.Ooxml;

/// <summary>
/// An equation of Word (OMML, ISO/IEC 29500-1 chapter 22.1) as LaTeX (FR-200). Each structure is written as the structure that it is: a
/// fraction as <c>\frac</c>, a script as <c>_</c> and <c>^</c>, a root as <c>\sqrt</c>, an n-ary operator with its limits, delimiters as
/// <c>\left</c> and <c>\right</c>, a matrix as <c>matrix</c>, an accent, a bar, a group character, a function name, an array of equations.
/// Text is escaped for LaTeX. <b>It never guesses</b>: an element that is not in this list, or a character that LaTeX has no safe form
/// for, makes <see cref="Of"/> give <c>null</c>, and the caller keeps the line of text of <see cref="OmmlText"/> for the whole equation
/// (and says so). The LaTeX is on one line, has no <c>|</c> (a bar is <c>\vert</c>), and none of the characters that MarkPortO uses as
/// marks. An equation that is a picture is not read (there is no text in it).
/// </summary>
public static partial class OmmlLatex
{
    private const int MaxDepth = 48;

    private static readonly Dictionary<string, string> FunctionNames = new(StringComparer.Ordinal)
    {
        ["sin"] = "\\sin", ["cos"] = "\\cos", ["tan"] = "\\tan", ["cot"] = "\\cot", ["sec"] = "\\sec", ["csc"] = "\\csc",
        ["sinh"] = "\\sinh", ["cosh"] = "\\cosh", ["tanh"] = "\\tanh", ["coth"] = "\\coth", ["arcsin"] = "\\arcsin",
        ["arccos"] = "\\arccos", ["arctan"] = "\\arctan", ["log"] = "\\log", ["ln"] = "\\ln", ["lg"] = "\\lg", ["exp"] = "\\exp",
        ["lim"] = "\\lim", ["max"] = "\\max", ["min"] = "\\min", ["sup"] = "\\sup", ["inf"] = "\\inf", ["det"] = "\\det",
        ["gcd"] = "\\gcd", ["deg"] = "\\deg", ["dim"] = "\\dim", ["ker"] = "\\ker", ["arg"] = "\\arg", ["Pr"] = "\\Pr",
        ["hom"] = "\\hom", ["limsup"] = "\\limsup", ["liminf"] = "\\liminf", ["mod"] = "\\bmod",
    };

    // Operators whose limits stand under them.
    private static readonly HashSet<string> LimitOperators = new(StringComparer.Ordinal)
    {
        "lim", "max", "min", "sup", "inf", "det", "gcd", "Pr", "limsup", "liminf",
    };

    private static readonly Dictionary<char, string> NaryOperators = new()
    {
        ['∑'] = "\\sum", ['∏'] = "\\prod", ['∐'] = "\\coprod", ['∫'] = "\\int", ['∬'] = "\\iint", ['∭'] = "\\iiint", ['∮'] = "\\oint",
        ['⋃'] = "\\bigcup", ['⋂'] = "\\bigcap", ['⋁'] = "\\bigvee", ['⋀'] = "\\bigwedge", ['⨁'] = "\\bigoplus", ['⨂'] = "\\bigotimes",
    };

    private static readonly Dictionary<char, string> Symbols = new()
    {
        ['α'] = "\\alpha", ['β'] = "\\beta", ['γ'] = "\\gamma", ['δ'] = "\\delta", ['ε'] = "\\varepsilon", ['ϵ'] = "\\epsilon",
        ['ζ'] = "\\zeta", ['η'] = "\\eta", ['θ'] = "\\theta", ['ϑ'] = "\\vartheta", ['ι'] = "\\iota", ['κ'] = "\\kappa",
        ['λ'] = "\\lambda", ['μ'] = "\\mu", ['ν'] = "\\nu", ['ξ'] = "\\xi", ['π'] = "\\pi", ['ϖ'] = "\\varpi", ['ρ'] = "\\rho",
        ['ϱ'] = "\\varrho", ['σ'] = "\\sigma", ['ς'] = "\\varsigma", ['τ'] = "\\tau", ['υ'] = "\\upsilon", ['φ'] = "\\varphi",
        ['ϕ'] = "\\phi", ['χ'] = "\\chi", ['ψ'] = "\\psi", ['ω'] = "\\omega",
        ['Γ'] = "\\Gamma", ['Δ'] = "\\Delta", ['Θ'] = "\\Theta", ['Λ'] = "\\Lambda", ['Ξ'] = "\\Xi", ['Π'] = "\\Pi", ['Σ'] = "\\Sigma",
        ['Υ'] = "\\Upsilon", ['Φ'] = "\\Phi", ['Ψ'] = "\\Psi", ['Ω'] = "\\Omega",
        ['±'] = "\\pm", ['∓'] = "\\mp", ['×'] = "\\times", ['÷'] = "\\div", ['·'] = "\\cdot", ['⋅'] = "\\cdot", ['∗'] = "\\ast",
        ['∘'] = "\\circ", ['∙'] = "\\bullet", ['•'] = "\\bullet", ['−'] = "-", ['≤'] = "\\le", ['≥'] = "\\ge", ['≠'] = "\\ne",
        ['≈'] = "\\approx", ['≡'] = "\\equiv", ['∼'] = "\\sim", ['≃'] = "\\simeq", ['≅'] = "\\cong", ['∝'] = "\\propto",
        ['≪'] = "\\ll", ['≫'] = "\\gg", ['≺'] = "\\prec", ['≻'] = "\\succ", ['∈'] = "\\in", ['∉'] = "\\notin", ['∋'] = "\\ni",
        ['⊂'] = "\\subset", ['⊃'] = "\\supset", ['⊆'] = "\\subseteq", ['⊇'] = "\\supseteq", ['∪'] = "\\cup", ['∩'] = "\\cap",
        ['∖'] = "\\setminus", ['∅'] = "\\emptyset", ['∞'] = "\\infty", ['∂'] = "\\partial", ['∇'] = "\\nabla", ['∀'] = "\\forall",
        ['∃'] = "\\exists", ['¬'] = "\\neg", ['∧'] = "\\land", ['∨'] = "\\lor", ['⊕'] = "\\oplus", ['⊗'] = "\\otimes",
        ['⊥'] = "\\perp", ['∥'] = "\\parallel", ['∠'] = "\\angle", ['′'] = "{}^{\\prime}", ['″'] = "{}^{\\prime\\prime}",
        ['°'] = "{}^{\\circ}", ['←'] = "\\leftarrow", ['→'] = "\\rightarrow", ['↔'] = "\\leftrightarrow", ['⇐'] = "\\Leftarrow",
        ['⇒'] = "\\Rightarrow", ['⇔'] = "\\Leftrightarrow", ['↦'] = "\\mapsto", ['↑'] = "\\uparrow", ['↓'] = "\\downarrow",
        ['⟶'] = "\\longrightarrow", ['…'] = "\\ldots", ['⋯'] = "\\cdots", ['⋮'] = "\\vdots", ['⋱'] = "\\ddots", ['∴'] = "\\therefore",
        ['∵'] = "\\because", ['ℏ'] = "\\hbar", ['ℓ'] = "\\ell", ['ℝ'] = "\\mathbb{R}", ['ℕ'] = "\\mathbb{N}", ['ℤ'] = "\\mathbb{Z}",
        ['ℚ'] = "\\mathbb{Q}", ['ℂ'] = "\\mathbb{C}", ['ℜ'] = "\\Re", ['ℑ'] = "\\Im", ['ℵ'] = "\\aleph", ['⊤'] = "\\top",
        ['⊢'] = "\\vdash", ['⊨'] = "\\models", ['∣'] = "\\mid", ['√'] = "\\surd", ['∑'] = "\\sum", ['∏'] = "\\prod", ['∫'] = "\\int",
        ['⟨'] = "\\langle", ['⟩'] = "\\rangle", ['⌈'] = "\\lceil", ['⌉'] = "\\rceil", ['⌊'] = "\\lfloor", ['⌋'] = "\\rfloor",
        ['‖'] = "\\Vert",
    };

    private static readonly Dictionary<string, string> Accents = new(StringComparer.Ordinal)
    {
        ["̂"] = "\\hat", ["^"] = "\\hat", ["̃"] = "\\tilde", ["~"] = "\\tilde", ["̄"] = "\\bar", ["̅"] = "\\bar",
        ["¯"] = "\\bar", ["̇"] = "\\dot", ["˙"] = "\\dot", ["̈"] = "\\ddot", ["¨"] = "\\ddot", ["⃛"] = "\\dddot",
        ["⃗"] = "\\vec", ["→"] = "\\vec", ["́"] = "\\acute", ["´"] = "\\acute", ["̀"] = "\\grave", ["`"] = "\\grave",
        ["̆"] = "\\breve", ["˘"] = "\\breve", ["̌"] = "\\check", ["ˇ"] = "\\check",
    };

    /// <summary>The LaTeX of the equation (an <c>m:oMath</c>, or an <c>m:oMathPara</c> of one equation), or null when it cannot be written
    /// without losing a structure or a character.</summary>
    public static string? Of(OpenXmlElement math)
    {
        var run = new Run();
        string text;
        try
        {
            text = run.Sequence(math, 0);
        }
        catch (Unsupported)
        {
            return null;
        }

        text = text.Trim();
        return text.Length == 0 ? null : text;
    }

    private sealed class Unsupported : Exception;

    private sealed class Run
    {
        public string Sequence(OpenXmlElement element, int depth)
        {
            if (depth > MaxDepth)
            {
                throw new Unsupported();
            }

            var builder = new StringBuilder();
            foreach (var child in element.ChildElements)
            {
                Glue(builder, Node(child, depth + 1));
            }

            return builder.ToString();
        }

        /// <summary>
        /// Appends a piece of LaTeX after the pieces before it. A control word (<c>\alpha</c>, <c>\rangle</c>) ends at the first character
        /// that is not a letter, so a piece that starts with a letter after one would be read as a part of its name (<c>\alphax</c>): a
        /// space ends it. This is the one rule for every boundary between runs, structures and symbols.
        /// </summary>
        internal static void Glue(StringBuilder builder, string piece)
        {
            if (piece.Length > 0 && builder.Length > 0 && IsAsciiLetter(piece[0]) && EndsWithControlWord(builder))
            {
                builder.Append(' ');
            }

            builder.Append(piece);
        }

        private static bool IsAsciiLetter(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z';

        private static bool EndsWithControlWord(StringBuilder builder)
        {
            var i = builder.Length - 1;
            while (i >= 0 && IsAsciiLetter(builder[i]))
            {
                i--;
            }

            if (i == builder.Length - 1 || i < 0 || builder[i] != '\\')
            {
                return false;
            }

            var slashes = 0; // an odd run of backslashes ends in a control sequence; an even one is line breaks and escaped backslashes
            while (i >= 0 && builder[i] == '\\')
            {
                slashes++;
                i--;
            }

            return slashes % 2 == 1;
        }

        private string Part(OpenXmlElement element, string name, int depth) =>
            Child(element, name) is { } part ? Sequence(part, depth + 1).Trim() : string.Empty;

        private string Node(OpenXmlElement element, int depth)
        {
            if (depth > MaxDepth)
            {
                throw new Unsupported();
            }

            if (element.LocalName.EndsWith("Pr", StringComparison.Ordinal))
            {
                return string.Empty; // the properties are read where they apply
            }

            switch (element.LocalName)
            {
                case "oMath":
                case "e":
                case "num":
                case "den":
                case "sub":
                case "sup":
                case "deg":
                case "lim":
                case "fName":
                    return Sequence(element, depth);
                case "oMathPara":
                    return string.Join(" \\\\ ", element.ChildElements.Where(c => c.LocalName == "oMath").Select(c => Sequence(c, depth)));
                case "r":
                    return Text(element);
                case "f":
                    return Fraction(element, depth);
                case "sSup":
                    return Atom(Part(element, "e", depth)) + "^{" + Part(element, "sup", depth) + "}";
                case "sSub":
                    return Atom(Part(element, "e", depth)) + "_{" + Part(element, "sub", depth) + "}";
                case "sSubSup":
                    return Atom(Part(element, "e", depth)) + "_{" + Part(element, "sub", depth) + "}^{" + Part(element, "sup", depth) + "}";
                case "sPre":
                    return "{}_{" + Part(element, "sub", depth) + "}^{" + Part(element, "sup", depth) + "}" + Atom(Part(element, "e", depth));
                case "rad":
                    return Radical(element, depth);
                case "nary":
                    return Nary(element, depth);
                case "d":
                    return Delimiters(element, depth);
                case "m":
                    return Matrix(element, depth);
                case "eqArr":
                    return EquationArray(element, depth);
                case "acc":
                    return Accent(element, depth);
                case "bar":
                    return (Property(element, "barPr", "pos", "bot") == "top" ? "\\overline{" : "\\underline{")
                        + Part(element, "e", depth) + "}";
                case "groupChr":
                    return GroupCharacter(element, depth);
                case "limLow":
                    return Limit(element, depth, lower: true);
                case "limUpp":
                    return Limit(element, depth, lower: false);
                case "func":
                    return Function(element, depth);
                case "box":
                    return "{" + Part(element, "e", depth) + "}";
                case "phant":
                    return Phantom(element, depth);
                case "borderBox":
                    return BorderBox(element, depth);
                default:
                    throw new Unsupported();
            }
        }

        // ---- text ----------------------------------------------------------------------------------------------------------------

        private static string Text(OpenXmlElement run)
        {
            var properties = Child(run, "rPr");
            var plain = string.Concat(run.ChildElements.Where(c => c.LocalName == "t").Select(c => c.InnerText));
            if (plain.Length == 0)
            {
                return string.Empty;
            }

            var align = properties is not null && Child(properties, "aln") is { } aln && IsOn(aln) ? "&" : string.Empty;
            if (properties is not null && Child(properties, "nor") is { } nor && IsOn(nor))
            {
                return align + "\\text{" + TextMode(plain) + "}";
            }

            var body = MathMode(plain);
            var script = properties is null ? null : Value(Child(properties, "scr"));
            var style = properties is null ? null : Value(Child(properties, "sty"));
            body = script switch
            {
                "script" => "\\mathcal{" + body + "}",
                "fraktur" => "\\mathfrak{" + body + "}",
                "double-struck" => "\\mathbb{" + body + "}",
                "sans-serif" => "\\mathsf{" + body + "}",
                "monospace" => "\\mathtt{" + body + "}",
                _ => body,
            };
            body = style switch
            {
                "p" => "\\mathrm{" + body + "}",
                "b" => "\\mathbf{" + body + "}",
                "bi" => "\\boldsymbol{" + body + "}",
                _ => body,
            };
            return align + body;
        }

        private static string MathMode(string text)
        {
            var builder = new StringBuilder();
            var plainText = new StringBuilder(); // letters that have no command: one \text group
            void FlushText()
            {
                if (plainText.Length > 0)
                {
                    Glue(builder, "\\text{" + TextMode(plainText.ToString()) + "}");
                    plainText.Clear();
                }
            }

            foreach (var rune in text.EnumerateRunes())
            {
                var c = rune.Value;
                if (c <= 0x7F)
                {
                    FlushText();
                    Glue(builder, Ascii((char)c));
                }
                else if (c <= 0xFFFF && Symbols.TryGetValue((char)c, out var symbol))
                {
                    FlushText();
                    Glue(builder, symbol);
                }
                else if (Rune.IsLetter(rune) || Rune.IsNumber(rune) || Rune.IsWhiteSpace(rune))
                {
                    plainText.Append(rune.ToString());
                }
                else if (c is >= 0xE000 and <= 0xF8FF || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control
                    or UnicodeCategory.OtherNotAssigned or UnicodeCategory.Surrogate)
                {
                    throw new Unsupported(); // a private character (a mark of MarkPortO, or a symbol font) has no LaTeX
                }
                else
                {
                    FlushText();
                    Glue(builder, rune.ToString()); // a symbol that renderers read as it is
                }
            }

            FlushText();
            return builder.ToString();
        }

        private static string Ascii(char c) => c switch
        {
            '\\' => "\\backslash ",
            '{' => "\\{",
            '}' => "\\}",
            '$' => "\\$",
            '&' => "\\&",
            '#' => "\\#",
            '%' => "\\%",
            '_' => "\\_",
            '^' => "\\hat{}", // \^{} is an accent of the text mode (a warning of KaTeX and LaTeX); \textasciicircum is text mode only (MathJax)
            '~' => "\\sim ",
            '|' => "\\vert ",
            '<' => "\\lt ",
            '>' => "\\gt ",
            '*' => "\\ast ",
            '`' => throw new Unsupported(),
            '\n' or '\r' or '\t' => " ",
            _ when char.IsControl(c) => throw new Unsupported(),
            _ => c.ToString(),
        };

        private static string TextMode(string text)
        {
            var builder = new StringBuilder();
            foreach (var c in text)
            {
                builder.Append(c switch
                {
                    '\\' => "\\textbackslash{}",
                    '{' => "\\{",
                    '}' => "\\}",
                    '$' => "\\$",
                    '&' => "\\&",
                    '#' => "\\#",
                    '%' => "\\%",
                    '_' => "\\_",
                    '^' => "\\textasciicircum{}",
                    '~' => "\\textasciitilde{}",
                    '|' => "\\textbar{}",
                    '<' => "\\textless{}",
                    '>' => "\\textgreater{}",
                    '`' => throw new Unsupported(),
                    '\n' or '\r' or '\t' => " ",
                    _ when char.IsControl(c) || c is >= '' and <= '' => throw new Unsupported(),
                    _ => c.ToString(),
                });
            }

            return builder.ToString();
        }

        // ---- structures -----------------------------------------------------------------------------------------------------------

        private string Fraction(OpenXmlElement element, int depth)
        {
            var num = Part(element, "num", depth);
            var den = Part(element, "den", depth);
            return Property(element, "fPr", "type", "bar") switch
            {
                "bar" => "\\frac{" + num + "}{" + den + "}",
                "noBar" => "\\genfrac{}{}{0pt}{}{" + num + "}{" + den + "}",
                "skw" or "lin" => "{" + num + "}/{" + den + "}",
                _ => throw new Unsupported(),
            };
        }

        private string Radical(OpenXmlElement element, int depth)
        {
            var hidden = Child(element, "radPr") is { } properties && Child(properties, "degHide") is { } hide && IsOn(hide);
            var degree = hidden ? string.Empty : Part(element, "deg", depth);
            return degree.Length > 0 ? "\\sqrt[" + degree + "]{" + Part(element, "e", depth) + "}"
                : "\\sqrt{" + Part(element, "e", depth) + "}";
        }

        private string Nary(OpenXmlElement element, int depth)
        {
            var character = Property(element, "naryPr", "chr", "∫");
            if (character.Length != 1 || !NaryOperators.TryGetValue(character[0], out var op))
            {
                throw new Unsupported();
            }

            var properties = Child(element, "naryPr");
            var subHidden = properties is not null && Child(properties, "subHide") is { } sh && IsOn(sh);
            var supHidden = properties is not null && Child(properties, "supHide") is { } ph && IsOn(ph);
            var lower = subHidden ? string.Empty : Part(element, "sub", depth);
            var upper = supHidden ? string.Empty : Part(element, "sup", depth);
            var under = Property(element, "naryPr", "limLoc", "subSup") == "undOvr";
            var builder = new StringBuilder(op);
            if (lower.Length > 0 || upper.Length > 0)
            {
                builder.Append(under ? "\\limits" : "\\nolimits");
            }

            if (lower.Length > 0)
            {
                builder.Append("_{").Append(lower).Append('}');
            }

            if (upper.Length > 0)
            {
                builder.Append("^{").Append(upper).Append('}');
            }

            return builder.Append('{').Append(Part(element, "e", depth)).Append('}').ToString();
        }

        private string Delimiters(OpenXmlElement element, int depth)
        {
            var open = Property(element, "dPr", "begChr", "(");
            var close = Property(element, "dPr", "endChr", ")");
            var separator = Property(element, "dPr", "sepChr", "|");
            var items = element.ChildElements.Where(c => c.LocalName == "e").ToList();

            if (items.Count == 1 && OnlyChild(items[0]) is { LocalName: "m" } matrix
                && MatrixEnvironment(open, close) is { } environment)
            {
                return Matrix(matrix, depth, environment);
            }

            if (items.Count == 1 && OnlyChild(items[0]) is { LocalName: "f" } fraction
                && Property(fraction, "fPr", "type", "bar") == "noBar" && open == "(" && close == ")")
            {
                return "\\binom{" + Part(fraction, "num", depth) + "}{" + Part(fraction, "den", depth) + "}";
            }

            var parts = items.Select(i => Sequence(i, depth + 1).Trim()).ToList();
            // A comma or a semicolon is not a delimiter that \middle takes: it is written between the parts, as it is.
            var between = parts.Count < 2 ? string.Empty : separator is "," or ";" ? separator : "\\middle" + Delimiter(separator);
            var left = Delimiter(open);
            return "\\left" + (char.IsLetter(left[^1]) ? left + " " : left) + string.Join(separator is "," or ";" ? between + " " : " " + between + " ", parts) + "\\right" + Delimiter(close);
        }

        private static string? MatrixEnvironment(string open, string close) => (open, close) switch
        {
            ("(", ")") => "pmatrix",
            ("[", "]") => "bmatrix",
            ("{", "}") => "Bmatrix",
            ("|", "|") => "vmatrix",
            ("‖", "‖") => "Vmatrix",
            _ => null,
        };

        private static string Delimiter(string value) => value switch
        {
            "" => ".",
            "(" or ")" or "[" or "]" or "/" => value,
            "{" => "\\{",
            "}" => "\\}",
            "|" => "\\vert",
            "‖" => "\\Vert",
            "⟨" or "<" => "\\langle",
            "⟩" or ">" => "\\rangle",
            "⌈" => "\\lceil",
            "⌉" => "\\rceil",
            "⌊" => "\\lfloor",
            "⌋" => "\\rfloor",
            _ => throw new Unsupported(),
        };

        private string Matrix(OpenXmlElement element, int depth, string environment = "matrix")
        {
            var rows = element.ChildElements.Where(c => c.LocalName == "mr").Select(row =>
                string.Join(" & ", row.ChildElements.Where(c => c.LocalName == "e").Select(cell => Sequence(cell, depth + 1).Trim())));
            return "\\begin{" + environment + "} " + string.Join(" \\\\ ", rows) + " \\end{" + environment + "}";
        }

        private string EquationArray(OpenXmlElement element, int depth)
        {
            var rows = element.ChildElements.Where(c => c.LocalName == "e").Select(r => Sequence(r, depth + 1).Trim()).ToList();
            // A row with an alignment point (&) is aligned there; rows without one are centred (a right-aligned column would say more).
            var environment = rows.Any(r => r.Contains('&', StringComparison.Ordinal)) ? "aligned" : "gathered";
            return "\\begin{" + environment + "} " + string.Join(" \\\\ ", rows) + " \\end{" + environment + "}";
        }

        private string Accent(OpenXmlElement element, int depth)
        {
            var character = Property(element, "accPr", "chr", "̂");
            var body = Part(element, "e", depth);
            return Accents.TryGetValue(character, out var command) ? command + "{" + body + "}" : throw new Unsupported();
        }

        private string GroupCharacter(OpenXmlElement element, int depth)
        {
            var character = Property(element, "groupChrPr", "chr", "⏟");
            var top = Property(element, "groupChrPr", "pos", "bot") == "top";
            var body = Part(element, "e", depth);
            return character switch
            {
                "⏟" when !top => "\\underbrace{" + body + "}",
                "⏞" when top => "\\overbrace{" + body + "}",
                _ => throw new Unsupported(),
            };
        }

        private string Limit(OpenXmlElement element, int depth, bool lower)
        {
            var baseText = Part(element, "e", depth);
            var limit = Part(element, "lim", depth);
            if (lower && PlainName(Child(element, "e")) is { } name && LimitOperators.Contains(name))
            {
                return FunctionNames[name] + "\\limits_{" + limit + "}";
            }

            return (lower ? "\\underset{" : "\\overset{") + limit + "}{" + baseText + "}";
        }

        private string Function(OpenXmlElement element, int depth)
        {
            var nameElement = Child(element, "fName");
            var body = Part(element, "e", depth);
            string name;
            var plain = PlainName(nameElement);
            if (plain is not null && FunctionNames.TryGetValue(plain, out var known))
            {
                name = known;
            }
            else if (nameElement is not null && OnlyChild(nameElement) is { LocalName: "limLow" or "limUpp" } limited)
            {
                name = Node(limited, depth + 1); // a limit of a function name: \lim with its limit
            }
            else if (plain is { Length: > 0 } && plain.All(char.IsAsciiLetter))
            {
                name = "\\operatorname{" + plain + "}";
            }
            else
            {
                name = "\\mathop{" + (nameElement is null ? string.Empty : Sequence(nameElement, depth + 1).Trim()) + "}";
            }

            return name + "{" + body + "}";
        }

        private string Phantom(OpenXmlElement element, int depth)
        {
            var body = Part(element, "e", depth);
            var properties = Child(element, "phantPr");
            var show = properties is null || Child(properties, "show") is not { } s || IsOn(s);
            var zero = properties is not null && (OnFlag(properties, "zeroWid") || OnFlag(properties, "zeroAsc") || OnFlag(properties, "zeroDesc"));
            if (!show)
            {
                return zero ? throw new Unsupported() : "\\phantom{" + body + "}";
            }

            return zero ? throw new Unsupported() : "{" + body + "}";
        }

        private string BorderBox(OpenXmlElement element, int depth)
        {
            var properties = Child(element, "borderBoxPr");
            if (properties is not null && properties.ChildElements.Any(c => c.LocalName is not ("ctrlPr") && (c.LocalName.StartsWith("hide",
                StringComparison.Ordinal) || c.LocalName.StartsWith("strike", StringComparison.Ordinal)) && IsOn(c)))
            {
                throw new Unsupported(); // a box with a side hidden or a line through it is not \boxed
            }

            return "\\boxed{" + Part(element, "e", depth) + "}";
        }

        // ---- helpers -------------------------------------------------------------------------------------------------------------

        // A base of a script: a single letter or command stands as it is, anything else is a group.
        private static string Atom(string text)
        {
            if (text.Length == 0)
            {
                return "{}";
            }

            if (AtomPattern().IsMatch(text) || (text[0] == '{' && Balanced(text)))
            {
                return text;
            }

            return "{" + text + "}";
        }

        private static bool Balanced(string text)
        {
            var depth = 0;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '\\')
                {
                    i++;
                    continue;
                }

                depth += text[i] == '{' ? 1 : text[i] == '}' ? -1 : 0;
                if (depth == 0 && i < text.Length - 1)
                {
                    return false;
                }
            }

            return depth == 0;
        }

        private static OpenXmlElement? OnlyChild(OpenXmlElement element)
        {
            var children = element.ChildElements.Where(c => !c.LocalName.EndsWith("Pr", StringComparison.Ordinal)
                && !(c.LocalName == "r" && c.InnerText.Trim().Length == 0)).ToList();
            return children.Count == 1 ? children[0] : null;
        }

        // The text of an element that is only runs ("sin", "lim"), or null.
        private static string? PlainName(OpenXmlElement? element)
        {
            if (element is null)
            {
                return null;
            }

            var runs = element.ChildElements.Where(c => !c.LocalName.EndsWith("Pr", StringComparison.Ordinal)).ToList();
            return runs.Count > 0 && runs.All(c => c.LocalName == "r") ? string.Concat(runs.Select(c => c.InnerText)).Trim() : null;
        }

        private static OpenXmlElement? Child(OpenXmlElement element, string name) =>
            element.ChildElements.FirstOrDefault(c => c.LocalName == name);

        private static string? Value(OpenXmlElement? element) =>
            element?.GetAttributes().FirstOrDefault(a => a.LocalName == "val").Value;

        private static bool IsOn(OpenXmlElement element) => Value(element) is null or "1" or "on" or "true";

        private static bool OnFlag(OpenXmlElement properties, string name) => Child(properties, name) is { } flag && IsOn(flag);

        private static string Property(OpenXmlElement element, string propertiesName, string name, string fallback)
        {
            var properties = Child(element, propertiesName);
            var property = properties is null ? null : Child(properties, name);
            return property is null ? fallback : Value(property) ?? string.Empty;
        }
    }

    [GeneratedRegex(@"^(?:[A-Za-z0-9]|\\[A-Za-z]+ ?)$")]
    private static partial Regex AtomPattern();
}
