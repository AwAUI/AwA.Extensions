# AwAUI Studio

AwAUI tooling for AwA.Code, written in C# and compiled with NativeAOT (`awa.nativeMain`). 中文说明见下文。

## Features (M0)

- **`.awaui` language**: syntax highlighting plus the AwAUI language server (`awaui-lsp`) through AwA.Code's built-in LSP client: completion, hover, go to definition, references, rename, formatting, code actions and diagnostics.
- **Run with Hot Reload** (`AwAUI: Run with Hot Reload`, ▶ in the editor title of `.awaui` files): picks the app project and runs `awaui dev --agent <project>` in a terminal.
- **Verify on save**: the first edit records the live window's revision; after you save a `.awaui`, `.css` or `.cs` file the status bar waits for a hot-reloaded frame in that window (`$(pass) AwAUI r12 · 340 ms`), reports a restart when the change could not be hot-reloaded, or points to the session log.
- **AwAUI Sessions** view (Explorer): running `awaui dev --agent` windows of this workspace with element snapshots, screenshots and session logs; stale markers are cleaned automatically.
- **AW diagnostics encyclopedia**: hover any `AWxxxx` code (pragmas, comments, suppressions) or run `AwAUI: Explain Diagnostic` for cause and fix in English and Chinese.
- **New AwAUI Project** wizard over `awaui new` (desktop or cross-platform template, UI stack, MVVM, tests, DevTools).
- **Doctor**: .NET SDK, awaui CLI, language server, AwAUI package versions vs CLI, sessions and agent connectivity.

## Requirements

- .NET 10 or 11 SDK.
- The awaui CLI for running and new projects: `dotnet tool install --global AwAUI.Cli` (or a local tool manifest).
- Platform packages (`awacode.awaui-<version>-<platform>.vsix`) bundle `awaui-lsp`. Override it with `awaui.lsp.path`, or point `awaui.repoPath` at an AwAUI checkout to use its dev build.

## Settings

| Setting | Default | |
| --- | --- | --- |
| `awaui.lsp.enabled` | `true` | Start the language server for `.awaui` files. |
| `awaui.lsp.path` | | `awaui-lsp.dll` or a native `awaui-lsp`. |
| `awaui.repoPath` | | AwAUI checkout whose `src/tools/AwAUI.LanguageServer` build is used when nothing is bundled. |
| `awaui.dotnetPath` / `awaui.cliPath` | | Absolute tool paths when auto-detection is not enough. |
| `awaui.verify.onSave` | `true` | Verify hot reload after saving. |
| `awaui.verify.timeoutMs` | `10000` | How long to wait for the new frame. |
| `awaui.sessions.autoClean` | `true` | Remove markers of exited windows. |
| `awaui.run.allowInput` | `false` | Run with `--allow-input` (local test replay). |

## Security

- Language server, CLI and dotnet paths are absolute; nothing runs through a shell. AwA.Code validates the server command and only starts it in trusted workspaces.
- The agent pipe is `CurrentUserOnly`; requests are read-only unless the window was started with `--allow-input`.
- Snapshots, screenshots and logs stay in the extension's global storage on this machine.

---

## 中文

AwAUI Studio 是 AwA.Code 的 AwAUI 开发工具，用 C# 编写并以 NativeAOT 原生运行。

- **.awaui 语言**：语法高亮，并通过 AwA.Code 内置 LSP 客户端接入 `awaui-lsp`（补全、悬停、跳转、引用、重命名、格式化、代码操作、诊断）。
- **热重载运行**：选择应用项目，在终端运行 `awaui dev --agent <项目>`。
- **保存即验证**：保存 `.awaui`、`.css`、`.cs` 文件后，状态栏等待真实窗口渲染出热重载后的新帧；修改无法热重载导致重启、或未能确认时给出提示和会话日志。
- **AwAUI 会话视图**：列出本工作区运行中的窗口，可查看元素快照、截图和会话日志，自动清理失效会话。
- **AW 诊断百科**：悬停 `AWxxxx` 代码或运行“解释诊断代码”，查看中英双语的原因与修复方法。
- **新建项目向导**（基于 `awaui new`）与 **环境诊断（Doctor）**。

需要 .NET 10/11 SDK 和 awaui 命令行（`dotnet tool install --global AwAUI.Cli`）。平台包内置 `awaui-lsp`，也可通过 `awaui.lsp.path` 或 `awaui.repoPath` 指定。

Grammar, language configuration and icon come from the AwAUI VS Code extension (MIT); see `THIRD-PARTY-NOTICES.md`.
