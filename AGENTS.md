# AGENTS.md

Repository-wide guidance for AI coding agents and contributors working on **Barback**.

## Overview & Scope

Barback is a native desktop process manager for local developer workloads — supervising long-running background services (auto-restart, backoff, crash-storm protection) and one-shot commands (timeouts, run history, logs) without external config files or background daemons.

Strict non-goals across all platforms:
- **Not a system service manager**: runs strictly under the current standard user session (never `root`, `Administrator`, or `SYSTEM`); does not replace `launchd` daemons, `systemd`, or Windows Services (SCM).
- **Local-only**: zero listening network ports, zero telemetry, no daemon IPC.
- **Non-interactive workloads**: not for interactive TTY programs, Docker containers, or WSL lifecycle management.

## Repository Layout

Barback maintains two independent native platform implementations sharing product philosophy rather than code:

```text
barback/
├── AGENTS.md               # Single source of truth for agent & dev instructions
├── CLAUDE.md               # Pointer to AGENTS.md for Claude Code
├── Makefile                # Compatibility forwarder to macos/Makefile
├── README.md / README.en.md
├── .github/workflows/      # Independent CI & release pipelines
│   ├── ci.yml              # macOS CI (check-strings, swift build -c release, swift test)
│   ├── windows.yml         # Windows CI (build, test, x64/arm64 MSIX & Portable)
│   └── release.yml         # macOS GitHub Release on v* tag / workflow_dispatch
├── macos/                  # Native macOS app (Swift 6, AppKit/SwiftUI, SQLite)
└── windows/                # Native Windows app (C#, .NET 10 LTS, WPF Fluent, SQLite)
```

Boundary rules:
- Keep platform-specific code, tests, resources, scripts, and design docs inside `macos/` or `windows/`.
- Keep shared metadata, license, and GitHub Actions workflows at the repository root.
- **Do not assume macOS constraints apply to Windows** (or vice versa). Intentional platform differences are explicitly recorded in `windows/docs/design.md`.

---

## macOS (`macos/`)

**Status**: Shipping (`v0.3.5`). **Target**: macOS 14+ (Apple Silicon default; Universal 2 optional). **Stack**: Swift 6, SwiftPM, AppKit + SwiftUI, SQLite (`CSQLite` + system `libsqlite3`), zero third-party dependencies.

### Commands

Run from `macos/` (root `Makefile` forwards `all`, `build`, `test`, `run`, `check-strings`, `sign`, `clean` to `macos/`):

```bash
make build          # swift build (debug) — day-to-day development
make test           # swift test — full suite (unit + UI logic + real-process integration)
make run            # swift run BarbackApp — debug run without .app bundle (no notifications/login item)
make check-strings  # Scripts/check-strings.py — verify Chinese-to-English localization parity
make                # Scripts/build.sh + Scripts/package.sh -> dist/Barback.app & dist/Barback-<ver>-arm64.dmg
make clean          # swift package clean && rm -rf .build dist
```

Targeted SwiftPM test execution (from `macos/`):

```bash
swift test --filter ServiceStateMachineTests
swift test --filter ServiceStateMachineTests/testNameHere
```

Packaging notes:
- `Scripts/build.sh` builds `arm64` by default and ad-hoc signs the bundle; override with `ARCHS="arm64 x86_64" Scripts/build.sh` for Universal 2.
- `make sign` (`Scripts/sign-notarize.sh`) requires `DEVELOPER_ID_APPLICATION` and notarization credentials — do not invoke incidentally.

### Test Targets

| Target | Purpose |
| --- | --- |
| `CoreTests` | Fast pure unit tests (state machines, CRON parsing/scheduling, log line assembly, environment parsing, SQLite store, utils). |
| `AppTests` | UI model & interaction tests (`LogTailModelTests`, `PanelInteractionTests`). |
| `ProcessTests` | Real-process tests spawning `Fixtures/testchild` to verify `ProcessHost`, `ExitWatcher`, and `ProcSampler`. |
| `IntegrationTests` | Real `Supervisor` driven via `SupervisorHarness` against scratch DB/logs: lifecycle, SIGTERM escalation, CRON runs, delete-while-running, crash recovery. Slowest target. |

`Fixtures/testchild` supports `--exit-after`, `--exit-code`, `--ignore-term`, `--spawn-children`, `--spam-stdout`, and `--alloc`.

