<div align="center">

<img src="Resources/icon-source/icon_1024.png" width="88" height="88" alt="Barback Icon" />

# Barback for macOS

**A lightweight, menu-bar-resident process manager for your Mac.**  
Hand it your local dev services, tunnels, and scripts — it restarts them on crash, shows status at a glance, and puts logs two clicks away.

[![Release](https://img.shields.io/github/v/release/oyasmi/barback?label=Release)](https://github.com/oyasmi/barback/releases/latest)
[![Platform](https://img.shields.io/badge/Platform-macOS%2014%2B%20(Apple%20Silicon)-lightgrey)](#-installation)
[![Swift](https://img.shields.io/badge/Swift-6-orange)](Package.swift)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache%202.0-blue.svg)](../LICENSE)

[← Back to Overview](../README.en.md) · [简体中文](README.md) · **English**

</div>

---

## Why Barback on macOS?

Named after a bartender's assistant (*barback*) — and a pun on the macOS **Menu Bar** — Barback stays quietly in your status bar without cluttering your Dock or burning battery:

- **Single-process simplicity** — no root daemon, no IPC socket, no hand-edited plist or INI files. Quit Barback and every managed child process exits cleanly with it.
- **Zero third-party dependencies** — pure Swift 6, AppKit/SwiftUI, and system SQLite, compiling down to a **~1 MB** app bundle.
- **Zero overhead at idle** — process exits arrive instantly as kernel `kqueue` events instead of polling loops, and CPU/memory metrics are sampled only while the panel is open.

---

## 📥 Installation

**Requirements**: macOS 14.0 Sonoma or later · Apple Silicon (Intel / Universal 2 builds supported from source).

### Option 1: Download Prebuilt DMG (Recommended)

1. Grab the latest `Barback-<version>-arm64.dmg` from [**GitHub Releases**](https://github.com/oyasmi/barback/releases/latest).
2. Open the disk image and drag **Barback.app** to `/Applications`.
3. Launch Barback — as an `LSUIElement` menu-bar app, it has no Dock icon. Look for the cocktail glass in your menu bar and follow the first-launch guide to set up launch-at-login, notifications, and your first program.

### Option 2: Build from Source

Requires Xcode Command Line Tools (Swift 6):

```bash
git clone https://github.com/oyasmi/barback.git
cd barback/macos
make                             # builds dist/Barback.app and dist/Barback-<version>-arm64.dmg
cp -R dist/Barback.app /Applications/
```

> [!TIP]
> - **First launch on unsigned / self-built bundles**: If Gatekeeper blocks an unsigned build, **right-click `Barback.app` in Finder → Open → Open**.
> - **Universal 2 (Apple Silicon + Intel)**: Run `ARCHS="arm64 x86_64" Scripts/build.sh && Scripts/package.sh`.
> - **Code signing & notarization**: `DEVELOPER_ID_APPLICATION="Developer ID Application: ..." make sign`.

---

## 🖥️ The Menu Bar Panel

Left-clicking the menu bar icon opens Barback's primary workspace. Every everyday action lives directly on the row — **no nested submenus**:

```text
┌─ Left-click panel ─────────────────────────────────────────┐
│ ●2 Running  ○1 Stopped  ◑1 In transition  ⚠1 Failed  ⚙  ⋯ │
│ 🔍 Search                                  (appears at > 8)│
├────────────────────────────────────────────────────────────┤
│ ⓘ Needs Attention 2                                       │
│ ▎◑ api-server                     [■ Stop ]               │
│    Retry 2/3 · Retrying in 12s · Last exit 3 min ago       │
│    ▁▁▁▁▁▁▁▁▃▃▃▃▃▃▃▃▃▃▃▃                                   │
│ ▎⚠ tunnel                         [▶ Start]               │
│    Failed to start · Retried 3 times · Last exit 8 min ago │
│    ⚠ Automatic retries stopped · Exit code 127  View log   │
│ Services 3                                                 │
│ ▎● nslocal                        [  Stop ]               │
│    Running · up 2d3h · CPU total 12.3s · 48.0 MB           │
│ ▎● web-api                        [■ Stop ] [↻] [📄] [⌄]  │
│    Running · up 5h12min · CPU total 4min12s · 212 MB       │
│ One-shot commands 1                                        │
│ ▎✓ backup-db                      [  Run  ]               │
│    Succeeded · Last run 2 h ago · Took 3.4 s · 27 runs     │
├────────────────────────────────────────────────────────────┤
│ ⚠ tunnel Gave up starting · 8 min ago      [▶ Start All][⌄]│
└────────────────────────────────────────────────────────────┘
```

### Thoughtful UI Details

- **Problems float to the top**: Failing, backoff-retrying, and restart-pending services automatically surface in *Needs Attention*. Click any summary chip in the header (e.g. `⚠ 1 Failed`) to filter the list.
- **Calm visual hierarchy**: Healthy rows stay visually quiet at rest; secondary actions (Restart `↻`, Log `📄`, Expand `⌄`) appear on hover or keyboard selection, reserving strong color for rows that genuinely need attention.
- **At-a-glance status bar badge**: The menu-bar glass icon wears a subtle corner badge — **red dot** when something failed, **accent dot** while a one-shot command is running, and **hollow ring** when an expected service is stopped.
- **Inline detail drawer**: Click any row to reveal its command, working directory, log path, config summary, plus quick actions to *Reveal in Finder*, *Copy PID*, or *Edit configuration*.

---

## ✨ Features in Depth

### 1. Long-Running Services

Supervision semantics match `supervisor` under identical field names:

- **Autostart & auto-restart**: Launch with Barback (`autostart`) and restart `never`, `unexpected`, or `always`.
- **Crash-storm protection**: Configurable `startSeconds` liveness window, `startRetries` cap, exponential backoff, and automatic transition to `FATAL` when retries are exhausted.
- **Clean process-group shutdown**: Configurable `stopSignal`, `stopWaitSeconds`, `stopAsGroup`, and `killAsGroup`, escalating automatically to `SIGKILL` on timeout.
- **Crash adoption & sleep reconciliation**: If Barback itself crashes or is `kill -9`'d, the next launch safely re-adopts surviving child processes — verified by **both PID and kernel process start time** to prevent PID-reuse mix-ups — and re-verifies process liveness whenever your Mac wakes from sleep.
- **Cumulative CPU & RSS**: Displays cumulative user + system CPU time (`ms` / `s` / `min` / `h` / `d`) alongside memory footprint for each active run.

### 2. One-Shot Commands & CRON Scheduling

Built for backups, sync scripts, and maintenance tasks that run to completion:

- **Safety & run history**: Optional execution timeout, confirmation prompts for dangerous commands, and per-run history (start time, duration, exit code, outcome, and captured output) automatically trimmed to your retention limit.
- **Lightweight five-field CRON**:
  - Set a five-field expression (`minute hour day-of-month month weekday`) in a command's run rules, or leave blank to run manually only. Supports numbers, `*`, lists `,`, ranges `-`, and `/steps` (`0` or `7` for Sunday; e.g. `0 9 * * 1-5` for weekdays at 9 AM, `*/15 * * * *` for every 15 minutes).
  - Evaluated in your Mac's local time zone **while Barback is running and the Mac is awake**. Missed runs during sleep, shutdown, or app exit are skipped (never stampeded on wake), and overlapping triggers are skipped if the command is still running.
  - All schedules share a single timer armed for the next upcoming deadline — zero background polling.

### 3. Logs, Notifications & Localization

- **Direct-to-disk logging**: Child `stdout`/`stderr` file descriptors write straight to disk (never piped through Barback's own process) with size-based copy-truncate rotation. The built-in viewer supports live tailing and keyword search.
- **Debounced notifications**: Native macOS notifications for service failures, unexpected restarts, and completed commands, backed by a searchable event log.
- **English & Simplified Chinese**: Follows macOS system language by default, or pin either language in *Settings → General → Language* (applies on restart).

---

## ⌨️ Everyday Cheat Sheet

| Goal | How to do it |
| --- | --- |
| **Start / stop a service or run a command** | Left-click menu bar icon → click the row's primary button (or select + `⌘↩`) |
| **View live logs** | Left-click panel → click `📄` on the row (or select + `⌘L`) |
| **Restart a service** | Left-click panel → hover and click `↻` (or select + `⌘R`) |
| **Inspect PID, working directory, or command** | Left-click panel → click the row to expand its drawer (or press `↩`) |
| **Navigate by keyboard** | `↑` `↓` select · `↩` toggle drawer · `⌘↩` primary action · `Esc` clear search / filter / close panel (search auto-focuses when > 8 items) |
| **Add, edit, or delete programs** | Click `⚙` in the panel header, or right-click menu bar icon → *Open configuration window* (`⌘,`) |
| **Open run history, event log, or settings** | **Right-click** the menu bar icon (or `Control`-click, or click `⋯` in the panel header) |
| **Quit Barback (and stop all managed programs)** | Right-click menu → *Quit* (`⌘Q`) |

---

## 🔄 Migrating from `supervisor`

Right-click the menu bar icon and choose **Paste-import from supervisor**. Paste one or more `[program:name]` INI blocks to review a full field-mapping preview before importing:

| `supervisor` field | Barback field | Migration behavior |
| --- | --- | --- |
| `command` | `command` | Leading `sh -c` is automatically converted into `use_shell` |
| `autostart` | `autostart` | **Always forced to `false` on import** so nothing races an active `supervisord` |
| `autorestart` | `autorestart` | `true → always` · `false → never` · `unexpected → unexpected` |
| `exitcodes` / `startsecs` / `startretries` | Same names | Identical semantics |
| `stopsignal` / `stopwaitsecs` / `stopasgroup` / `killasgroup` | Same names | Identical semantics |
| `stdout_logfile` / `stderr_logfile` / `redirect_stderr` | Log path & merge options | `AUTO` maps to default log path; `NONE` discards output |
| `user` / `numprocs` / `process_name` / `umask` … | — | Highlighted as unmappable in the preview with an explanation |

> Importing is completely non-destructive and touches no `supervisor` files on disk. Once imported, run `supervisorctl stop all` and disable `supervisord` before starting your services in Barback.

---

## 🗂️ Data & File Locations

All state lives in standard user-scoped macOS directories (always edit configuration through the GUI):

| Path | Contents |
| --- | --- |
| `~/Library/Application Support/Barback/barback.db` | Program configs, run history, and events (SQLite WAL) |
| `~/Library/Application Support/Barback/backups/` | Automatic JSON configuration backups |
| `~/Library/Logs/Barback/programs/` | Service logs (size-rotated) |
| `~/Library/Logs/Barback/runs/` | Per-run output logs for one-shot commands |
| `~/Library/Logs/Barback/barback.log` | Barback's own diagnostic log |

---

## 🛠️ Building & Architecture

```bash
make                # Default: build Release dist/Barback.app and dist/*.dmg
make build          # Debug build (.build/debug/BarbackApp)
make test           # Full test suite (pure state-machine unit tests + real-process integration tests)
make check-strings  # Verify English/Chinese Localizable.strings parity and format specifiers
make run            # Run debug binary directly (no .app bundle: notifications & l10n bundle skipped)
make clean          # Remove .build and dist
```

> **Automated Releases**: Pushing a `v*` tag that matches `CFBundleShortVersionString` in `Resources/Info.plist` (e.g. `git tag v0.3.5 && git push origin v0.3.5`), or manually dispatching [`.github/workflows/release.yml`](../.github/workflows/release.yml), runs localization checks, tests, packages `.dmg` + `.zip` + `SHA256SUMS.txt` on an Apple Silicon macOS runner, and creates/updates the GitHub Release.

### Source Layout

```text
Sources/BarbackCore    UI-free supervision kernel: pure state-machine reducers, serial Supervisor, posix_spawn process groups, kqueue exit watcher, SQLite store, log rotation, INI importer
Sources/BarbackApp     AppKit/SwiftUI interface: menu bar panel, app menu, configuration editor, log viewer, history & event windows, preferences
Sources/CSQLite        System libsqlite3 modulemap shim
Fixtures/testchild     Controllable test child binary for real-process & crash-recovery tests
Tests/                 CoreTests (pure reducers) · ProcessTests (real processes) · IntegrationTests (end-to-end supervision & crash adoption)
```

`BarbackCore` runs on a single serial dispatch queue with zero AppKit/SwiftUI dependencies and publishes immutable snapshots to the main thread — allowing every state transition, backoff timer, and crash-adoption path to be tested deterministically without a UI.

---

## ⚠️ Known Limitations

- **Unbundled debug runs (`make run`)**: Running outside an `.app` bundle lacks a bundle identifier, so `UNUserNotificationCenter` notifications and login-item registration are skipped and the UI defaults to Chinese. Build the `.app` bundle via `make` for normal use.
- **By design**: No `root`/system daemons, no remote API or CLI client, and no interactive TTY input. Built-in CRON is intended for lightweight user-session tasks while Barback is open and your Mac is awake — use `launchd` for system-level or wake-from-sleep scheduling.

## 📚 Documentation & License

Full engineering specifications (in Simplified Chinese):

- [Requirements](docs/requirements.md) — product scope, user journeys, and itemized specs
- [Architecture & Design](docs/design.md) — state machines, data schema, GUI details, and test strategy
- License: [Apache License 2.0](../LICENSE) © 2026 oyasmi
