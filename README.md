<p align="center"><img src="docs/images/banner.svg" width="100%" alt="Rusty Lock: Find the application keeping a file open"></p>
<h1 align="center"><img src="docs/images/icon.svg" width="40" height="40" align="middle" alt=""> Rusty Lock</h1>
<p align="center">
  <a href="https://github.com/rusty-win-tools/Lock/actions/workflows/windows.yml"><img src="https://github.com/rusty-win-tools/Lock/actions/workflows/windows.yml/badge.svg?branch=main" alt="Windows CI and release"></a>
  <a href="https://github.com/rusty-win-tools/Lock/actions/workflows/security.yml"><img src="https://github.com/rusty-win-tools/Lock/actions/workflows/security.yml/badge.svg?branch=main" alt="Repository security"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT license"></a>
</p>
<p align="center"><a href="#windows-downloads">Install</a> &middot; <a href="#inspect-a-selection">Inspect a selection</a> &middot; <a href="#build-and-test">Build</a> &middot; <a href="https://github.com/rusty-win-tools/Lock/blob/main/docs/images/icon.ico?raw=true">Windows icon</a></p>

Find out which apps Windows reports as using a file or folder. Drop in a file, review the matching processes and recheck after closing the document. Lock never stops a process.

## Windows downloads

Choose the download that matches **Settings > System > About > System type**. No GitHub account is required.