### Architecture

Strictly two targets:
- **`Sources/BarbackCore`** — supervision kernel. **Must never import AppKit or SwiftUI.** All mutable state lives on a single serial dispatch queue (`barback.core`), making it lock-free and exhaustively testable without UI. State changes publish immutable snapshots to the main thread; core never reads state back from UI.
- **`Sources/BarbackApp`** — UI layer (`NSStatusItem` left-click SwiftUI popover / right-click `NSMenu`, config window, log viewer, history, events, preferences, onboarding, supervisor-import sheet). Only reads published snapshots and posts commands to the core queue.

Key `BarbackCore` components:

| Component | Role |
| --- | --- |
| `StateMachine/ServiceStateMachine` | Pure reducer `(runtime, event, config) -> (runtime, [ServiceAction])` with no I/O (`STOPPED`, `STARTING`, `RUNNING`, `BACKOFF`, `STOPPING`, `EXITED`, `FATAL`). |
| `StateMachine/OneshotStateMachine` | Pure reducer for one-shot commands (`IDLE`, `RUNNING`, `SUCCEEDED`, `FAILED`, `TIMEOUT`, `CANCELLED` — no autorestart/backoff). |
| `Supervisor/Supervisor` | Executes reducer actions against real processes, timers, and `Store`; owns crash recovery, autostart, termination, and snapshot publishing. Injectable `logsDir` for tests. |
| `Process/ProcessHost` | `posix_spawn` with `POSIX_SPAWN_SETSID` (session/pgid control for `stopAsGroup`/`killAsGroup`). Intentionally not Foundation `Process`. |
| `Process/ExitWatcher` | `kqueue EVFILT_PROC/NOTE_EXIT` + `waitpid(WNOHANG)` — zero-polling exit detection, also works for adopted orphans after crash recovery. |
| `Process/ProcSampler` | On-demand CPU/RSS sampling, active only while the status panel is open. |
| `Scheduling/CronExpression` & `CronScheduler` | Five-field awake-only CRON scheduling for enabled one-shot commands; single shared wall-clock timer, suspended on sleep, never replays missed occurrences. |
| `Log/LogManager` & `LogLineAssembler` | Child stdout/stderr fds write directly to log files (never piped through Barback); copy-then-truncate rotation keeps open fds valid; `LogLineAssembler` handles incremental UTF-8/ANSI-safe line assembly for viewers. |
| `Store/Store` & `Store/Schema` | Single SQLite WAL database (`PRAGMA user_version` migrations gated independently in `Store.migrateIfNeeded`). Must only be called on `barback.core`. Restores latest JSON config backup on DB corruption. |
| `Import/SupervisorImporter` | Pure-text parser for `supervisor` `[program:x]` INI sections producing non-destructive field-mapping previews. |

### Design Constraints & Invariants

Priority order when trade-offs conflict (`macos/docs/design.md §1`):
1. **Simplicity** — single process, single DB, no daemon, no IPC, no external config file.
2. **Zero overhead at idle** — no polling. The only periodic timers are two 300s timers (30s leeway) for log-size checks and liveness reconciliation; CRON arms a single shared one-shot timer for the next deadline. New periodic timers require strong justification.
3. **Predictable semantics** — fields shared with `supervisor` must preserve the same meaning.
4. **Fault isolation** — a managed process failure must never affect Barback or other managed processes.

Additional invariants:
- **Process identity**: capture `(pid, proc_pidinfo start time)` immediately after `posix_spawn` and validate both everywhere to defeat PID reuse.
- **Timer leeway**: `DispatchSourceTimer` must use generous leeway (≥10% or ≥1s).
- **GUI-only configuration**: never add CLI or external config-file mutation paths outside `Store`.
- **Reducer-first changes**: modify supervision transitions in the pure reducers + `CoreTests` first; update `macos/docs/design.md §3.3` if state transitions change.
- **Code comment conventions**: citations like `design.md §3.3` refer to `macos/docs/design.md`; historical IDs like `ex-F21` document rationale for previously fixed review findings, not open issues.

### Localization (macOS)

