# Research: Mouse Record & Replay (Core Autoclicker)

Feature: `001-mouse-record-replay` | Date: 2026-08-21
Resolves every open technical question from the plan's Technical Context.
No NEEDS CLARIFICATION items remain after this document.

## D1. .NET target version

- **Decision**: C# 13 / .NET 10 (LTS), `net10.0-windows` target framework, WPF.
- **Rationale**: .NET 10 is the current LTS at planning time (Nov 2025 release,
  supported to Nov 2028); .NET 8 reaches end-of-support Nov 2026, i.e., months after
  this project starts. WPF is mandated by the project docs and constitution.
- **Alternatives considered**: .NET 8 LTS (rejected: EOL within the project's likely
  lifespan); .NET Framework 4.8 (rejected: no modern runtime features, worse
  `System.Text.Json` story).

## D2. MVVM scaffolding

- **Decision**: Hand-rolled minimal helpers — `ViewModelBase`
  (`INotifyPropertyChanged`) and `RelayCommand` (`ICommand`) in `Infrastructure/`.
- **Rationale**: The project's own implementation plan specifies exactly this; the
  surface area is tiny (2 files) and keeps third-party dependencies at zero for UI
  plumbing.
- **Alternatives considered**: CommunityToolkit.Mvvm (rejected: unnecessary dependency
  for ~6 view models; can be adopted later without churn since property-change
  contracts are identical).

## D3. Global shortcuts mechanism (kill-path independence)

- **Decision**: `RegisterHotKey` with a dedicated background thread that owns the
  hotkeys and pumps messages (`WM_HOTKEY`). All six shortcuts (F6 pick, F7 record,
  F8 movement toggle, F9 start, F10 stop, F12 kill) register there. Handlers marshal
  work via thread-safe commands; kill sets a cancellation signal directly.
- **Rationale**: `WM_HOTKEY` is delivered to the registering thread's queue, so a
  dedicated pump guarantees shortcut processing even when the WPF UI thread is frozen
  — this is what makes FR-021 and constitution Principle I achievable. Registration
  failures/conflicts are detectable per-key (FR-038).
- **Alternatives considered**:
  - Low-level keyboard hook on the UI thread (rejected: dies exactly when the UI is
    busy — violates Principle I).
  - Low-level keyboard hook on its own thread (viable fallback, rejected as primary:
    heavier system footprint, subject to `LowLevelHooksTimeout` silent eviction if the
    system is loaded; `RegisterHotKey` has no such failure mode).

## D4. Input capture mechanism (recording + pick)

- **Decision**: One `WH_MOUSE_LL` hook installed from a second dedicated message-pump
  thread ("hook thread"). The callback does only three things: read the event, apply
  mode rules, enqueue a timestamped copy into a bounded concurrent queue, return.
  Segment aggregation, row creation, and UI updates happen on worker/UI threads via
  an async drain loop. Pick-mode capture returns nonzero (swallow) solely for the one
  capturing click; recording never swallows anything.
- **Rationale**: LL callbacks share the OS-wide input pipeline; the constitution
  (Principle III) mandates sub-millisecond, non-blocking behavior — achieved by doing
  zero allocation-heavy or lock-contending work inline. A dedicated pump isolates the
  hook from UI stalls (a hung installing thread silently unmatures LL hooks).
  Physical clicks pass through untouched during recording (FR-015), preserving game
  input.
- **Alternatives considered**: Polling `GetCursorPos`/click state on a timer
  (rejected: drops fast clicks at high poll rates, violates SC-004);
  `WH_MOUSE` thread-specific hooks (rejected: global capture requires the LL variant);
  Raw Input (`WM_INPUT`) (rejected: more complex per-window registration, no benefit
  over LL for absolute-position needs).

## D5. Coordinate space & DPI strategy

- **Decision**: All stored and manipulated coordinates are **physical pixels in
  virtual-desktop space** (origin/top-left = `SM_XVIRTUALSCREEN`/`SM_YVIRTUALSCREEN`,
  size = `SM_CXVIRTUALSCREEN`/`SM_CYVIRTUALSCREEN`; negative X/Y valid). The process
  declares **PerMonitorV2** DPI awareness in `app.manifest`, so physical pixels are
  stable across monitors regardless of per-monitor scaling. Synthesis uses
  `MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK` with normalization
  `norm = round((px - vxOrigin) * 65535 / (vw - 1))`. Capture reads cursor position in
  the same space. Bounds validation (FR-008) clamps nothing — it rejects edits outside
  `[vxOrigin, vxOrigin + vw)` × `[vyOrigin, vyOrigin + vh)` with guidance.
- **Rationale**: Matches spec FR-025 and the mixed-DPI edge case; PerMonitorV2 ensures
  "pick on monitor B → replay lands on same visual spot" without per-monitor scale
  compensation math. Pure functions (`CoordinateMath.NormalizeToAbsolute`,
  `TryValidateBounds`) are unit-testable without a display.
- **Alternatives considered**: Primary-monitor-relative math (rejected: breaks
  multi-monitor outright); storing DIPs (rejected: synthetic input needs physical
  pixels anyway, conversion would add drift).

## D6. Playback engine & abort architecture

- **Decision**: `PlaybackEngine` runs the action loop on a dedicated background
  thread. Every wait point (row delay, fixed-speed movement slice ≈ 16 ms,
  inter-point real-time gaps) polls a `CancellationToken` plus a run-phase flag.
  - **Kill** (F12): hotkey thread signals cancellation immediately → all waits
    observe within one slice (≤ ~20 ms worst case, well under the 200 ms budget) →
    engine tears down and reports Idle.
  - **Stop** (F10): sets a graceful-stop flag honored at the next action boundary
    (FR-019); duration expiry uses the same boundary rule (finish current action,
    then stop — FR-023).
  - **Abort-on-manual-move** (optional): while enabled, the existing hook thread
    watches move events; events carrying `LLMHF_INJECTED` (our own synthesis) are
    ignored, any physical move triggers immediate cancellation (kill semantics).