| Your PC | Installer | Portable |
| --- | --- | --- |
| Intel or AMD (x64) | [Install x64](https://github.com/rusty-win-tools/Lock/releases/latest/download/Lock-windows-x64.msi) | [x64 ZIP](https://github.com/rusty-win-tools/Lock/releases/latest/download/Lock-windows-x64.zip) |
| Windows on Arm (ARM64) | [Install ARM64](https://github.com/rusty-win-tools/Lock/releases/latest/download/Lock-windows-arm64.msi) | [ARM64 ZIP](https://github.com/rusty-win-tools/Lock/releases/latest/download/Lock-windows-arm64.zip) |

- **Installer:** Close the app before updating. Run the MSI, then open **Rusty Lock** from Start. It installs for your account only. Uninstall in **Settings > Apps** without removing your data or portable copies.
- **Portable:** Extract the **entire ZIP** into a new folder and run `Lock.exe`. Keep `rusty-lock-engine.exe`, the runtime, resources and subfolders together.

Both formats contain the WinUI 3 app, its local Rust engine, .NET and the Windows App SDK.
`Lock.exe` alone is not a portable copy. To check the download in PowerShell, run
`Get-FileHash .\Lock-windows-x64.msi -Algorithm SHA256`, replacing the filename with your MSI or ZIP.
Compare the hash with the entry in [SHA256SUMS.txt](https://github.com/rusty-win-tools/Lock/releases/latest/download/SHA256SUMS.txt) from the same release.

## Inspect a selection

- Drag files or folders onto the window, use **Add files** (`Ctrl+O`) or **Add folder** (`Ctrl+Shift+O`), or start the app with paths, e.g. `.\Lock.exe ".\Budget.xlsx" ".\Project files"`. Command-line paths open a separate inspection window. Drop more items into an existing window to add to its selection.
- **Processes** groups matches by PID and process start time. Select a process to see its name, executable path when available, services and affected files. Select a file to jump to **Files** and see its other users.
- `Ctrl+F` focuses search. Right-click a result to copy a path or PID. **Selection** lists inputs and scan issues. Removing an input or clearing the selection never deletes anything.
- Save your work and close the document normally. Press `F5` to recheck or enable **Refresh every 10 s**. `Esc` outside search or **Stop** cancels between operations. `Ctrl+B` toggles the sidebar.

## Scope and safety

Lock does not terminate processes, stop services, close handles or change file permissions. A match means Windows reported use, not necessarily an exclusive lock. A clean result does **not** rule out other kinds of locks, permission problems, directory handles, remote activity or changes after the scan. A process can exit or be protected before its executable path is available.

Folders are expanded recursively to regular files, not registered as directories. Links, junctions and other reparse points (including some cloud placeholders) are skipped. Scans are bounded to 10,000 files or 25,000 entries; partial scans and the first 32 issues are shown. Lock queries files in batches and narrows positive groups down to individual files. Large or heavily used folders can take time.

Selected paths and results are held in memory, not logged or sent to a server. Windows receives the file paths through Restart Manager. Opening a network location can contact its file server. The app stores appearance settings and a session lock for launches without arguments under `%LOCALAPPDATA%\Rusty\Lock.WinUI`. Clipboard copies are explicit.

## App updates

**App updates > Check for updates** compares this copy with the latest stable release on GitHub.
Turn on **Check automatically** for daily checks while the app is open and an in-app notice for each new version.
Checks are optional and off by default. They request only this app's public release address, never upload
your files or install anything. Check preferences and results are saved locally.

## Worksets and offline guide

Open **Worksets** from the sidebar or press **Ctrl+Alt+J**. Search page names,
saved worksets and the built-in guide. Press Enter to open the first matching page.
Choose **Build**, add pages in the order you use them, rearrange the steps and
save a named workset. Reopen it under **Saved** and choose a step to go there.
Press **Ctrl+Alt+J** again to pick up at the next step. A step changes the view;
it never automatically runs a command. Up to 24 worksets are stored locally in
`worksets.txt` alongside appearance settings.

To reuse inputs, drop them into the app first. **Attach last drop** adds up to
64 local paths to a draft. Saving records the paths in plain text, not the files
or unsaved changes. Review the list and use **Open inputs in this view** to send
it through the normal drop handler. Existing format and item limits still apply.
Removing a workset never removes source files.

## WinUI 3 and local builds

The Windows downloads use WinUI 3 and a local Rust engine. Settings and
Worksets live in `%LOCALAPPDATA%\Rusty\Lock.WinUI`, separate from the classic app.

For a framework-dependent build, use the .NET 10 SDK, Windows App Runtime 2, stable Rust
for MSVC, Visual C++ tools and the Windows SDK:

```powershell
dotnet build .\winui\RustyLock.csproj -c Release -r win-x64 -p:Platform=x64
cargo test --locked --release --manifest-path .\winui\engine\Cargo.toml
```

Open `Lock.exe` in the build output. Keep `rusty-lock-engine.exe` and
the other output files beside it. Press **Ctrl+Alt+J** for Worksets and help.

For a self-contained build, run `.\release.ps1` from the repository root.
It checks the Rust engine, publishes the WinUI project and verifies the ZIP
under `dist`. The root Cargo project also contains the classic interface.
GitHub Actions builds x64 and ARM64, checks the installers against the ZIPs,
and publishes both formats and checksums only for the PR merge at the tip of `main`.

## Build and test

Use stable Rust with the Windows MSVC toolchain, Visual Studio C++ build tools and the Windows SDK. The native egui/eframe shell is vendored in `ui`; `rfd` provides the Windows pickers and `windows-sys` the system APIs. No other Rusty apps are required.

```powershell
cargo test --locked
.\release.ps1
```

Tests hold and release their own disposable files in the project directory and verify the actual Restart Manager results. The release script checks formatting, tests, lints and packages the complete WinUI application. Use `.\release.ps1 -Architecture arm64` with the matching target and MSVC tools for ARM64.

### Build the Windows installer

From the repository root in PowerShell 7.3 or later, with the .NET 10 SDK:

```powershell
.\release.ps1 -Architecture x64
.\installer\build.ps1 -Architecture x64
```

Use `arm64` in both commands for Windows on Arm. The installer script restores WiX 5.0.2
in a temporary folder and checks every installed file against the ZIP before writing
the MSI to `dist`.
