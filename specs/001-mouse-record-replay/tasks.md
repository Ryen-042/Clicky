---

description: "Task list for Clicky feature 001-mouse-record-replay"
---

# Tasks: Mouse Record & Replay (Core Autoclicker)

**Input**: Design documents from `/specs/001-mouse-record-replay/`

**Prerequisites**: plan.md ✅, spec.md ✅, research.md ✅, data-model.md ✅,
contracts/ ✅, quickstart.md ✅

**Tests**: Included — constitution Principle VII mandates unit tests for coordinate
math, hotkey parsing, and profile serialization. UI/input-timing behavior is
validated manually via quickstart.md scenarios (tracked as explicit tasks).

**Organization**: Tasks grouped by user story (US1–US7 from spec.md priorities).

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies)
- **[Story]**: Owning user story (US1…US7)
- All paths relative to repository root

## Path Conventions

Single desktop project: `src/` (WPF app) + `tests/` (xUnit) per plan.md structure.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Project initialization and basic structure

- [x] T001 Create solution `Clicky.sln` with WPF project `src/Clicky.csproj`
      (`net10.0-windows`, `UseWPF=true`) plus DPI manifest `src/app.manifest`
      (`asInvoker` requestedExecutionLevel + `PerMonitorV2` dpiAwareness) per
      plan.md/research D1/D8
- [x] T002 [P] Create xUnit test project `tests/Clicky.Tests.csproj` targeting
      `net10.0-windows`, referencing `src/Clicky.csproj`
- [x] T003 [P] Create MVVM helpers `src/Infrastructure/ViewModelBase.cs`
      (INotifyPropertyChanged base) and `src/Infrastructure/RelayCommand.cs`
      (sync/async ICommand) per research D2
- [x] T004 [P] Create portable-path helper `src/Infrastructure/AppPaths.cs`
      exposing `ProfilesDirectory` and `LogsDirectory` resolved from
      `AppContext.BaseDirectory` with directory-ensure-on-demand semantics
      (clarification Q1/Q5)

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Models, geometry, hotkeys, capture core, and app shell that ALL user
stories depend on

**⚠ CRITICAL**: No user story work can begin until this phase is complete

- [x] T005 [P] Create enums `src/Models/Enums.cs`: `ActionType`, `MouseButton`,
      `RowOrigin`, `SpeedMode`, `RunMode`, `RunPhase`, `CaptureKind`
      (`None`, `PickPosition`, `RecordClicksOnly`, `RecordMovement`, `AbortWatch`)
      per data-model.md
- [x] T006 [P] Create `src/Models/PointSample.cs` (X, Y, TOffsetMs with
      monotonicity helper) per data-model.md
- [x] T007 Create `src/Models/ActionRow.cs`: abstract ActionRow (Id, Type, X, Y,
      DelayMs, Origin) + ClickRow (Button) + MoveRow (Points, SpeedMode,
      FixedSpeedPxPerSec=500 default, EndClickButton nullable) with
      `Validate(Rect bounds)` returning guidance strings per data-model.md rules
- [x] T008 [P] Create `src/Models/RunSettings.cs` (Mode/CycleCount/DurationSeconds/
      AbortOnManualMove=false) and `src/Models/HumanizationSettings.cs`
      (DelayJitterEnabled=false, JitterPercent=20, PositionOffsetEnabled=false,
      OffsetRadiusPx=10) with range validation per data-model.md
- [x] T009 [P] Create `src/Models/Profile.cs` aggregate (Name, SchemaVersion=1,
      Rows, RunSettings, Humanization, SavedAtUtc) per data-model.md
- [x] T010 Create `src/Services/VirtualDesktop.cs`: `IVirtualDesktopMetrics` +
      P/Invoke impl querying SM_XVIRTUALSCREEN family (physical-pixel bounds Rect)
      per research D5
- [x] T011 [P] Create `src/Services/CoordinateMath.cs`: pure
      `NormalizeToAbsolute`, `IsInBounds(out guidance)`, `ApplyOffset(origin,
      radiusPx, rng)` with in-bounds clamp per contracts/internal-services.md
- [x] T012 [P] Write unit tests `tests/CoordinateMathTests.cs`: normalization
      round-trip incl. negative-coordinate monitors, mixed-bounds rejection
      messages, offset clamp staying in-bounds, 0..65535 edge pixels