- **Rationale**: Cooperative cancellation checked at fine granularity satisfies
  "interrupt mid-action, mid-movement, mid-delay" without unsafe thread aborts.
  `LLMHF_INJECTED` gives a reliable self-injection discriminator for FR-028's
  "synthesized movement MUST NOT trigger it".
- **Alternatives considered**: `Thread.Abort` (rejected: deprecated/unsafe, corrupts
  state); UI-thread `DispatcherTimer` playback (rejected: freezes with the window —
  kills Principle I); separate hook instance just for runs (unnecessary — one hook
  serves record + pick + abort-watch by mode dispatch).

## D7. Elevation mismatch detection

- **Decision**: `ElevationMonitor` computes (a) own elevation once at startup via
  token query (`TokenElevation`) and (b) foreground-window elevation on demand:
  `GetForegroundWindow` → `GetWindowThreadProcessId` → `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)`
  → `OpenProcessToken` → `GetTokenInformation(TokenElevation)`. Foreground changes
  are observed via `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` on the hook thread's
  pump, plus an initial check at startup. Banner visibility derives from
  `(focusedElevated && !selfElevated)`; re-evaluated ≤ 1 s after each change (SC-007).
- **Rationale**: Event-driven (no polling burn), matches FR-029/030 and project doc §3
  including auto-clear. Limited-information process access works unelevated for most
  processes; access-denied results are treated conservatively (assume elevated → show
  banner) so we fail visible, not silent (Principle II).
- **Alternatives considered**: 500 ms foreground polling (fallback if the WinEvent
  hook fails to install — acceptable degradation, logged); UIAccess tricks (rejected:
  security-sensitive configuration, out of scope).

## D8. Elevation posture of the app itself

- **Decision**: Ship `asInvoker` (unelevated by default) + an explicit
  "Restart as Administrator" menu action that relaunches with `runas` verb after user
  confirmation. No manifest-forced elevation.
- **Rationale**: Project doc §3 forbids silent auto-elevation; the warning-banner UX
  presupposes unelevated operation as the normal case; portable `Profiles\` writes
  must work when the app lives in user-writable locations.
- **Alternatives considered**: `requireAdministrator` manifest (rejected: forces UAC
  on every launch, makes the mismatch banner dead code, contradicts doc §4 intent of
  surfacing mismatches rather than preventing them).

## D9. Profile persistence format & store behavior

- **Decision**: JSON via `System.Text.Json` (source-gen serializer optional), one
  file per profile named `<profile-name>.json` inside `Profiles\` resolved from
  `AppContext.BaseDirectory`. Documented schema v1 (see
  [contracts/profile-schema.md](contracts/profile-schema.md)) with a
  `schemaVersion` field. Saves are atomic: write `*.tmp` → `File.Replace`/
  `Move` over the target. Loads validate required fields/types; malformed or missing
  files are skipped with a visible warning + log entry; the in-editor sequence is
  untouched (FR-035). Reload rescans the folder and reconciles the list without
  discarding unsaved editor content (FR-034).
- **Rationale**: Human-readable hand-editable format is an explicit project-doc
  requirement; atomic write prevents half-written profiles on crash (Principle V);
  skip-and-warn beats fail-hard for folder scans.
- **Alternatives considered**: Single index file (rejected: conflicts with per-file
  portability/hand-editing); binary format (rejected: not human-readable); AppData
  storage (rejected by clarification Q1: portable layout chosen).

## D10. Logging

- **Decision**: Custom minimal rolling file logger in `Logs\clicky-YYYYMMDD.log`
  (UTC-dated, retain last 7 days, best-effort cleanup). Single-writer design: events
  flow through a channel consumed by one writer task; write failures are swallowed
  after first-attempt logging to UI (never throw into callers — FR-039 containment).
- **Rationale**: Zero-dependency, failure-contained, matches portable layout choice;
  SC-011 (UI error also in log ≤ 1 s) is trivially satisfied by writing both paths
  from the same error-reporting helper.
- **Alternatives considered**: Serilog/NLog (rejected: dependency weight and
  configuration surface unjustified for a single-file rolling need).

## D11. Testing stack & targets

- **Decision**: xUnit against pure logic: `CoordinateMath` (normalization, bounds,
  negative-coordinate cases), `HotkeyMap` (fixed set ↔ VK codes, parse/format of key
  identifiers — groundwork for v2 rebinding, satisfying the constitution's "hotkey
  parsing" test mandate), `ProfileSerialization` (round-trip fidelity SC-005 +
  malformed/truncated fixtures SC-006), humanization jitter/offset bounds. UI, hook
  timing, injection accuracy, and kill latency verified manually via
  [quickstart.md](quickstart.md) scenarios, results recorded per constitution VII.
- **Rationale**: Constitution Principle VII draws exactly this line; everything
  touching real input or windows stays manual because automation would be flaky and
  non-representative.
- **Alternatives considered**: End-to-end UI automation (rejected: brittle, low value
  vs. cost for v1); MSTest/NUnit (equivalent; xUnit chosen by convention).

## Gate notes (constitution cross-check)

- D3/D6 together implement Principle I's independent kill path — no feature ships
  without both pieces (tasks must pair them).
- D5 keeps coordinate correctness in pure tested code (Principle II); elevation
  surfacing covered by D7.
- D4/D3 dedicate one pump thread each so a stalled UI cannot stall hooks or hotkeys
  (Principle III).
- D9 implements Principle V exactly (validate-skip-warn + atomic replace).
