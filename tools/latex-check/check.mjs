// Checks the LaTeX that MarkPortO writes for equations with real typesetting engines (KaTeX and MathJax).
//
// This is a development check, not a part of the app: nothing here is shipped, and the app has no dependency on KaTeX or MathJax.
// Run it from a folder where the two are installed (`npm install katex mathjax-full`, not in this repository):
//
//   $env:MARKPORTO_LATEX_DUMP = "<folder>/dump.json"
//   dotnet test tests/MarkPortO.Core.Tests --filter OmmlLatexCorpusTests
//   node tools/latex-check/check.mjs "<folder>/dump.json" "<folder>"
//
// A case fails when KaTeX throws (an undefined command, a bad group), when MathJax writes an error node, or when either warns about
// the input. It prints one line for each failure and exits with 1.
import { createRequire } from 'node:module';
import { readFileSync } from 'node:fs';

const [dumpPath, modules = '.'] = process.argv.slice(2);
if (!dumpPath) {
  console.error('usage: node check.mjs <dump.json> [folder with node_modules]');
  process.exit(2);
}

const require = createRequire(modules.replace(/[\\/]?$/, '/') + 'package.json');
const katex = require('katex');
const { mathjax } = require('mathjax-full/js/mathjax.js');
const { TeX } = require('mathjax-full/js/input/tex.js');
const { SVG } = require('mathjax-full/js/output/svg.js');
const { liteAdaptor } = require('mathjax-full/js/adaptors/liteAdaptor.js');
const { RegisterHTMLHandler } = require('mathjax-full/js/handlers/html.js');
const { AllPackages } = require('mathjax-full/js/input/tex/AllPackages.js');

const adaptor = liteAdaptor();
RegisterHTMLHandler(adaptor);
const document = mathjax.document('', {
  InputJax: new TeX({ packages: AllPackages, formatError: (jax, err) => { throw err; } }),
  OutputJax: new SVG({ fontCache: 'none' }),
});

const cases = JSON.parse(readFileSync(dumpPath, 'utf8'));
let failures = 0;
const notes = new Set();
const fail = (name, engine, message, latex) => {
  failures++;
  console.log(`FAIL ${engine} ${name}: ${message}\n     ${latex}`);
};

// The structure of what KaTeX makes of a case, as MathML: a structure of Word must come out as the element of that structure, not as
// characters in a row.
const expected = {
  fraction: ['mfrac'], 'fraction-no-bar': ['mfrac'], superscript: ['msup'], subscript: ['msub'], 'sub-and-superscript': ['msubsup'],
  'pre-script': ['msubsup'], radical: ['msqrt'], 'radical-with-degree': ['mroot'], 'sum-limits-above-below': ['munderover'],
  'sum-limits-at-the-side': ['msubsup'], integral: ['msubsup'], product: ['munderover'], 'matrix': ['mtable'],
  'matrix-parentheses': ['mtable'], 'matrix-brackets': ['mtable'], 'matrix-determinant': ['mtable'], binomial: ['mfrac'],
  'equation-array-aligned': ['mtable'], 'accent-hat': ['mover'], 'accent-vec': ['mover'], overline: ['mover'], underline: ['munder'],
  underbrace: ['munder'], overbrace: ['mover'], 'function-sin': ['mi'], 'limit-below': ['munder'], 'limit-above': ['mover'],
  'quadratic-formula': ['mfrac', 'msqrt', 'msup'], 'nested-fractions': ['mfrac'], 'exponent-of-exponent': ['msup'],
  'sum-of-fractions-with-scripts': ['munderover', 'mfrac', 'msup'], 'matrix-of-fractions': ['mtable', 'mfrac', 'msup'],
  'structure-sup-of-symbol': ['msup'], 'structure-sub-of-symbol': ['msub'], 'japanese-text': ['mtext'],
};

for (const { name, latex } of cases) {
  if (expected[name]) {
    const mml = katex.renderToString(latex, { output: 'mathml', displayMode: true, throwOnError: false });
    for (const tag of expected[name]) {
      if (!mml.includes('<' + tag)) {
        fail(name, 'katex', `no <${tag}> in the MathML`, latex);
      }
    }
  }

  for (const display of [false, true]) {
    const warnings = [];
    const warn = console.warn;
    console.warn = (...a) => warnings.push(a.join(' '));
    try {
      katex.renderToString(latex, { throwOnError: true, displayMode: display, strict: 'warn', trust: false });
    } catch (e) {
      fail(name, 'katex', e.message, latex);
    } finally {
      console.warn = warn;
    }
    for (const w of warnings) {
      // A character that the font of KaTeX does not have is kept in the LaTeX, and is not drawn: a note, not a failure.
      if (/\[(unknownSymbol|symbolNotInFont)\]/.test(w)) {
        notes.add(`NOTE katex ${name}: ${w.replace(/^.*?: /, '')}`);
      } else {
        fail(name, 'katex', 'warning: ' + w, latex);
      }
    }
  }
  try {
    const svg = adaptor.outerHTML(document.convert(latex, { display: false }));
    if (/merror|data-mjx-error/.test(svg)) {
      fail(name, 'mathjax', 'error node', latex);
    }
  } catch (e) {
    fail(name, 'mathjax', e.message, latex);
  }
}

for (const note of notes) {
  console.log(note);
}

console.log(`${cases.length} cases, ${failures} failures (KaTeX ${katex.version ?? ''}, MathJax ${mathjax.version})`);
process.exit(failures > 0 ? 1 : 0);
