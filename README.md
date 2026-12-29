# Rusty Lock

![Rusty Lock](docs/images/banner.svg)

See which processes Windows Restart Manager reports for a file or folder. [Download Rusty Lock](https://github.com/rusty-win-tools/Lock/releases/latest) for Windows x64 or ARM64, extract the archive, and run `Lock.exe`.

## Inspect a selection

- Drag files or folders onto the window, use **Add files** (`Ctrl+O`) or **Add folder** (`Ctrl+Shift+O`), or start the app with paths, e.g. `.\Lock.exe ".\Budget.xlsx" ".\Project files"`. Command-line paths open a separate inspection window. Drop more items into an existing window to add to its selection.
- **Processes** groups matches by PID and process start time. Select a process to see its name, executable path when available, services and affected files. Select a file to jump to **Files** and see its other users.
- `Ctrl+F` focuses search. Right-click a result to copy a path or PID. **Selection** lists inputs and scan issues. Removing an input or clearing the selection never deletes anything.
- Save your work and close the document normally. Press `F5` to recheck or enable **Refresh every 10 s**. `Esc` outside search or **Stop** cancels between operations. `Ctrl+B` toggles the sidebar.

## Scope and safety

Lock does not terminate processes, stop services, close handles or change file permissions. A match means Windows reported use, not necessarily an exclusive lock. A clean result does **not** rule out other kinds of locks, permission problems, directory handles, remote activity or changes after the scan. A process can exit or be protected before its executable path is available.

Folders are expanded recursively to regular files, not registered as directories. Links, junctions and other reparse points (including some cloud placeholders) are skipped. Scans are bounded to 10,000 files or 25,000 entries; partial scans and the first 32 issues are shown. Lock queries files in batches and narrows positive groups down to individual files. Large or heavily used folders can take time.

Selected paths and results are held in memory, not logged or sent to a server. Windows receives the file paths through Restart Manager. Opening a network location can contact its file server. The app stores appearance settings and a session lock for launches without arguments under `%LOCALAPPDATA%\Lock`. Clipboard copies are explicit.

## Build and test

Use stable Rust with the Windows MSVC toolchain, Visual Studio C++ build tools and the Windows SDK. The native egui/eframe shell is vendored in `ui`; `rfd` provides the Windows pickers and `windows-sys` the system APIs. No other Rusty apps are required.

```powershell
cargo test --locked
.\release.ps1
```

Tests hold and release their own disposable files in the project directory and verify the actual Restart Manager results. The release script checks formatting, tests, lints and packages the executable. Use `.\release.ps1 -Architecture arm64` with the matching target and MSVC tools for ARM64.
