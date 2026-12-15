# AwA TypeScript & JavaScript (`awacode.typescript`) v0.1.0

100% open-source MIT TypeScript 5.x, JavaScript, TSX/JSX & Node companion extension for **AwA.Code** and **Visual Studio Code**, built with zero external runtime npm dependencies.

## Highlights

- **LSP Preset (`typescript-language-server`)**: Pre-configured `contributes.awacode.languageServers` preset (`--stdio`) for `typescript`, `typescriptreact`, `javascript`, and `javascriptreact`.
- **NPM Scripts Explorer (`NPM 脚本`)**: Explorer TreeView scanning single-package and monorepo workspaces (`package.json` & `tsconfig.json`), auto-detecting package manager from lockfiles (`pnpm-lock.yaml`, `yarn.lock`, `bun.lockb`/`bun.lock`, `package-lock.json`), with click-to-run scripts and refresh button.
- **Pure TS/JS AST-Lite Refactorings**:
  - `Organize Imports` — deduplicates, merges named specifiers, preserves directives and `import type`, and sorts by side-effect / `node:*` / external / aliased / relative groups.
  - `Convert to Arrow Function` — converts `function` declarations (including `export`, `async`, generics, return types) to arrow functions.
  - `Toggle Async / Promise Signature` — adds/removes `async` and wraps/unwraps `Promise<T>` return annotations.
- **Vitest / Jest / Node Test Discovery & Runner**: Parses nested `describe`/`suite`/`it`/`test` blocks with exact line numbers, auto-detects runner (`vitest`, `jest`, or `node --test`), and runs all tests or the test at cursor.
- **TypeScript 5.x & JS Grammars + 30 Snippets**: Covers `satisfies`, `using`/`await using`, `<const T>`, decorators, JSX/TSX, template literals, and private `#fields`.
- **Live Status Bar & TypeScript Doctor**: Live `TS <version> (<pm>)` & `TS Doctor` status bar items plus read-only diagnostics checking `node`, `npm`/`pnpm`/`yarn`/`bun`, `tsc`, and `typescript-language-server`.
- **Dual-Host Safe**: Guards all optional VS Code UI/TreeView/StatusBar/OutputChannel RPCs cleanly so it runs with zero errors in both AwA.Code's Extension Host and Visual Studio Code.
