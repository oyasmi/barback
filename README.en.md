<div align="center">

<img src="macos/Resources/icon-source/icon_1024.png" width="96" height="96" alt="Barback Icon" />

# Barback

**A native desktop process manager for local developer workloads.**  
Keep your background services and scripts under watch — auto-restart on crash, status at a glance, and logs two clicks away.

[![Release](https://img.shields.io/github/v/release/oyasmi/barback?label=Release)](https://github.com/oyasmi/barback/releases/latest)
[![macOS CI](https://github.com/oyasmi/barback/actions/workflows/ci.yml/badge.svg)](https://github.com/oyasmi/barback/actions/workflows/ci.yml)
[![Windows CI](https://github.com/oyasmi/barback/actions/workflows/windows.yml/badge.svg)](https://github.com/oyasmi/barback/actions/workflows/windows.yml)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache%202.0-blue.svg)](LICENSE)

[简体中文](README.md) · **English**

[Quick Start](#-quick-start) · [Features](#-key-features) · [macOS Guide](macos/README.en.md) · [Windows Guide (中文)](windows/README.md)

</div>

---

## Why Barback?

Every developer ends up running a handful of background processes on their machine: SSH or Cloudflare tunnels, local LLM servers (Ollama / llama.cpp), dev API backends, file sync tools, and database backup scripts.

Leaving them across a dozen terminal tabs or `tmux` panes means an accidental window close kills your stack — or a silent crash goes unnoticed for hours. Moving them to `launchd`, Windows Task Scheduler, or `supervisord` means hand-editing XML/INI files and grepping log files in a terminal just to check if something is alive.

**Barback** (named after a bartender's assistant — and a pun on the macOS *Menu Bar*) turns local process supervision into a quiet, lightweight, native desktop app:

- **Zero config files, zero background daemons** — single-app lifecycle; configure and control everything straight from the UI.
- **Supervisor-grade reliability** — automatic restarts, liveness thresholds, exponential backoff, and crash-storm circuit breaking, with failing services automatically surfaced to the top.
- **100% native per OS** — no 200 MB Electron wrapper. Built natively for macOS and Windows using each platform's own UI toolkit and kernel process primitives.

---

## ✨ Key Features

- **Long-Running Services**
  - Optional launch on startup and configurable auto-restart policies (`never`, `unexpected`, `always`).
  - Liveness window (`startSeconds`), retry caps, exponential backoff, and restart-storm protection (`FATAL` state) so broken configs never spin your CPU.
  - Graceful stop sequences with automatic escalation to force-kill so child process trees never linger.
- **One-Shot Commands**
  - Built for backups, sync jobs, and build scripts that run to completion, with timeout protection and optional confirmation prompts for destructive commands.
  - Preserves per-run execution history (timestamp, duration, exit code, and full output). On macOS, one-shot commands also support lightweight five-field **CRON scheduling**.
- **Built-In Log Viewer & Event History**
  - Automatic size-based rotation for `stdout` / `stderr` logs, paired with a built-in viewer supporting live tailing and keyword search.
  - Structured event log and debounced desktop notifications when services fail, restart unexpectedly, or finish running.
- **One-Step Migration from `supervisor`**
  - Paste `[program:x]` INI sections to preview field mappings and unsupported options before importing — non-destructively and with `autostart` safely disabled by default to prevent port collisions.
- **Bilingual Interface**
  - Full English and Simplified Chinese localization out of the box (follows system language or can be pinned in settings).

---

## 🖥️ Platform Overview

Barback shares the same product philosophy across platforms while embracing native OS conventions, process models, and UI idioms (configuration files and edge behaviors are tailored per OS rather than forced into lowest-common-denominator parity):

| Platform | Status | Tech Stack | Requirements | Experience & Process Model | Documentation |
| --- | --- | --- | --- | --- | --- |
| **macOS** | **Available (`v0.3.5`)** | Swift 6 + AppKit / SwiftUI | macOS 14+ (Apple Silicon; Universal 2 via source build) | Menu-bar-only app (`LSUIElement`), `posix_spawn` process groups, zero-polling `kqueue` exit events, **~1 MB** binary | **[macOS Guide](macos/README.en.md)** · [Design (ZH)](macos/docs/design.md) |
| **Windows** | **Preview** | C# + .NET 10 LTS + WPF Fluent | Windows 10 2004 (19041)+ / Windows 11 (x64 / ARM64) | Fluent Workbench window + System Tray quick panel, per-run Win32 Job Objects, `ConsoleHost` graceful Ctrl+Break, DPAPI secret encryption | **[Windows Guide (ZH)](windows/README.md)** · [Design (ZH)](windows/docs/design.md) |

> [!NOTE]
> **Windows Preview Status**: The Windows implementation has completed core supervision, the native WPF Fluent workbench UI, and unsigned MSIX / Portable ZIP packaging, and is currently a **Development Candidate (Preview)**. Official code-signing certificates and full real-hardware release sign-off are still pending (see [implementation-status.md](windows/docs/implementation-status.md)).

---

## 🚀 Quick Start

### macOS

#### Option 1: Download Prebuilt DMG (Recommended)

1. Download the latest `Barback-<version>-arm64.dmg` from [**GitHub Releases**](https://github.com/oyasmi/barback/releases/latest).
2. Open the disk image and drag `Barback.app` into `/Applications`.
3. Launch Barback — look for the cocktail glass icon in your menu bar and follow the quick onboarding prompt to add your first program.

> If Gatekeeper blocks an unsigned or self-built copy on first launch, **right-click `Barback.app` in Finder → Open → Open**.

#### Option 2: Build from Source

Requires macOS 14+ and Xcode Command Line Tools (Swift 6):

```bash
git clone https://github.com/oyasmi/barback.git
cd barback/macos
make                             # builds macos/dist/Barback.app and .dmg
cp -R dist/Barback.app /Applications/
```

For keyboard shortcuts, panel details, and `supervisor` migration instructions, see the 👉 **[macOS Guide](macos/README.en.md)**.

---

### Windows (Preview)

Run from a standard (non-Administrator) PowerShell session with the `.NET 10 SDK` specified in `windows/global.json`:

```powershell
git clone https://github.com/oyasmi/barback.git
cd barback/windows

# Build and launch the workbench in development mode
./scripts/build.ps1
./scripts/run.ps1
```

To create a **Portable ZIP** (no installation required) or an unsigned MSIX package:

```powershell
# Self-contained portable ZIP — extract and run Barback.App.exe directly
./scripts/package-portable.ps1 -Architecture x64

# Framework-dependent unsigned MSIX (~16 MB; requires .NET 10 Desktop Runtime)
./scripts/package.ps1 -Architecture x64
```

For workbench usage, DPAPI secret variables, backup/recovery, and build options, see the 👉 **[Windows Guide (Chinese)](windows/README.md)**.

---

## 📂 Repository Layout

```text
barback/
├── macos/          # Native macOS app (Swift 6, AppKit/SwiftUI, tests & packaging scripts)
├── windows/        # Native Windows app (C#, .NET 10, WPF, Job Object host & packaging scripts)
├── .github/        # GitHub Actions CI workflows (independent macOS & Windows pipelines)
├── Makefile        # Root convenience proxy (forwards make build / test / clean to macos/)
└── LICENSE         # Apache License 2.0
```

## 🛠️ Scope & Non-Goals

Barback is purpose-built for **user-session developer workloads on your personal machine**:

- **Not a system service manager**: Runs strictly under your standard user account (never `root`, `Administrator`, or `SYSTEM`), and does not replace OS-level init systems (`launchd` daemons, `systemd`, or Windows Services).
- **Local-only & private**: Zero listening network ports, zero telemetry, and no background daemon IPC.
- **Non-interactive processes**: Designed for headless background services and scripts — not interactive CLI tools requiring TTY input, Docker containers, or WSL lifecycle management.

## 📄 License

Licensed under the [Apache License 2.0](LICENSE) © 2026 oyasmi.