- [x] T013 Create `src/Services/HotkeyMap.cs`: fixed defaults
      (Pick=F6, Record=F7, Movement=F8, Start=F9, Stop=F10, Kill=F12),
      `Parse("F12")→VK` / `Format(VK)→name` pure functions per research D3/D11
- [x] T014 [P] Write unit tests `tests/HotkeyMapTests.cs`: all six defaults map
      correctly, parse/format round-trip, unknown keys rejected
- [x] T015 Create `src/Services/LogService.cs`: rolling daily UTC file
      `Logs\clicky-YYYYMMDD.log`, 7-day retention cleanup, channel-based
      single-writer, failures swallowed (never throw) per research D10 / FR-039
- [x] T016 Create `src/Services/RunStateService.cs`: owns `Current` RunPhase,
      raises PhaseChanged, exposes ActiveRunMode; transitions only via documented
      methods per contracts/internal-services.md (Principle IV)
- [x] T017 Create `src/Services/HotkeyService.cs`: RegisterAll/UnregisterAll +
      Pressed event on a dedicated message-pump thread (NOT the UI thread), per-key
      success/conflict result map, per research D3 / contracts
- [x] T018 Create `src/Services/InputCapture.cs` core: WH_MOUSE_LL hook installed
      from a dedicated pump thread, timestamped-event enqueue into bounded
      concurrent queue with async drain (drop policy: ClickObserved events are
      NEVER dropped under input flood — grow or briefly block instead; only
      movement samples may be coalesced, per SC-004),
      Start(CaptureKind)/Stop, events
      ClickObserved/MoveSampled raised OFF the hook thread per research D4;
      callback body MUST remain non-blocking (Principle III)
- [x] T019 Create app shell: `src/App.xaml(.cs)` composition root (service
      instantiation + shutdown cleanup hooks) and `src/Views/MainWindow.xaml`
      always-on-top window with toolbar strip, elevation-banner area, action-list
      area, run-indicator area (layouts only, no behaviors yet)
- [x] T020 Create `src/ViewModels/MainViewModel.cs` skeleton: holds
      RunStateService display binding (Idle/Running/Stopping indicator text/color),
      LogService reference, command placeholders

**Checkpoint**: Foundation ready — user story implementation can begin. Kill-path
components (T017 hotkey thread) exist but no feature uses them yet.

---

## Phase 3: User Story 1 — Build & Edit an Action Sequence Manually (Priority: P1) 🎯 MVP Core

**Goal**: User picks screen positions into an ordered, fully editable sequence

**Independent Test**: Pick three positions, verify three correct ordered rows,
edit fields, reorder, delete one — delivers a hand-built ready-to-run sequence
(quickstart.md scenario 1)

### Implementation for User Story 1

- [x] T021 [P] [US1] Create `src/ViewModels/ActionRowViewModel.cs`: wraps
      ActionRow exposing editable X/Y/DelayMs/Button, Origin flag for styling,
      MoveUp/MoveDown/Delete relay commands with can-execute guards