- UI strings are authored in Simplified Chinese in Swift sources and serve as lookup keys; English translations live in `macos/Resources/en.lproj/Localizable.strings`.
- SwiftUI view literals localize automatically; values passed as `String` (`NSAlert`, menus, model text, custom view parameters) must use `String(localized:)`.
- Keep format specifiers aligned (`%@`, `%lld` for `Int`, `%d` for `Int32`). Mark intentionally untranslated strings with a trailing `// l10n: ignore`.
- Always run `make check-strings` after touching UI text (also enforced by macOS CI).
- Interface language (`Preferences/AppLanguage.swift`) writes `AppleLanguages` in Barback's defaults domain and takes effect on next launch via `AppRelauncher` (never live-switched).

Key macOS docs: `macos/docs/design.md`, `macos/docs/requirements.md`, `macos/docs/config-window-validation.md`, `macos/docs/interface-validation.md`.

---

## Windows (`windows/`)

**Status**: Development Candidate / Preview (`v0.3.5.0`). **Target**: Windows 10 2004 (`19041`)+ & Windows 11 (`x64` / `ARM64`). **Stack**: C# (`LangVersion` 14), `.NET 10 LTS` (pinned in `windows/global.json`), WPF with official Fluent theme, SQLite (`Microsoft.Data.Sqlite`).

### Commands

On **Windows** (standard non-Administrator PowerShell, from `windows/`):

```powershell
./scripts/build.ps1                                 # Locked restore + x64 Release build (-Architecture arm64 optional)
./scripts/run.ps1                                   # Publishes App + ConsoleHost + Assets to artifacts/dev/<arch>/ and launches
./scripts/test.ps1                                  # Publishes fixtures + runs Core, Storage, and real-Win32 Windows tests
./scripts/test-ui.ps1                               # Runs isolated x64 WPF workbench regression harness + screenshots
./scripts/package-portable.ps1 -Architecture x64    # Self-contained portable ZIP (-FrameworkDependent optional)
./scripts/package.ps1 -Architecture x64             # Unsigned MSIX (-SelfContained / signing params optional)
```

> Never launch `Barback.App` via bare `dotnet run`: `run.ps1` stages `Barback.ConsoleHost.exe` and `Assets/` alongside `Barback.App.exe`, which the app requires at runtime.

On **Linux / macOS** (cross-platform unit tests & managed-code compile check only, from `windows/`):

```bash
dotnet test tests/Barback.Core.Tests -c Release
dotnet test tests/Barback.Storage.Tests -c Release
dotnet test tests/Barback.Windows.Tests -c Release   # Win32-only tests auto-skip on non-Windows
dotnet build Barback.sln -c Release \
  -p:WindowsAppSDKSelfContained=false \
  -p:AppxGeneratePriEnabled=false \
  -p:MicrosoftWindowsAppSDKPackageDir=/tmp/wasdk-placeholder
```

> Non-Windows checks validate managed code and core logic only — they **never** substitute for real Windows x64/ARM64 testing, WPF UI verification, DPAPI, Job Objects, Ctrl+Break, or MSIX release gates (see `windows/docs/implementation-status.md`).

### Architecture

Five production projects in `windows/src/`:

| Project | Role |
| --- | --- |
| `Barback.Core` | Cross-platform (`net10.0`) domain models, pure `Reducer.Apply`, `Reducer.SecondsUntilTick`, single-reader `Channel<SupervisorCommand>` `Supervisor`, `LogCollector`/`LogLineBuffer`/`LogQuota`, `NotificationThrottle`, `AppLog`, `SupervisorImporter`, validation. |
| `Barback.Windows` | Win32 P/Invoke & `SafeHandle` wrappers (`Native.cs`), `WindowsProcessHost`, per-run Job Objects, `CreateProcessW`, PID + creation-time (+ boot-time) verification, restricted named-pipe `HostProtocol`. |
| `Barback.ConsoleHost` | Per-run hidden console host (`Barback.ConsoleHost.exe`) that holds the target's console and delivers directed `Ctrl+Break` without attaching the UI process to consoles. |
| `Barback.Storage` | SQLite WAL `SqliteStore`, schema migrations, versioned run/event queries, online backups (`ConfigurationBackupReader`), and current-user Windows DPAPI secret encryption (`ApplicationEnvironment`). |
| `Barback.App` | Native WPF Fluent 3-column workbench, embedded editor & virtualized log viewer, WinForms `NotifyIcon` tray adapter with status badges, single-instance lock, notifications, recovery wizard. |

