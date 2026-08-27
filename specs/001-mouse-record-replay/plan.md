# Implementation Plan: Mouse Record & Replay (Core Autoclicker)

**Branch**: `001-mouse-record-replay` | **Date**: 2026-08-21 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `/specs/001-mouse-record-replay/spec.md`

**Note**: This template is filled in by the `/speckit.plan` command; its definition describes the execution workflow.

## Summary

Build "Clicky", a Windows WPF desktop app that records and replays mouse actions
(clicks and movement paths) as an editable sequence persisted in named profiles.
Technically: Win32 interop (`SendInput` synthesis, `WH_MOUSE_LL` passive capture,
`RegisterHotKey` global shortcuts on dedicated threads), virtual-desktop coordinate
math with mixed-DPI support, a playback engine whose kill shortcut operates on a
thread independent of the UI, resilient JSON profile storage, and elevation-mismatch
detection surfaced in the UI.

## Technical Context

**Language/Version**: C# 13 on .NET 10 (LTS) — current LTS at planning time; WPF
desktop workload

**Primary Dependencies**: WPF (built-in); Win32 via P/Invoke (`SendInput`,
`SetWindowsHookEx`, `RegisterHotKey`, `SetWinEventHook`, virtual-screen metrics);
`System.Text.Json` (profiles); xUnit (tests). No third-party input-injection or
hooking libraries (constitution Platform Constraints)