- [X] T022 [US1] Implement sequence editing in `src/ViewModels/MainViewModel.cs`:
      ObservableCollection\<ActionRowViewModel\>, AddClickRowAtEnd (default Left),
      move/delete operations mutating order directly, coordinate edits validated
      via CoordinateMath.IsInBounds with rejection guidance (FR-005, FR-007,
      FR-008); MoveRow endpoint X/Y edits reconcile the stored path by rewriting
      the last PointSample and proportionally rescaling intermediate samples so
      the path invariant (data-model.md #2) holds (UND-1 remediation)
- [X] T023 [US1] Implement pick-position session in MainViewModel + extend
      `src/Services/InputCapture.cs` with PickPosition kind: arm on demand, swallow
      exactly ONE capturing click (LL-hook return nonzero), append row with cursor
      coordinates, auto-disarm; re-press cancels with no row (FR-001..FR-004)
- [X] T024 [US1] Build action-list UI in `src/Views/MainWindow.xaml`:
      ItemsControl/DataTemplate rows with editable X/Y/delay TextBoxes, MouseButton
      ComboBox (Left/Right/Middle/X1/X2), up/down/delete buttons, and for MoveRow
      templates a SpeedMode toggle (Fixed/RealTime) plus FixedSpeedPxPerSec
      numeric editor (FR-009 UI), row style
      DataTrigger keyed on Origin (visual distinction ready for US3) (FR-006,
      FR-010)
- [ ] T025 [US1] Wire Pick button command + register F6 through HotkeyService in
      App composition; manually verify quickstart.md scenario 1 end-to-end and
      record results (FR-001)
      *(Wiring complete: command bound, F6 registered, hotkey dispatches to
      TogglePickPosition. Scenario 1 execution requires a human operator —
      pending.)*

**Checkpoint**: User Story 1 independently functional — sequences can be built and
edited by hand. No playback exists yet.

---

## Phase 4: User Story 2 — Replay with Run Modes & Guaranteed Abort (Priority: P1) 🎯 MVP Safety-Critical

**Goal**: Reliable playback in three modes with stop-at-boundary and an
always-working kill

**Independent Test**: 2-row sequence runs 2 cycles / 10 s / infinite correctly;
stop halts at boundary; kill interrupts mid-movement ≤200 ms even with UI frozen
(quickstart.md scenario 2)

### Implementation for User Story 2

- [X] T026 [US2] Create `src/Services/InputInjector.cs`: SendInput P/Invoke wrapper
      — Click(button,x,y) and MoveTo using CoordinateMath.NormalizeToAbsolute with
      MOUSEEVENTF_ABSOLUTE|MOUSEEVENTF_VIRTUALDESK; SendPath streaming points at
      ~16 ms slices polling CancellationToken (Fixed speed = distance/speed,
      RealTime = inter-point offsets) per research D5/D6
- [X] T027 [US2] Create `src/Services/PlaybackEngine.cs`: background-thread run
      loop over rows honoring DelayMs waits, three RunModes, graceful-stop flag
      honored at action boundaries, duration-expiry finishes current action then
      stops (FR-023), kill token checked between AND within actions (every slice),
      transitions RunStateService Idle→Running→Stopping→Idle per data-model.md
      state machine (FR-017..FR-024)
- [X] T028 [US2] Wire hotkeys F9/F10/F12 in App composition: Start→TryStart
      (ignored while running + empty-sequence refusal message, FR-018), Stop→
      RequestGracefulStop, Kill→Kill() called DIRECTLY on hotkey thread (never
      marshaled to UI) per research D3/D6 gate note (FR-020, FR-021)
- [X] T029 [US2] Bind run controls in MainWindow.xaml + MainViewModel: Start/Stop/
      Kill buttons, live run-phase indicator driven solely by RunStateService.
      PhaseChanged (≤100 ms reflection, FR-026)
- [X] T030 [US2] Implement teardown safety in `src/App.xaml.cs` + PlaybackEngine:
      window close during active run forces Kill, then UnregisterAll hotkeys and
      Stop capture hooks before exit; hook UnregisterAll also on
      DispatcherUnhandledException path (FR-027, Principle III)
- [ ] T031 [US2] Manually verify quickstart.md scenario 2 including frozen-UI kill
      sub-test; record results

**Checkpoint**: MVP viable (build + replay + abort). US1+US2 together deliver the
product's core promise.

---

## Phase 5: User Story 3 — Record Real Mouse Input (Priority: P2)

**Goal**: Passive global capture of clicks and/or movement segments into rows

**Independent Test**: Record 3 clicks (clicks-only), then move→click→move→stop with
movement on — correct row types/order, recorded badges, target apps received real
input (quickstart.md scenarios 3–4)

### Implementation for User Story 3

- [X] T032 [US3] Implement clicks-only recording in MainViewModel consuming
      InputCapture.ClickObserved: each real click appends a ClickRow (position+
      button, Origin=Recorded); no movement captured; nothing swallowed (FR-013,
      FR-015)
- [X] T033 [US3] Implement movement-segment buffering: consume MoveSampled batches
      into an open segment (PointSamples with relative ms offsets); close on click
      → MoveRow with EndClickButton set, immediately open next segment if still
      recording; close on record-toggle without click ends recording (FR-014)
- [X] T034 [US3] Wire record toggle F7 + button and movement toggle F8 + button in
      MainViewModel/MainWindow: record arms/disarms capture sessions, movement
      toggle switches CaptureKind applying to the NEXT segment (FR-011, FR-012)
- [X] T035 [US3] Verify/complete recorded-vs-manual row distinction in
      MainWindow.xaml styles (badge + tinted background via Origin trigger) —
      presentation only (FR-010)
- [ ] T036 [US3] Manually verify quickstart.md scenarios 3–4 (passive capture proof
      included); record results

**Checkpoint**: US1–US3 complete: build, replay, and record all work independently.

---

## Phase 6: User Story 4 — Save, Load & Reload Profiles (Priority: P2)

**Goal**: Named durable profiles with resilient loading and safe overwrites

**Independent Test**: Save → restart → auto-loaded; external file changes appear
after reload; overwrite asks confirmation; corrupt file skipped without crash or
data loss (quickstart.md scenario 5)

### Implementation for User Story 4

- [X] T037 [P] [US4] Create profile DTOs + System.Text.Json serializer config in
      `src/Services/ProfileStore.cs` matching contracts/profile-schema.md exactly
      (schemaVersion=1, discriminator rowType, unknown-member tolerance)
- [X] T038 [P] [US4] Write `tests/ProfileSerializationTests.cs`: round-trip
      fidelity of mixed-type profiles (SC-005) + malformed/truncated/garbage/
      duplicate-id fixture files produce skip-not-crash results (SC-006)
- [X] T039 [US4] Implement ProfileStore behaviors: atomic Save (tmp + File.Replace,
      single-file overwrite), LoadOrScan enumerating `Profiles\*.json` skipping
      invalid files with warning names, Reload rescans preserving editor state,
      and wire startup auto-load into the App composition root (FR-031..FR-035)
- [X] T040 [US4] Build profiles UI in MainWindow.xaml + MainViewModel: profile
      ListBox, Save-As flow prompting name and OVERWRITE CONFIRMATION dialog when
      name exists (only that file replaced), Load selected, Reload command
      (FR-032..FR-034)
- [X] T041 [US4] Surface profiles-folder write failures as named-folder error
      dialog + log entry while keeping load working (edge case, Principle II/V)
- [ ] T042 [US4] Manually verify quickstart.md scenario 5, including the
      stale-name assertion: after an external edit to a loaded profile's file,
      saving over that name overwrites the external version only after the
      confirmation dialog; record results

**Checkpoint**: Sequences survive restarts; bad files can't hurt the app.

---

## Phase 7: User Story 5 — Elevation Mismatch Warning (Priority: P3)

**Goal**: Visible, self-clearing banner when focused window outranks the app

**Independent Test**: Unelevated app + elevated foreground → banner ≤1 s; focus
normal window → clears ≤1 s; elevated app → never shows for elevated targets
(quickstart.md scenario 6)

### Implementation for User Story 5

- [X] T043 [US5] Create `src/Services/ElevationMonitor.cs`: own-token check at
      startup, foreground-window token query (OpenProcess limited-access →
      OpenProcessToken → TokenElevation; access-denied treated AS elevated),
      SetWinEventHook(EVENT_SYSTEM_FOREGROUND) on capture hook thread pump +
      startup re-check, ElevationStateChanged event per research D7 (FR-029)
- [X] T044 [US5] Log elevation-state transitions (self vs foreground, timestamps)
      through LogService in `src/Services/ElevationMonitor.cs` so mismatch
      episodes are diagnosable after the fact (FR-030 diagnostics support)
- [X] T045 [US5] Bind banner visibility in MainWindow.xaml to
      (ForegroundElevated && !SelfElevated) with explanatory text; verify ≤1 s
      show/clear latency (FR-030, SC-007)
- [X] T046 [US5] Add confirmed "Restart as Administrator" action (runas verb
      relaunch, exits current instance) in MainViewModel/menu per research D8
- [ ] T047 [US5] Manually verify quickstart.md scenario 6; record results

**Checkpoint**: Elevation surprises are impossible to miss.

---

## Phase 8: User Story 6 — Abort Run on Manual Mouse Movement (Priority: P3)

**Goal**: Optional instant stop when the user physically moves the mouse mid-run

**Independent Test**: Off → physical moves don't disturb infinite run; On → nudge
stops promptly; own synthesized movement never triggers it; setting persists in
profile (quickstart.md scenario 7)

### Implementation for User Story 6

- [X] T048 [US6] Extend `src/Services/InputCapture.cs` with AbortWatch kind:
      during enabled runs raise PhysicallyMovedDuringWatch ONLY for events WITHOUT
      LLMHF_INJECTED flag; PlaybackEngine subscribes → Kill() semantics (FR-028)
- [X] T049 [US6] Add abort-on-move toggle to settings area of MainWindow.xaml +
      MainViewModel reading/writing RunSettings.AbortOnManualMove (persists with
      profile via existing save path)
- [ ] T050 [US6] Manually verify quickstart.md scenario 7 including
    injected-movement immunity sub-test; record results

**Checkpoint**: Comfort/safety layer complete.

---

## Phase 9: User Story 7 — Humanization (Priority: P3)

**Goal**: Optional randomized jitter/offset making runs less mechanical

**Independent Test**: Off → identical repeats; jitter ±20% → delays vary within
±100 ms cap averaging near base; offset r=10 px → points stay within radius;
settings survive save/reload (quickstart.md scenario 8)

### Implementation for User Story 7

- [X] T051 [P] [US7] Write `tests/HumanizationTests.cs`: jitter respects percent
      AND ±100 ms effective cap, offset stays within radius AND clamped in-bounds,
      disabled settings produce exact passthrough values
- [X] T052 [US7] Integrate humanization into PlaybackEngine/InputInjector click
      execution path: apply delay jitter and position offset per
      HumanizationSettings using CoordinateMath.ApplyOffset + seeded Random (FR-036)
- [X] T053 [US7] Add humanization settings UI group (two toggles + numeric ranges)
      in MainWindow.xaml bound to profile HumanizationSettings (persisted via save)
- [ ] T054 [US7] Manually verify quickstart.md scenario 8; record results

**Checkpoint**: All seven user stories delivered.

---

## Phase 10: Polish & Cross-Cutting Concerns

**Purpose**: Compliance hardening spanning multiple stories

- [X] T055 Create unified error-reporting helper in `src/Infrastructure/ErrorReporter.cs`:
      single call surfaces to UI AND writes LogService ensuring ≤1 s parity (SC-011);
      refactor existing ad-hoc error paths to use it
- [X] T056 Implement input-capture init-failure handling in App composition: clear
      error naming cause, disable Pick/Record/affected hotkeys explicitly, log
      entry (edge case: never silent)
- [X] T057 Surface HotkeyService per-key conflicts in UI (which key, which holder)
      with affected shortcut marked inactive (FR-038)
- [X] T058 Performance pass: enable UI virtualization on action list, enforce
      bounded capture queue backpressure per the never-drop-clicks policy
      (SC-004), measure reload latency at 100-profile folder scale ≤2 s (SC-010),
      profile a 500-action session (SC-004,
      SC-009 responsiveness <100 ms)
- [X] T059 Update `docs/autoclicker-implementation-plan.md` checkboxes for
      completed phases and link specs/001 artifacts from `docs/` notes
- [ ] T060 Execute the FULL quickstart.md manual validation suite (scenarios 1–11
      incl. multi-monitor, mixed-DPI, teardown safety) and record pass/fail
      summary

### Implementation status (automated execution)

All implementation tasks T001–T059 are complete: build succeeds with 0
warnings/0 errors and all 47 unit tests pass (CoordinateMath, HotkeyMap,
Humanization, ProfileSerialization). The remaining unchecked tasks
(T025-verify, T031, T036, T042, T047, T050, T054, T060) are MANUAL GUI
verification scenarios that require a human operator at the machine — they are
left honestly unchecked pending execution per quickstart.md.

---

## Phase 11: Drag Gesture Record & Replay (Enhancement)

**Purpose**: Recognize and faithfully replay a press-hold-move-release gesture as a
true drag, in addition to plain movement (move-then-click) rows.

*These tasks were added after the original 001 task list, on branch
`feature/drag-gesture-record-replay`. Prior US3/US2 behavior (EndClickButton
move-then-click) is preserved unchanged.*

- [x] T061 [US3] Extend `src/Models/ActionRow.cs` MoveRow with an optional
      `StartClickButton` (nullable `MouseButton`) with copy in `DeepCopy`, marking
      a drag whose button is held from the path's start through its end
- [x] T062 [US3] Extend `src/Services/InputCapture.cs` with gesture tracking in the
      RecordMovement path: `GestureDownObserved`/`GestureUpObserved` events,
      `BeginGesture`/`EndGesture`, and a `_gestureHadMove` flag set when held
      movement is sampled (press with movement → drag; press without → click)
- [x] T063 [US3] Implement gesture resolution in
      `src/ViewModels/MainViewModel.cs`: `OnGestureDown`/`OnGestureUp`, closing a
      held-drag path as a MoveRow with `StartClickButton` set
      (`CloseOpenSegmentIntoDrag`), and degrading a static press to a click that
      tags any leading move with `EndClickButton` (preserving move-then-click);
      `FinalizeRecordingStop` resolves a still-open gesture; `ResetCaptureGestureState`
      on record toggles
- [x] T064 [US2] Add `SendDrag` to `IInputInjector` + `src/Services/InputInjector.cs`:
      press button at first point, trace path with injected relative mouse-move
      events (`DragMoveTo` steering), release at last point, always releasing on
      kill/abort; route MoveRow with `StartClickButton` to `SendDrag` in
      `src/Services/PlaybackEngine.cs` (else `SendPath`)
- [x] T065 [US4] Serialize `startClickButton` through
      `src/Services/ProfileStore.cs` `MoveRowDto`/`ToDto`/`MapRow`; add a
      `StartDragBadge` (via `HasStartClick`) in `src/ViewModels/ActionRowViewModel.cs`
      + `src/Views/MainWindow.xaml`; extend `tests/ProfileSerializationTests.cs`
      round-trip for `StartClickButton` and add a backward-compat test
      (`MoveRowWithoutDragFields_LoadsAsPlainMove`)
- [x] T066 [US2] Manually verify drag replay in a draw app (e.g., MS Paint): a
      recorded press-hold-draw-release replays as a held-move trace (verified working);
      see quickstart.md scenario for the drag record/replay validation


---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)** → no dependencies
- **Foundational (Phase 2)** → depends on Phase 1; BLOCKS all user stories
- **US1 (Phase 3)** → first story; depends only on Foundation
- **US2 (Phase 4)** → depends on US1 (needs UI-built sequences to replay; kill-path
  pairing with T017/T028 is mandatory per research gate note)
