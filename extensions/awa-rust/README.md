# AwA Rust (`awacode.rust`) v0.1.0

100% open-source MIT Rust 2021/2024, `rust-analyzer`, Cargo, Clippy, `rustfmt` & LLDB companion extension for **AwA.Code** and **Visual Studio Code**, built with zero external runtime npm dependencies.

## Highlights

- **LSP Preset (`rust-analyzer`)**: Pre-configured `contributes.awacode.languageServers` preset (`rust-analyzer`) for `rust` with root markers (`Cargo.toml`, `Cargo.lock`, `rust-project.json`, `rust-toolchain.toml`).
- **Rust 2021/2024 & TOML Grammars + Lifetime-Safe Language Config**:
  - Highlights Rust 2021/2024 keywords (`async`, `await`, `impl`, `trait`, `match`, `dyn`, `gen`), lifetimes (`'a`, `'static`), attributes (`#[...]`, `#![...]`), raw strings (`r#"..."#`), C-strings (`c"..."`), and macros (`println!`).
  - Lifetime-aware `language-configuration.json` intentionally does NOT auto-close single quotes (`'`) so typing `&'a str` or `'static` never inserts stray closing quotes.
- **30 Idiomatic Rust Snippets**: `fn`, `pubfn`, `afn`, `struct`, `enum`, `impl`, `implfor`, `trait`, `match`, `iflet`, `letelse`, `test`, `atest`, `modtest`, `derive`, `main`, `tokio`, `result`, `option`, `cfg`, `display`, `from`, `serde`, etc.
- **Cargo.toml Workspace & Crate Parser**: Pure TypeScript parser for `[package]`, `[workspace]` members, `[dependencies]`, `[dev-dependencies]`, `[build-dependencies]`, `[features]`, `[[bin]]`, and editions.
- **Rust AST-Lite Refactorings & Test Runner**:
  - `Derive Common Traits` — locates the `struct` or `enum` at cursor and cleanly inserts or merges `#[derive(Debug, Clone, PartialEq, Eq)]` without duplicating existing traits.
  - `Run Test at Cursor` — discovers `#[test]`, `#[tokio::test]`, `#[async_std::test]`, and nested `mod tests` paths to run `cargo test <full_path> -- --exact --nocapture`.
  - `Expand Macro Hint` — analyzes macro/derive invocations at cursor and prints actionable `cargo expand` and `rust-analyzer` expansion hints.
- **12 Cargo & Rust Commands**: `check`, `build`, `testAll`, `testAtCursor`, `clippy`, `fmt`, `run`, `inspectCrate`, `deriveCommon`, `expandMacroHint`, `generateLaunchJson`, and read-only `doctor`.
- **Zero-Config `awa-lldb` Debugger**: Debugger schema, snippets, `DebugConfigurationProvider`, and `.vscode/launch.json` generator for LLDB / CodeLLDB.
- **Read-Only Rust Doctor**: Detects `rustc`, `cargo`, `rust-analyzer`, `rustfmt`, `cargo-clippy`, and `lldb`/`codelldb` without mutating user toolchains.
- **Dual-Host Safe**: Gracefully guards optional UI/StatusBar/Debug/OutputChannel RPCs so it works cleanly in both AwA.Code and Visual Studio Code.