**Storage**: File-based — portable `Profiles\*.json` next to the executable
(human-readable, atomic writes); rolling log files in `Logs\`

**Testing**: xUnit unit tests for coordinate math, hotkey parsing/validation,
profile serialization (incl. malformed-input cases), humanization bounds; manual
verification for UI/timing-sensitive behavior (per constitution Principle VII)

**Target Platform**: Windows 10 1809+ and Windows 11, x64; PerMonitorV2 DPI
awareness; runs unelevated by default (`asInvoker`) with an explicit
"Restart as Administrator" action

**Project Type**: Desktop application (single WPF project + test project)

**Performance Goals**: Kill shortcut halts synthesized input ≤ 200 ms including
mid-movement (SC-003); hook callbacks never block (sub-millisecond enqueue-and-
return); UI interaction acknowledged < 100 ms during infinite runs (SC-009); run-
state indicator reflects changes within 100 ms (SC-008); zero dropped clicks in
sessions up to 500 actions (SC-004)

**Constraints**: Always-on-top main window; kill path MUST work while the UI thread
is frozen (Principle I); coordinates are absolute virtual-desktop physical pixels
(negative valid, mixed-DPI safe); fixed shortcuts F6/F7/F8/F9/F10/F12; one active
run at a time; synthetic input never disguised (explicit non-goal)

**Scale/Scope**: Single-user desktop tool; sequences up to thousands of movement
points; up to 100+ profiles; 39 functional requirements across 7 user stories

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| # | Principle | Status | How the design satisfies it |
|---|-----------|--------|------------------------------|
| I | Safety First: Guaranteed Abort | PASS | Kill hotkey registered via `RegisterHotKey` on a dedicated message-pump thread that never depends on the WPF UI thread; kill sets a cancellation signal consumed by the playback engine between and *within* actions (movement interpolator checks every step). No playback feature exists without this path (FR-020/021). |
| II | Input Simulation Correctness | PASS | All math in full virtual-desktop space (`SM_XVIRTUALSCREEN` family), normalized 0–65535 with `MOUSEEVENTF_VIRTUALDESK`; pure `VirtualDesktopMetrics`/`CoordinateMath` classes under unit test. Elevation mismatch detected (own token + foreground process token) and shown as persistent auto-clearing banner (FR-029/030); injection failures logged + surfaced. |
| III | System Stability: Defensive Hooks | PASS | `WH_MOUSE_LL` callback only timestamps and enqueues into a concurrent buffer, returns immediately; all aggregation on worker threads. Unhook/unregister paths wired into normal exit, `Application.Exit`, and `AppDomain.UnhandledException`. |
| IV | UI State Fidelity | PASS | Single `RunStateService` owns run lifecycle (Idle/Running/Stopping); view models subscribe to its change notifications — no timers or duplicated flags. |
| V | Resilient Persistence | PASS | Load validates schema, skips malformed files with visible warning + log, never touches in-editor sequence; saves atomic via temp-file + replace. |
| VI | Explicit Confirmation | PASS | Overwriting an existing profile name requires confirmation dialog; only that file replaced (FR-032). |
| VII | Test Strategy | PASS | Unit tests mandated for `CoordinateMath`, hotkey parser (`F12` → VK code mapping), profile serialization round-trip + malformed fixtures; UI/input-timing behavior validated manually via quickstart.md scenarios. |

**Post-design re-check (after Phase 1)**: Re-evaluated against data-model.md,
contracts/, and quickstart.md — all seven principles still hold; no violations
introduced. See gate notes in research.md (D3, D4, D6).

## Project Structure

### Documentation (this feature)

```text
specs/001-mouse-record-replay/
├── plan.md              # This file (/speckit.plan command output)
├── research.md          # Phase 0 output (/speckit.plan command)
├── data-model.md        # Phase 1 output (/speckit.plan command)
├── quickstart.md        # Phase 1 output (/speckit.plan command)
├── contracts/           # Phase 1 output (/speckit.plan command)
│   ├── profile-schema.md
│   └── internal-services.md
└── tasks.md             # Phase 2 output (/speckit.tasks command - NOT created by /speckit.plan)
```

### Source Code (repository root)

```text
src/
├── Clicky.csproj            # WPF executable (net10.0-windows)
├── app.manifest             # asInvoker + PerMonitorV2 DPI awareness
├── App.xaml(.cs)            # Startup/shutdown wiring, global cleanup hooks
├── Models/
│   ├── ActionRow.cs         # ClickRow / MoveRow hierarchy
│   ├── Profile.cs           # Sequence + run settings + humanization
│   └── Enums.cs             # MouseButton, RowOrigin, SpeedMode, RunMode, ...
├── Services/
│   ├── VirtualDesktop.cs    # Bounds queries + normalization (pure, unit-tested)
│   ├── CoordinateMath.cs    # Pure transforms (unit-tested)
│   ├── InputInjector.cs     # SendInput wrapper (clicks, moves)
│   ├── InputCapture.cs      # WH_MOUSE_LL recorder + pick-mode swallower
│   ├── HotkeyService.cs     # RegisterHotKey on dedicated pump thread
│   ├── HotkeyMap.cs         # Fixed defaults + VK parsing (pure, unit-tested)
│   ├── PlaybackEngine.cs    # Run loop, cycles/duration/infinite, stop/kill
│   ├── RunStateService.cs   # Single source of truth for run lifecycle
│   ├── ElevationMonitor.cs  # Own token + foreground window token watcher
│   ├── ProfileStore.cs      # Load/save/rescan, atomic writes, malformed skip
│   └── LogService.cs        # Rolling file logger, failure-contained
├── ViewModels/
│   ├── MainViewModel.cs
│   └── ActionRowViewModel.cs
├── Views/
│   └── MainWindow.xaml      # Always-on-top shell: toolbar, list, banner
└── Infrastructure/
    ├── ViewModelBase.cs     # Hand-rolled INotifyPropertyChanged
    ├── RelayCommand.cs       # Hand-rolled ICommand
    └── AppPaths.cs           # Portable Profiles/Logs folder resolution

tests/
└── Clicky.Tests/            # xUnit
    ├── CoordinateMathTests.cs
    ├── HotkeyMapTests.cs
    ├── ProfileSerializationTests.cs   # Round-trip + malformed fixtures
    └── HumanizationTests.cs
```

**Structure Decision**: Single-project desktop app plus one xUnit test project
(matches the phased implementation plan in `docs/autoclicker-implementation-plan.md`
and keeps Win32 interop in one reviewable `Services/` layer). `Profiles\` and
`Logs\` are created at runtime beside the executable (clarified in Session
2026-08-21), resolved from `AppContext.BaseDirectory`.

## Complexity Tracking

> **Fill ONLY if Constitution Check has violations that must be justified**

No constitution violations; table intentionally empty.
