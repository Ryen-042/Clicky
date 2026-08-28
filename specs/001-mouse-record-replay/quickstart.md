# Quickstart: Build, Run & Validate

Feature: `001-mouse-record-replay` | Date: 2026-08-21

Validation guide proving the feature works end-to-end. Automated checks first
(unit tests), then manual scenarios mapped to spec acceptance criteria. Record
manual results per constitution Principle VII.

## Prerequisites

- Windows 10 1809+ or Windows 11 (x64)
- .NET 10 SDK
- At least one display; **multi-monitor setup recommended** for scenarios 9–10
- A second application to click into (e.g., Notepad) and Task Manager (elevated)
  for the elevation scenario

## Build & automated tests

```powershell
dotnet build src/Clicky.csproj -c Debug          # expect: Build succeeded, 0 warnings policy
dotnet test tests/Clicky.Tests.csproj            # expect: all green —
                                                 #   CoordinateMathTests        (normalization, bounds, negative coords)
                                                 #   HotkeyMapTests             (F6..F12 defaults, parse/format)
                                                 #   ProfileSerializationTests  (round-trip + malformed fixtures)
                                                 #   HumanizationTests          (jitter bounds, offset radius/clamp)
```

## Run

```powershell
dotnet run --project src/Clicky.csproj
# First run creates Profiles\ and Logs\ next to the executable (AppContext.BaseDirectory).
```

## Manual validation scenarios

### 1. Pick position builds a sequence (US1 / SC-001)

1. Launch app. Press F6 (or Pick button).
2. Click three distinct spots in another window.
3. **Expect**: exactly three Click rows appended in order; coordinates match the
   clicked spots; button = Left; pick mode exits after each capture; the capturing
   clicks did NOT reach the other window (FR-004). Pressing F6 again mid-pick cancels
   with no row added.
4. Edit one row's X/Y/button/delay. Move a row down. Delete a row.
   **Expect**: list reflects changes instantly; order is execution order.

### 2. Replay modes + stop + kill (US2 / SC-002, SC-003)

1. Set mode Cycles=2 on the 3-row sequence; press F9.
   **Expect**: sequence executes exactly twice, then auto-stops; indicator returns
   to Idle within 100 ms of the final action (SC-008).
2. Mode Duration=5s; press F9; note the action executing at the 5 s mark.
   **Expect**: that action completes, no further actions run.
3. Mode Infinite; press F9; press F10 during it.
   **Expect**: halts after current action.
4. Start Infinite over a long movement row; while the cursor is visibly traveling,
   press F12.
   **Expect**: motion ceases immediately (≤ 200 ms), indicator → Idle (SC-003).
5. Freeze test: start Infinite, then hang the UI deliberately (e.g., open a modal
   loop via a debug break or long synchronous operation in a dev build); press F12.
   **Expect**: input still stops — kill never depends on the UI thread (FR-021).

### 3. Recording clicks-only (US3)

1. Ensure movement toggle OFF (F8 state visible in UI). Press F7.
2. Click 3 times across other applications.
3. **Expect**: 3 Click rows, correct positions/buttons, flagged as recorded
   (visually distinct from manual rows); no movement rows; the real apps received
   every click (recording is passive).

### 4. Recording with movement & drag (US3 / FR-014, FR-014a)

1. Toggle movement ON (F8). Press F7. Move the mouse in a slow arc, then click;
   move again, press F7.
   **Expect**: two Move rows — first ends with an attached click
   (`EndClickButton` set), second without; a new segment started after the click;
   recorded badge present; path point counts reflect the arcs.
2. **Drag record**: with movement ON, press F7. In a drawing app (e.g., MS Paint)
   press and hold the left button, draw a shape, then release. Press F7.
   **Expect**: a single drag row appears (visually badged "drag"), with
   `startClickButton` set to Left; NOT a click at the start point; no standalone
   click row for the drag.
3. **Drag replay**: replay the recorded sequence over Paint with a fresh brush.
   **Expect**: the cursor traces the recorded shape while the button is held the
   whole way, reproducing the drawing (FR-024a); pressing F12 mid-drag stops it and
   the button is released (no stuck button).
4. **Plain move stays intact**: verify the plain move-then-click rows from step 1
   still replay as before (no press at the start of a non-drag move).

### 5. Profiles save/load/reload (US4 / SC-005, SC-006, SC-010)

1. Save current sequence as "Test Alpha". **Expect**: `Profiles\Test Alpha.json`
   exists; listed in UI.
2. Restart the app. **Expect**: "Test Alpha" auto-loaded into the list.
3. Copy any valid `.json` into `Profiles\`, click Reload.
   **Expect**: new profile appears without restart; editor content untouched.
4. Save again as "Test Alpha". **Expect**: overwrite confirmation appears; after
   confirming only that file changed.
5. Drop a truncated/garbage `.json` into `Profiles\`; reload.
   **Expect**: warning names the bad file; valid profiles load; app does not crash;
   open editor unaffected (SC-006). Warning also present in today's log file
   (SC-011).
6. Round-trip check: save a profile containing both row types + humanization
   enabled; hand-compare file contents vs. reloaded editor values — identical
   (SC-005).

### 6. Elevation banner (US5 / SC-007)

1. Run app unelevated. Focus Task Manager (or any elevated window).
   **Expect**: persistent banner explains input won't reach it, within 1 s.
2. Focus Notepad. **Expect**: banner clears within 1 s.
3. Relaunch elevated via "Restart as Administrator" (confirms first); focus Task
   Manager. **Expect**: no banner.

### 7. Abort-on-manual-move (US6 / FR-028)

1. Toggle OFF (default): run Infinite and wiggle the mouse.
   **Expect**: run continues.
2. Toggle ON, save/reload profile (setting persists): run Infinite, nudge mouse.
   **Expect**: prompt stop. Note: your own injected movement during replay must NOT
   trigger it — verify a movement-heavy sequence runs uninterrupted with toggle ON
   until you physically touch the mouse.

### 8. Humanization (US7)

1. Off (default): run Cycles=5 on a fixed-delay row. **Expect**: identical timing
   every cycle (inspect log timestamps or stopwatch).
2. Enable delay jitter ±20% and position offset r=10 px; save/reload (persist);
   run Cycles=20. **Expect**: delays vary within ±100 ms cap and average near base;
   click points stay within 10 px of target.

### 9. Multi-monitor & negative coordinates (edge cases / SC-002)

1. Arrange monitors so the secondary has negative X (typical left-of-primary).
2. Pick a spot on the secondary monitor; run once.
   **Expect**: replay lands on the same visual spot (SC-002).
3. Try editing a row coordinate beyond desktop bounds.
   **Expect**: rejected with guidance message; value not persisted.

### 10. Mixed-DPI monitors (edge case)

1. Two monitors with different scaling (e.g., 100% + 150%).
2. Pick on the scaled monitor; replay.
   **Expect**: same visual spot despite scale difference (PerMonitorV2 math).

### 11. Teardown safety (FR-027 / Principle III)

1. Start Infinite run; close the app window mid-run.
   **Expect**: input stops immediately; process exits cleanly; no lingering hooks
   (mouse behaves normally in other apps afterwards).
2. Check `Logs\clicky-YYYYMMDD.log` contains shutdown/abort entries and every error
   you saw in UI this session (SC-011).

## Pass criteria

All scenarios behave as stated. Any failure → file against the corresponding FR/SC
before proceeding to `/speckit.tasks` implementation sign-off.
