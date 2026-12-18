# DoorTraining — Deadlock Doorman (2+3) Trainer & Desktop App

[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![Platform](https://img.shields.io/badge/Platform-Windows%20x64-0078D6)](https://github.com/aYSle1d)
[![License: MIT](https://img.shields.io/badge/License-MIT-F0B849.svg)](LICENSE)

**DoorTraining** is a dedicated local training server plugin (built on [Deadworks](https://github.com/Deadworks-net/deadworks)) and native Windows desktop launcher for **Deadlock**, focused on mastering **The Doorman's `Doorway [2]` + `Luggage Cart [3]` kidnap combo**.

---

## Features

- **1-Click Desktop Launcher (`DoorTraining.App`, WPF / .NET 10):**
  - Auto-detects your Steam Deadlock installation (`Registry` + `libraryfolders.vdf`).
  - Automatically deploys Deadworks, `DoorTraining.dll`, locales, and 42 pre-verified 3D spots.
  - Safe `gameinfo.gi` Panorama HUD patching (UTF-8 without BOM + automatic backup) and **1-click Stop & Restore Vanilla** before matchmaking.
  - Built-in native global hotkey listener (`[M]` HUD Menu, `[V]` Quick Restart — active only when `deadlock.exe` is focused, zero background PowerShell windows) and System Tray support.
- **In-Game Panorama HUD Menu:**
  - Filter spots by faction (**Hidden King / Amber** & **Archmother / Sapphire**) and category (`T1`, `T1 Back`, `Walker`, `Long`, `T3`, `Patron`, `Custom`).
  - **1-Tap Exit Door Assist** — spawn facing a verified wall in the exit zone, tap `[2]` once, and immediately teleport to the combat spot.
  - **6 Enemy AI Behaviors:** `Static`, `Lane Strafe`, `Retreat`, `Chase`, `Patrol Route`, `Random Mix`.
  - **Loadout & Zone Modes:** Laning (`2 AP`) vs Full (`20 AP / 50K`), Smart (`ANY`) vs `STRICT` circle detection, automatic Vortex Web grant on non-T1 scenarios.
  - **1-Click Custom Spot Editor** + inline 2-step **Delete** for custom spots + JSON **Import / Export** in the desktop app to share spots with friends.
- **Stats, Ranks & Session History:**
  - Instant combo timer, `D → S+` grading, streaks, live dashboard KPIs, and persistent session history.
- **Multi-Language Support (`EN` / `RU` + Extensible JSON Locales):**
  - Auto-detects OS language on first launch (fallback: English), 1-click switcher in both the in-game HUD and desktop app, per-player persistence by `SteamID64`, and `!dt lang <code>`.

---

## Quick Start (Portable Release)

1. Install **[.NET 10 Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)** (required by `deadworks.exe` to host the C# training plugin).
2. Download **`DoorTraining-Portable.zip`** from the [Releases](https://github.com/aYSle1d/doortraining/releases/latest) page and extract it anywhere.
3. Run **`DoorTraining.App.exe`** (bundles Deadworks, `DoorTraining.dll`, EN/RU locales, 42 verified spots, and the official Deadworks Panorama UI Bootstrap `pak01_dir.vpk`).
4. Verify your Deadlock path (auto-detected) and click **`LAUNCH TRAINING`**.
5. In Deadlock:
   - Press **`[M]`** to toggle the in-game Panorama HUD menu (switch **EN / RU** in the top-right header).
   - Press **`[V]`** for an instant round restart (rebindable in-game or in the desktop app).
6. When finished training, click **`STOP & RESTORE VANILLA`** before queueing normal matchmaking.

---

## In-Game Commands

| Command | Description |
| :--- | :--- |
| `!dt help` | Show all commands |
| `!dt menu` / `/dtm` | Toggle in-game Panorama HUD menu |
| `!dt r` / `/dtr` | Instant attempt restart |
| `!dt next` / `/dtn` | Go to next spot |
| `!dt setup` | Pick Doorman & reset cooldowns |
| `!dt mode <static\|strafe\|retreat\|chase\|patrol\|random>` | Change enemy AI behavior |
| `!dt zone <any\|strict>` | Smart zone vs strict circle detection |
| `!dt kit <lane\|full>` | Laning (`2 AP`) vs Full (`20 AP`) loadout |
| `!dt lang <en\|ru\|...>` | Switch language (saved per player) |
| `!dt spot <new\|player\|target\|strafe\|zone\|save\|list\|del>` | Create, list, or delete custom spots |
| `!dt stats` | Print current session stats & rank |
| `!dt stop` | Stop training |

---

## Adding a New Language

1. Copy [`src/DoorTraining/Locales/en.json`](src/DoorTraining/Locales/en.json) to `<code >.json` (e.g., `de.json`, `es.json`, `zh-cn.json`).
2. Update `meta` (`code`, `name`, `shortName`) and translate the `strings` values (keep `{placeholder}` names unchanged).
3. Drop the file into `<Deadlock>/game/bin/win64/managed/plugins/locales/` — it will be loaded automatically on next reload without recompiling!

---

## Building from Source

### Requirements
- Windows 10/11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Deadworks](https://github.com/Deadworks-net/deadworks/releases) (`v0.6.8+`) extracted into `vendor/deadworks/` (so `vendor/deadworks/game/bin/win64/managed/DeadworksManaged.Api.dll` exists)

### Build Solution
```powershell
dotnet build DoorTraining.sln -c Release
```
If Deadworks is installed inside your Deadlock folder instead of `vendor/deadworks/`, pass the path explicitly:
```powershell
dotnet build DoorTraining.sln -c Release -p:DeadlockManagedDir="C:\Program Files (x86)\Steam\steamapps\common\Deadlock\game\bin\win64\managed"
```

### Build Portable Package (`.exe` + `.zip`)
```powershell
.\scripts\build-portable.ps1
```
Output is generated in `dist/DoorTraining-Portable/` and `dist/DoorTraining-Portable.zip`.

---

## Safety & Disclaimer

- Runs strictly on a **local `-insecure` Deadworks dedicated server** (`127.0.0.1`).
- **Zero memory injection / zero client DLL modification.**
- Always click **`STOP & RESTORE VANILLA`** (which removes the `gameinfo.gi` addon block) before joining official Valve matchmaking.
- Not affiliated with Valve Corporation. Built on the MIT-licensed [Deadworks](https://github.com/Deadworks-net/deadworks) framework.

---

## Кратко на русском

**DoorTraining** — тренажёр комбо **The Doorman (`2` Дверь + `3` Тележка)** для **Deadlock** на базе локального сервера [Deadworks](https://github.com/Deadworks-net/deadworks) (0 ms пинг) с полноценным внутриигровым Panorama HUD-меню и нативным десктоп-лаунчером на C# (.NET 10 + WPF).

- **Быстрый запуск:** установите [.NET 10 Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/10.0), скачайте `DoorTraining-Portable.zip` из [Releases](https://github.com/aYSle1d/doortraining/releases/latest), распакуйте и запустите `DoorTraining.App.exe` → нажмите **«ЗАПУСТИТЬ ТРЕНИРОВКУ»** (Deadworks, плагин, 42 спота и клиентский Panorama UI Bootstrap уже внутри архива).
- **В игре:** **`[M]`** — открыть/закрыть HUD-меню (переключатель **EN / RU** в шапке), **`[V]`** — мгновенный рестарт попытки.
- **Перед матчмейкингом:** нажмите **«СТОП И ВЕРНУТЬ ВАНИЛЛУ»**, чтобы вернуть оригинальный `gameinfo.gi`.

Author: [https://github.com/aYSle1d](https://github.com/aYSle1d)
