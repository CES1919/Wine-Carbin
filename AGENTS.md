# AGENTS.md

## Project overview

Wine Cabinet is a lightweight Windows desktop organizer built with Windows Forms on `net10.0-windows`. Keep the application small and avoid third-party packages unless a task explicitly requires one.

## Repository layout

- `src/WineCabinet/Core`: persistence and application rules; this layer never constructs windows.
- `src/WineCabinet/UI`: layered launcher and flyout windows, radial animation, theming (`AppTheme`), menus, and input handling.
- `src/WineCabinet/Platform`: Windows Shell, DWM/layered window interop, high-DPI icon extraction and caching, file watching, registry, and startup integration.
- `assets/source`: artwork embedded directly into the application assembly.
- `tests/WineCabinet.Tests`: executable regression tests without external test packages.
- `docs`: architecture documentation.
- `scripts` and `src/WineCabinet/Properties/PublishProfiles`: reproducible self-contained publishing.
- `Start Wine Cabinet.bat`: SDK bootstrap, architecture selection, publish, and launch entry point.

## Build and test

Run commands from the repository root:

```powershell
dotnet restore WineCabinet.sln
dotnet build WineCabinet.sln -c Release --no-restore
dotnet run --project tests/WineCabinet.Tests/WineCabinet.Tests.csproj -c Release --no-build
.\scripts\publish.ps1 -RuntimeIdentifier win-x64
```

The project builds only on Windows because it uses WinForms and Windows Shell APIs.

## Conventions

- User data lives in `%LOCALAPPDATA%\WineCabinet`, resolved by `Core/AppStorage.cs`. Keep that location stable so stored items keep resolving.
- The product name and executable identity are `Wine Cabinet`. Keep user-facing text in its current language unless a task asks for localization.
- Keep platform-specific operations in `Platform` and reusable behavior in `Core`.
- Behavior the application provides: single instance (`Local\WineCabinet.SingleInstance`), current-user startup registration, desktop drag-and-drop, 3x3 and 4x4 paging, slot swapping, restoring items to the desktop, context menus, a system tray icon (left click toggles the panel, right click opens the application menu), remembered launcher position (persisted only when moved) with off-screen fallback, Per-Monitor V2 DPI scaling, automatic Windows Light/Dark theme adaptation, and startup failure reporting with optional visual styles (returning exit code `1` on startup failure).
- UI and layered rendering invariants: both `LauncherForm` and `FlyoutForm` render onto fixed-size `WS_EX_LAYERED` (`UpdateLayeredWindow`) `Format32bppPArgb` surfaces with soft multi-layer shadows and radial 1:1 card fan-out/fan-in animations. Keep the expanded flyout strictly square (`354×354` for 3x3 and `464×464` for 4x4 in logical pixels, with no extra footer bar) and center the compact translucent `46×15` page pill in the bottom gutter with zero tile overlap. Never set `Form.Opacity` or call GDI `TextRenderer.DrawText` on `UpdateLayeredWindow` surfaces; draw text with GDI+ `Graphics.DrawString` (`AntiAliasGridFit`). Prewarm icons via `ShellIconCache` on its background STA thread without blocking `OnPaint` or performing disk I/O in cache-key lookups.
- Stored-item menus use the actual Windows Shell `IContextMenu` handler, including namespace/system items; retain `IContextMenu2/3` message forwarding, validate command ID ranges and `GetCommandString` buffer termination, and isolate organizer actions in the `Wine Cabinet` submenu. Validate rename targets (including Windows reserved device names and two-step case-only directory renames) and synchronize native rename/delete/move results with library persistence via `LibraryFileWatcher` (with delete debouncing and error recovery). Shell tests may query system menus but must never empty the user's Recycle Bin or delete system items.
- Persistence and security invariants: persist JSON configs atomically via `AppStorage.WriteAllTextAtomic`, skip `null` entries, and preserve `library.json.corrupt` on parse failure. Handle cross-volume directory moves on desktop store/restore and fall back to in-place registration when Common Desktop denies moves. Validate CIDA `parentOffset`/`childOffset` and `SHITEMID.cb` PIDL termination in `ShellDropHelper` before `ILCombine`; accept only top-level `::{GUID}` parsing names in `ShellDesktopIconManager`; launch `explorer.exe` via `%WINDIR%\explorer.exe` + `ArgumentList`; and pass GitHub Actions inputs/outputs via `env:` rather than inline script interpolation.
- Layout mapping: the 3x3 grid exposes 8 item slots with the application tile at cell 4; the 4x4 grid exposes 15 item slots with the application tile at cell 5, which is row 1, column 1. The 4x4 item slots are `0, 1, 2, 4, 6, 8, 9, 10` followed by `3, 7, 11, 12, 13, 14, 15`. Every 4x4 cell is rendered, including unused cells, which use the bordered empty-tile appearance.
- Add or update regression coverage when changing ordering, drag navigation, launch counting, persistence, layout/DPI/animation geometry, CIDA/CLSID/rename validation, icon caching, theme palettes, or the embedded artwork pipeline.
- Use nullable reference types and follow the root `.editorconfig`.
- Startup registration uses the current-user `Run` key with `--startup`. Logon startup must not access this key; manual launch reads first and only requests write access if the command differs. Prefer the installed executable when present, otherwise the current executable. Do not introduce a service or an administrator requirement.
- Install source builds to a stable per-user directory before launch (checking running processes only in the current `SessionId`) and verify the startup command points to the installed executable. Cross-check it through the Windows registry provider; fail on a mismatch with the process-local view and report when independent verification is unavailable. Do not reset user-disabled startup state.

## Repository hygiene

- Never commit `bin`, `obj`, `artifacts`, `TestResults`, `.dotnet-home`, `.nuget`, IDE state, user data, logs, or locally generated executables.
- Keep releases self-contained and single-file for both `win-x64` and `win-arm64`; application-owned runtime assets are embedded.
- Keep launcher artwork reproducible: embed the repository source file directly, preserve animated GIF frames, and keep the application resource name `WineCabinet.Assets.launcher`.
- Both launcher drawing paths use `ArtworkRenderer` contain scaling so the full image stays visible without cropping or aspect-ratio distortion.
- Do not add third-party image packages merely to resize launcher artwork; supported images are decoded at runtime with Windows/.NET `System.Drawing`.
- Keep documentation machine-independent: no local file system paths, local folder names, build output, test logs, screenshots, or claims about a particular local build.

## Documentation

- `README.md` covers what the application does, how to build and run it, user-visible behavior, data storage, and contribution basics.
- `docs/architecture.md` covers components, layout rules, persistence, drag-and-drop, the artwork pipeline, build and release, and failure handling.
- Keep `README.md` and `docs/architecture.md` concise and free of cross-document or cross-section duplication. Describe the project as it is, do not record development-stage notes, change history, or pending decisions, and keep every path either repository-relative or environment-variable based.
