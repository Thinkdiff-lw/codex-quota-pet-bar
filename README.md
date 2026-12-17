# CodexQuotaBar

English | [简体中文](README.zh-CN.md)

A lightweight Windows desktop floating quota bar and pixel-pet widget for **OpenAI Codex** (built with pure C# WinForms + GDI+, zero external dependencies, compiled directly with Windows' built-in `.NET Framework`).

![Pixel Pet & Quota Bar Preview](docs/pet-preview.png)

---

## Features

- **6 Switchable Skins** (right-click or click `...` → **皮肤 / Skin**):
  1. **Pixel Desk Pets (`petstage`, default)**: Three pixel mascots (`Clawd`, purple `Cat`, and blue `Whale`) wander independently along the top edge of the Codex input box—blinking, swaying tails, and napping. Remaining quota is mapped to **hunger level**: periodically, on quota changes, or on hover/click, the active mascot holds up a sign (`75% 饱` / `45%` / `18% 好饿!` / `0% · X开饭`). Narrow windows automatically reduce the number of pets to prevent overlap.
  2. **Pixel Pet Sign Bar (`petbar`)**: Compact single-line pill bar with the chosen pixel mascot holding the percentage sign on the left and reset countdown/time on the right.
  3. **Dual Quota & Reset Times (`dualreset`)**: Displays both the 5-hour and weekly quotas paired side-by-side with their respective reset timestamps, adapting cleanly to narrow windows.
  4. **Classic / Apple Pill / Dynamic Island (`classic` / `apple` / `island`)**: Minimalist borderless and rounded pill styles.
- **Selectable Sign-Holding Mascot**: Switch the sign-holding mascot between `Clawd`, `Cat`, and `Whale` from the context menu; left-click a pet for a brief heart reaction.
- **Modern Rounded Context Menu**: Custom borderless rounded popup menu that adapts automatically to light/dark themes, featuring vector icons, active status pill badges, and toggle switches.
- **Hover Details Card & Pace Tick**: Hovering opens a detailed card with a **remaining-time vertical tick mark** on each progress bar (colored bar longer than the tick = plenty of headroom; shorter = burning faster than elapsed time).
- **Low-Quota & Reset Alerts**: Optional one-shot Windows tray notification when a quota drops below `20%` or resets back to full (`≥ 99%`).
- **Independent Position Memory**: The desktop pet stage and toolbar bars remember their dragged positions separately; transparent regions are click-through.

---

## Quick Start

### 1. Build `CodexQuotaBar.exe`
No Visual Studio or extra SDKs required—compile using Windows' built-in `.NET Framework 4.x`:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

This outputs `CodexQuotaBar.exe` in the current directory (run `.\CodexQuotaBar.exe --self-test` to verify built-in unit & rendering checks).

### 2. Launch & Exit
- **Launch**: Double-click `启动额度条.cmd` or run `CodexQuotaBar.exe`.
- **Exit**: Right-click the pets/bar/system tray icon → **退出额度条**, or double-click `退出额度条.cmd`.

---

## Usage Guide

### Appearance & Positioning
- **Theme**: Supports `Auto` (samples surrounding Codex background pixels), `Dark`, and `Light`.
- **Drag to Reposition**: Hold left-click to drag; right-click → **恢复默认位置** to snap back to the default position.
- **Auto-Follow**: Shows automatically when Codex is in the foreground and hides when switching to other apps or minimizing.

### Launch at Windows Sign-In
- Double-click `开启自动跟随.cmd` or toggle **随 Windows 登录启动** in the menu.
- Registers a per-user Windows Task Scheduler task (`CodexQuotaBar-<SID>`) without requiring admin privileges. It stays idle in the tray when Codex is closed and appears automatically once Codex opens.
- To disable, double-click `关闭自动跟随.cmd` or toggle it off in the menu.

### Troubleshooting
- **"Codex not found" or connection failure**: Ensure Codex is signed in locally; if you moved Codex's install location, create `codex-path.txt` containing the full path to `codex.exe`.
- **Diagnostics**:
  - `.\CodexQuotaBar.exe --self-test`: Runs built-in parsing and rendering checks (`test-result.json`).
  - `.\CodexQuotaBar.exe --diagnose`: Checks live Codex connection and window geometry (`diagnostics.json`).

---

## Privacy & Security

- Standalone Windows overlay that never modifies Codex application files.
- Reads quota percentages and reset timestamps only via the local official `codex app-server --stdio` interface—**never reads chat contents, passwords, or API tokens**.
- All local preferences (`settings.json`) and logs (`startup.log`) stay local and are excluded by `.gitignore`.

---

## Acknowledgements

- Pixel mascot sprites and pixel grammar adapted from [RMvdesi/obsidian-prism](https://github.com/RMvdesi/obsidian-prism).
