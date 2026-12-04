'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const { findPageResources, findCssImports, findModuleImports } = require('../function/src/lib/discover');

test('stylesheets, scripts, preloads and module scripts are found in document order', () => {
  const html = `<!doctype html><html><head>
    <base href="https://cdn.example/assets/">
    <link rel="stylesheet" href="site.css?v=1&amp;x=2">
    <link rel="alternate stylesheet" href="dark.css">
    <link rel="preload" as="style" href="/fonts.css">
    <link rel="preload" as="image" href="hero.jpg">
    <link rel="modulepreload" href="chunk.js">
    <!-- <script src="commented.js"></script> -->
    <script src="app.js"></script>
    <script type="module" src="main.mjs"></script>
    <script nomodule src="legacy.js"></script>
    <script type="application/ld+json">{"a": "<script src='inside.js'></script>"}</script>
    <script>var s = '<link rel="stylesheet" href="inside.css">';</script>
    <style>@import url("print.css"); body { color: red }</style>
    <link rel="stylesheet" href="site.css?v=1&x=2#again">
  </head><body></body></html>`;
  const found = findPageResources(html, 'https://www.example/page');
  assert.deepEqual(found, [
    { url: 'https://cdn.example/assets/site.css?v=1&x=2', kind: 'style' },
    { url: 'https://cdn.example/fonts.css', kind: 'style' },
    { url: 'https://cdn.example/assets/chunk.js', kind: 'module' },
    { url: 'https://cdn.example/assets/app.js', kind: 'script' },
    { url: 'https://cdn.example/assets/main.mjs', kind: 'module' },
    { url: 'https://cdn.example/assets/print.css', kind: 'style' },
  ]);
});

test('addresses that are not http(s) are ignored', () => {
  const html = '<script src="javascript:alert(1)"></script><link rel=stylesheet href="data:text/css,a{}"><script src=//other.example/x.js></script>';
  assert.deepEqual(findPageResources(html, 'https://www.example/'), [{ url: 'https://other.example/x.js', kind: 'script' }]);
});

test('@import rules are found in stylesheets', () => {
  const css = '/* @import "ignored.css"; */ @import url(a.css); @import url( \'b.css\' ) screen; @import "c.css"; a { b: c }';
  assert.deepEqual(findCssImports(css), ['a.css', 'b.css', 'c.css']);
});

test('static module imports are found, bare names are left out', () => {
  const js = `import a from "./a.js";\nimport { b, c } from '../b.js';\nimport "/side-effect.js";\nexport * from "https://cdn.example/x.js";\nimport React from "react";\nconst later = import("./lazy.js");`;
  assert.deepEqual(findModuleImports(js), ['./a.js', '../b.js', '/side-effect.js', 'https://cdn.example/x.js']);
});

test('raw text ends only at its matching tag or end of input', () => {
  const html = 'İ'.repeat(50) + '<STYLE>@import "a.css";</STYLE><script src="b.js"></scripture>' +
    '<link rel=stylesheet href=inside.css>';
  assert.deepEqual(findPageResources(html, 'https://example.org/'), [
    { url: 'https://example.org/a.css', kind: 'style' },
    { url: 'https://example.org/b.js', kind: 'script' },
  ]);
});

test('quoted angle brackets and unquoted query strings preserve resource URLs', () => {
  const html = '<link title="A > B" rel=stylesheet href=/site.css?v=2&lang=en>' +
    "<script data-label='x > y' src=/app.js?v=3></script>";
  assert.deepEqual(findPageResources(html, 'https://example.org/'), [
    { url: 'https://example.org/site.css?v=2&lang=en', kind: 'style' },
    { url: 'https://example.org/app.js?v=3', kind: 'script' },
  ]);
});

test('the first base with an href applies across the page, including earlier links', () => {
  const html = '<base target=_blank><script>const sample = "<base href=/sample/>";</script>' +
    '<link rel=stylesheet href=site.css><base href=/assets/><base href=/later/>' +
    '<script-widget></script-widget><script src=app.js></script>';
  assert.deepEqual(findPageResources(html, 'https://example.org/page'), [
    { url: 'https://example.org/assets/site.css', kind: 'style' },
    { url: 'https://example.org/assets/app.js', kind: 'script' },
  ]);
});

test('only active page markup contributes bundle URLs and the base address', () => {
  const html = `<iframe srcdoc='<base href="/frame/"><script src="frame.js"></script>'></iframe>
    <textarea><link rel=stylesheet href=example.css></textarea>
    <noscript><link rel=stylesheet href=no-script.css></noscript>
    <template><template></template><base href="/template/"><script src="later.js"></script></template>
    <script>const marker = "<!--";</script>
    <link rel=stylesheet href=real.css><!-- a real comment -->
    <script src=real.js></script><!-- unfinished <script src=hidden.js></script>`;
  assert.deepEqual(findPageResources(html, 'https://example.org/page'), [
    { url: 'https://example.org/real.css', kind: 'style' },
    { url: 'https://example.org/real.js', kind: 'script' },
  ]);
});

test('query parameter names are preserved alongside HTML character references', () => {
  const html = '<link rel=stylesheet href="/style?a=1&amp;lang=en&amp=2&lt3=3&#38;theme=dark">';
  assert.deepEqual(findPageResources(html, 'https://example.org/'), [
    { url: 'https://example.org/style?a=1&lang=en&amp=2&lt3=3&theme=dark', kind: 'style' },
  ]);
});
