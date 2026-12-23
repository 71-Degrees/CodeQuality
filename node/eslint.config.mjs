import { readFileSync } from 'node:fs';
import js from '@eslint/js';
import globals from 'globals';

// The one lint rule set for every repo's browser scripts (every .js, .mjs and .cjs of our own under src/<project>, at any depth), run by
// CodeQuality from its published copy (`quality scripts`): classic browser scripts (not modules) that share one page global each. The rules
// kept are the ones that catch bugs; no-implicit-globals in particular: a top-level function in a classic script becomes a window property,
// and that is how Leaflet's own `window.leaflet` replaced CrateDigger's map helper (2026-11-16). It is the union of what TriviaNight and
// CrateDigger ran on their own until 2026-11-24 (decision D2 in docs/plans/standalone-quality.md). A repo's page globals (its own namespace,
// L for Leaflet, Blazor) come from its quality.json "scriptGlobals" and reach ESLint as --global flags. Vendored code (lib folders), build
// output (bin, obj, node_modules) and minified files are not linted, and a repo's own "scriptIgnore" entries reach ESLint as --ignore-pattern.
//
// A script that imports or exports is a module (TriviaNight's broadcast pages, 2026-12-22): it gets the same rules, read as a module, whose
// top-level names are its own and never reach window. It is told apart by its content, so no repo has to list its modules. A *.mjs file is
// always a module. A *.razor.js file is the module Blazor loads beside a component, so it always is one and also gets the Blazor global. A
// service worker (sw.js, service-worker.js) runs in its own global scope, so it gets the worker's globals instead of the page's.
//
// TypeScript files stay out of ESLint: no TypeScript parser is installed, and none should be added. Their strict type check (tsc) and their
// tests (node --test) are what check them.
const isModule = (path) => path.endsWith('.js') && /^(import|export)\s/m.test(readFileSync(path, 'utf8'));

// The page's globals, turned off for a service worker: its scope has none of them, so a page's name used there is a mistake.
const pageGlobalsOff = Object.fromEntries(Object.keys(globals.browser).map((name) => [name, 'off']));

export default [
    { ignores: ['**/lib/**', '**/bin/**', '**/obj/**', '**/node_modules/**', '**/*.min.js', '**/*.min.mjs'] },
    js.configs.recommended,
    {
        files: ['**/*.js', '**/*.mjs', '**/*.cjs'],
        languageOptions: {
            ecmaVersion: 2022,
            sourceType: 'script',
            globals: { ...globals.browser },
        },
        rules: {
            eqeqeq: ['error', 'always'],
            'no-unused-vars': ['error', { args: 'none', caughtErrors: 'none' }],
            'no-shadow': 'error',
            'no-implicit-globals': 'error',
            'no-throw-literal': 'error',
            'no-unsafe-finally': 'error',
            'no-empty': ['error', { allowEmptyCatch: false }],
            'prefer-const': 'error',
            'no-var': 'error',
            'require-atomic-updates': 'off',
        },
    },
    { files: ['**/*.mjs'], languageOptions: { sourceType: 'module' } },
    { files: [isModule], languageOptions: { sourceType: 'module' } },
    { files: ['**/*.cjs'], languageOptions: { sourceType: 'commonjs' } },
    { files: ['**/*.razor.js'], languageOptions: { sourceType: 'module', globals: { Blazor: 'readonly' } } },
    {
        files: ['**/sw.js', '**/service-worker.js'],
        languageOptions: { globals: { ...pageGlobalsOff, ...globals.serviceworker } },
        rules: { 'no-implicit-globals': 'off' },
    },
];