- **US3–US7 (Phases 5–9)** → depend on US2 being complete (recording appends to the
  same list machinery; abort-watch and humanization hook the engine); mutually
  independent — can proceed in any order or in parallel
- **Polish (Phase 10)** → depends on all desired stories being complete

### Story Dependency Graph

```text
Phase 1 ──> Phase 2 ──> US1 ──> US2 ──┬──> US3 (independent)
                                      ├──> US4 (independent)
                                      ├──> US5 (independent)
                                      ├──> US6 (needs engine kill seam from US2)
                                      └──> US7 (needs engine click path from US2)
                                               │
                                        all ───┴──> Phase 10 (Polish)
```

### Within Each Story

Models/DTOs → services → UI bindings → wiring → manual verification task last.

### Parallel Opportunities

- Phase 1: T002, T003, T004 in parallel after T001
- Phase 2: T005/T006/T008/T009 model cluster; T011+T012 math pair; T014 with T013;
  T018 independent of hotkey work until wiring
- Phases 5–9: five stories can be staffed in parallel once US2 lands
- Within stories: DTO/test pairs marked [P]; UI styling vs. logic tasks often
  separable

---

## Implementation Strategy

### MVP First (US1 + US2)

1. Complete Phase 1 → Phase 2 (foundation, incl. kill-capable hotkey thread)
2. Complete Phase 3 (US1): STOP — validate building/editing works (scenario 1)
3. Complete Phase 4 (US2): STOP — validate replay + kill under load (scenario 2)
4. This is the shippable core autoclicker; defer everything else safely

### Incremental Delivery

Each subsequent phase adds one independently testable capability:
Profiles → Recording → Elevation → Abort-on-move → Humanization → Polish.
After each: run that story's quickstart scenario before proceeding.

### Verification Discipline

- Unit-test tasks may be executed BEFORE their implementation counterparts
  (recommended; constitution VII treats them as merge gates).
- Every story ends with a manual verification task whose results MUST be recorded
  (constitution VII). No story is "done" until its checkpoint passes.

## Notes

- [P] tasks = different files, no incomplete-dependency collisions
- Kill-path invariant (Principle I): T017 + T027 + T028 form one inseparable
  safety chain — never ship a subset
- Commit after each task or logical group; stop at any checkpoint to validate
