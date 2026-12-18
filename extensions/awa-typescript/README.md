# AwA TypeScript & JavaScript (`awacode.typescript`) v0.2.0

100% open-source MIT TypeScript 5.x, JavaScript, TSX/JSX & Node companion extension for **AwA.Code**, written in C# and compiled with NativeAOT. 中文说明见下文。

## Native C# host

The extension runs as a NativeAOT executable that AwA.Code starts out of process (`awa.nativeMain` → `dist/awa-typescript`) and drives over extension protocol v2 through the [AwA.Code.Extensibility](https://github.com/AwAUI/AwA.Code/tree/main/src/AwA.Code.Extensibility) SDK. There is no Node.js extension host and no npm dependency; Node.js is only needed for the tools the extension runs (npm/pnpm/yarn/bun scripts, `tsc`, test runners).

- **Platform packages** (`awacode.typescript-<version>-<platform>.vsix`) ship the native host for `darwin-arm64`, `darwin-x64`, `linux-x64`, `linux-arm64`, `win32-x64` and `win32-arm64`.
- The **universal package** (`awacode.typescript-<version>.vsix`) carries only the declarative parts — grammars, language configuration, snippets, settings, views, menus and the language server preset — for platforms without a native build.

## Highlights

- **LSP Preset (`typescript-language-server`)**: Pre-configured `contributes.awacode.languageServers` preset (`--stdio`) for `typescript`, `typescriptreact`, `javascript`, and `javascriptreact`.
- **NPM Scripts Explorer (`NPM 脚本`)**: Explorer TreeView scanning single-package and monorepo workspaces (`package.json` & `tsconfig.json`), auto-detecting package manager from lockfiles (`pnpm-lock.yaml`, `yarn.lock`, `bun.lockb`/`bun.lock`, `package-lock.json`) or the `packageManager` field, with click-to-run scripts and refresh button.
- **Pure TS/JS AST-Lite Refactorings**:
  - `Organize Imports` — deduplicates, merges named specifiers, preserves directives and `import type`, and sorts by side-effect / `node:*` / external / aliased / relative groups.
  - `Convert to Arrow Function` — converts `function` declarations (including `export`, `async`, generics, return types) to arrow functions.
  - `Toggle Async / Promise Signature` — adds/removes `async` and wraps/unwraps `Promise<T>` return annotations.
- **Vitest / Jest / Node Test Discovery & Runner**: Parses nested `describe`/`suite`/`it`/`test` blocks with exact line numbers, auto-detects runner (`vitest`, `jest`, or `node --test`), and runs all tests or the test at cursor.
- **`tsc --noEmit` Typecheck & tsconfig Scaffolding**: Workspace `node_modules/.bin/tsc` (or `awacode.typescript.tsdk`) typecheck and four `tsconfig.json` presets (Node ESM, React/Vite, library, strict TS 5.x).
- **TypeScript 5.x & JS Grammars + 30 Snippets**: Covers `satisfies`, `using`/`await using`, `<const T>`, decorators, JSX/TSX, template literals, and private `#fields`.
- **Live Status Bar & TypeScript Doctor**: Live `TS <version> (<pm>)` & `TS Doctor` status bar items plus read-only diagnostics checking `node`, `npm`/`pnpm`/`yarn`/`bun`, `tsc`, and `typescript-language-server`.

## Security

- Tools are started directly (no shell) with absolute paths: workspace `node_modules/.bin`, configured paths, or absolute `PATH` entries — never relative to the current directory. Relative `awacode.typescript.tsdk` / `server.path` values are resolved against the first workspace folder.
- Child processes get a closed stdin, bounded output capture, and their whole process tree is killed on timeout (60 s for scripts, typecheck and tests; 4 s for version probes) or cancellation.

## Development

```sh
dotnet test native/tests/AwaTypeScript.Native.Tests.csproj               # parsers, refactorings, discovery, doctor and end-to-end commands
node --no-warnings tools/build-native.mjs --extension awa-typescript     # publish NativeAOT + pack the platform VSIX (run from the repository root)
node --no-warnings --test extensions/awa-typescript/test/*.test.mjs      # manifest, grammars, snippets and packaged VSIX/catalog
```

`awa.nativeMain.dev` lets AwA.Code run the host from source (`dotnet run --project native/AwaTypeScript.Native.csproj`) when the extension is loaded in development mode. The AwA.Code.Extensibility SDK is referenced from an AwA.Code checkout next to this repository (override with `-p:AwaCodeRoot=...`).

## 中文说明

AwA TypeScript & JavaScript 是 AwA.Code 的开源（MIT）TypeScript / JavaScript / Node 扩展，完全由 C# 编写并以 NativeAOT 编译：AwA.Code 通过 `awa.nativeMain`（`dist/awa-typescript`）在独立进程中启动原生宿主，经 AwA.Code.Extensibility SDK 以扩展协议 v2 通信，不依赖 Node.js 扩展宿主或任何 npm 包（Node.js 仅用于运行脚本、`tsc` 与测试工具）。

- 平台包 `awacode.typescript-<版本>-<平台>.vsix` 内含原生宿主；通用包 `awacode.typescript-<版本>.vsix` 仅包含语法、语言配置、代码片段、设置、视图、菜单与语言服务器预设等声明式内容。
- 功能：`typescript-language-server` 预设、NPM 脚本视图（按 lockfile 自动识别 npm/pnpm/yarn/bun）、整理导入 / 转换为箭头函数 / 切换 async 等 AST-lite 重构、Vitest/Jest/Node 测试发现与运行、`tsc --noEmit` 类型检查、tsconfig.json 模板生成、实时状态栏与 TypeScript Doctor。