Fixtures (`windows/fixtures/`): `Barback.TestChild`, `Barback.CrashHarness`, `Barback.UiHarness`.  
Tests (`windows/tests/`): `Barback.Core.Tests`, `Barback.Storage.Tests`, `Barback.Windows.Tests`.

### Design Invariants & Build Rules

- **Build strictness**: `Directory.Build.props` enforces `TreatWarningsAsErrors=true`, `Nullable=enable`, `Deterministic=true`, and `RestorePackagesWithLockFile=true`. Keep builds at **0 warnings, 0 errors**.
- **Pinned dependencies**: SDK is locked in `windows/global.json`; NuGet versions are managed centrally in `windows/Directory.Packages.props` with `packages.lock.json` restored in `--locked-mode`. Keep `SQLitePCLRaw.bundle_e_sqlite3` pinned at `>= 2.1.13` (security advisory fix).
- **Concurrency & scheduling**: `Supervisor` serializes all state mutations through `Channel<SupervisorCommand>`, uses `ConfigureAwait(false)` on awaits, publishes immutable snapshots to WPF, and schedules wakeups strictly at `Reducer.SecondsUntilTick` deadlines (no polling loops). Log output must never enter the supervisor command channel.
- **Process supervision**: each run gets its own Job Object (no breakaway); Barback does not adopt orphans after crash (Job closes clean them up, runs are marked interrupted, eligible services restart). Elevated/Administrator launches are explicitly refused (`asInvoker`).
- **Logs & secrets**: stdout/stderr are drained asynchronously through bounded buffers with `.gaps` markers so child processes never block on full pipes. Sensitive environment variables are encrypted via current-user DPAPI, redacted in exports/diagnostics, and marked `NeedsInput` if undecryptable.
- **Localization**: maintain exact key parity between `windows/src/Barback.App/Resources/Strings.resx` (English) and `Strings.zh-Hans.resx` (Simplified Chinese).

Key Windows docs: `windows/README.md`, `windows/docs/design.md`, `windows/docs/ui-redesign.md`, `windows/docs/interaction.md`, `windows/docs/validation.md`, `windows/docs/windows-test-runbook.md`, `windows/docs/implementation-status.md`, `windows/docs/adr-msix-virtualization.md`.

---

## CI, Versioning & Releases

- **macOS CI** (`.github/workflows/ci.yml`): runs on `macos-15` (`Scripts/check-strings.py`, `swift build -c release`, `swift test`).
- **Windows CI** (`.github/workflows/windows.yml`): runs on `windows-2025` when `windows/**` changes (`build.ps1`, `test.ps1`, plus `x64` & `arm64` MSIX and Portable ZIP packaging).
- **Release** (`.github/workflows/release.yml`): triggered by `v*` tag push or `workflow_dispatch`. Validates that tag `v<version>` matches `macos/Resources/Info.plist` `CFBundleShortVersionString`, builds/verifies macOS `arm64` `.dmg` & `.zip`, generates `SHA256SUMS.txt`, and publishes the GitHub Release.

Version bump locations:
- **macOS**: `macos/Resources/Info.plist` (`CFBundleShortVersionString` & `CFBundleVersion`), `macos/README.md`, `macos/README.en.md`, root `README.md` / `README.en.md`.
- **Windows** (4-part `x.y.z.0`): `windows/packaging/AppxManifest.xml`, `windows/src/Barback.App/app.manifest`, `windows/scripts/package.ps1`, `windows/scripts/package-portable.ps1`, `windows/README.md`, root `README.md` / `README.en.md`.

---

## Git & Collaboration Conventions

- **Commit messages**: use Conventional Commits with platform scopes when relevant (`feat(macos): ...`, `fix(windows): ...`, `test(macos): ...`, `docs: ...`, `ci: ...`, `chore: ...`). Write a concise imperative subject line; add a blank line and body explaining *why* for non-trivial changes.
- **No attribution trailers**: **never add `Co-Authored-By:`** or any similar AI signature/trailer to commit messages.
- **Clean commits**: do not commit build outputs or local evidence (`macos/.build/`, `macos/dist/`, `windows/artifacts/`, `windows/dist/`, `windows/TestResults/`, `bin/`, `obj/`). Stage only files relevant to the current task.
- **Honest verification reporting**: explicitly state what was run and on which OS/architecture. Never claim real-Windows, ARM64, or macOS runtime verification when only static or cross-platform checks were executed.
