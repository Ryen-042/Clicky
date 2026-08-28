# Mouse Autoclicker/Recorder — Project Specification

This document is the source of truth for behavior and design decisions. The phased implementation plan (`autoclicker-implementation-plan.md`) tracks *what to build and in what order*; this document defines *how it should behave*. Give both to the agent.

## 1. Project Description

A Windows desktop app (C# / WPF, .NET) that lets a user record and replay mouse actions: clicks and/or movement paths. Primary use case is games, but it should work generically against any window. Output is a reusable, editable sequence of actions ("a profile") that can be replayed for a fixed number of cycles, a fixed duration, or indefinitely.

Non-goals: `SendInput`-generated events are expected to be flagged as synthetic by the OS/other software, and no feature should try to hide that.

## 2. Core Concepts

- **Action row**: one entry in the sequence — either a **click** (single point + mouse button) or a **movement** (a path/segment, possibly ending in a click).
- **Sequence**: an ordered list of action rows, edited via the main window.
- **Profile**: a saved sequence + its run settings, persisted as one file.
- **Run**: an execution of the current sequence according to the selected run mode (cycles / duration / infinite).

## 3. Window & Elevation Behavior

- Main window is always-on-top (`Topmost`).
- On startup and whenever the foreground window changes, check:
  1. Is *this app* running elevated (as admin)?
  2. Is the *currently focused* window's process elevated?
- If (2) is true and (1) is false: show a persistent warning banner explaining that clicks/moves will silently fail against this window because Windows blocks lower-privilege input to elevated windows (UIPI). The warning should clear automatically once the focused window changes to a non-elevated one, or once the user relaunches the app as admin.
- Elevation should be requested via the app manifest (or an explicit "Restart as Administrator" action) — not silently auto-elevated without the user's awareness.

## 4. Recording & Picking

### 4.1 Pick Position mode
- Triggered by a button or its global shortcut.
- Enters a mode where the *next* mouse click (or a dedicated confirm action) captures the cursor's current screen coordinates and inserts a new **click** row at the end of the sequence (button type defaults to left, editable after).
- Exits pick mode automatically after one capture, or if the user presses the shortcut again to cancel.

### 4.2 Record mode
- Triggered by a button or its global shortcut (separate from Pick Position).
- Has a **movement toggle** (also independently shortcut-able) that determines what recording captures:
  - **Toggle off (clicks-only)**: every real mouse click the user makes while recording is captured as a new **click** row (position + button). Mouse movement between clicks is *not* recorded.
  - **Toggle on (movement)**: mouse movement is buffered continuously into a single **movement** row. The segment closes (row is finalized) when:
    - the user performs a click (the click is appended to/associated with the end of that movement row), **or**
    - the user presses the record shortcut again (ends the segment without a trailing click).
  - **Drags**: a press-hold-move-release gesture (e.g., drawing with a mouse) is recognized and recorded as a dedicated **drag** row that holds the pressed button from the path's start through its end, rather than as a click at the start. A press with no meaningful movement remains a click (and may attach to the end of a preceding move).
  - After a segment closes, if recording is still active, a new segment/row begins immediately.
- Rows created via recording are visually distinguished in the list from rows added manually (e.g., via Pick Position or manual insert) — e.g., a different row background or a small "recorded" badge. This is a UI cue only, not a different data type.
- Recording must capture real global input (via a low-level hook), not just input inside the app's own window, since the user is clicking/moving over other applications.

## 5. Action Row Data & Editing

Each row has:
- **Type**: click or movement
- **Position (X, Y)**: editable numeric fields, in absolute virtual-desktop screen coordinates (not window-relative — see §8)
- **Button** (click rows only): dropdown — Left, Right, Middle, X1, X2
- **Delay (ms)**: wait time before this row executes during playback; editable numeric field on every row
- **Movement rows only**:
  - **Speed mode toggle**: *Fixed* (replay the path at a configured constant speed regardless of how long the user took) vs *Real-time* (replay using the actual recorded timing between points)
  - **Optional drag button** (`startClickButton`): when set, this is a drag — the button is held down from the path's start through its end during playback. When empty, the row is a plain move (optionally ending with a click via `endClickButton`).
  - Underlying path data (list of timestamped points) — not necessarily exposed as individually editable in v1, but must be preserved so playback can honor speed mode

Row-level controls: delete, move up, move down. Reordering changes execution order directly.

## 6. Playback / Run Behavior

- **Run modes** (mutually exclusive, user-selected before starting):
  - Fixed number of cycles (one cycle = one full pass through the sequence)
  - Fixed duration (keep cycling until the time elapses; a cycle in progress when time runs out should be allowed to either finish or cut off — pick one and document it, default: finish current row, stop before starting the next)
  - Infinite (runs until manually stopped)
- **Start/Stop**: separate global hotkeys for starting and stopping a run (not one toggle), so accidental double-presses don't cause ambiguity.
- **Kill hotkey**: a mandatory, always-available global hotkey that immediately aborts any run, regardless of run mode. Must interrupt mid-action, not just between rows.
- **Abort on manual mouse move** (optional, user-toggleable per run or globally): if enabled, any detected manual mouse movement during a run (i.e., movement not originating from the app's own `SendInput` calls) immediately stops the run. Off by default, since it would false-trigger for secondary input devices.
- Each row's delay is honored before executing that row's action.

## 7. Profiles

- A profile = one saved sequence + its run settings (run mode, cycle/duration values, humanization settings if enabled).
- Stored as one file per profile, in a dedicated subfolder (e.g., `%AppData%/<AppName>/Profiles/` or an app-relative folder — decide based on whether admin-run should affect write location).
- On startup: load all profiles found in the folder into a selectable list.
- **Reload profiles**: rescans the folder, picks up new files and updates changed ones, without requiring an app restart. Should not disrupt a currently-loaded/active profile unless that specific file changed.
- **Save**: saves the *current* in-memory sequence + settings to its own file (overwriting only that file, not touching others).
- File format: JSON (human-readable, easy to hand-edit or version-control if the user wants).

## 8. Coordinate System (current scope)

- All coordinates are **absolute, virtual-desktop** screen coordinates (spanning all monitors), not relative to any specific window.
- Because `SendInput`'s absolute mode maps across the full virtual desktop, coordinate math must account for `SM_XVIRTUALSCREEN`/`SM_YVIRTUALSCREEN`/`SM_CXVIRTUALSCREEN`/`SM_CYVIRTUALSCREEN`, not just the primary monitor — this matters even without window-relative support, since the user has multiple monitors.
- **Window-relative coordinates (recording/replaying relative to a specific window, so it survives the window moving) are explicitly out of scope for now.** Deferred pending future need — do not build speculative support for it.

## 9. Humanization (optional features)

- Randomized delay jitter: a configurable ± range applied on top of each row's base delay.
- Optional small randomized position offset per click.
- These are toggleable (per-profile or globally — implementer's choice, but must default to **off**).
- These exist to make repeated automation look less mechanically identical run-to-run.

## 10. Explicit Out-of-Scope / Deferred Items

- Window-relative coordinate binding (§8)
- Multi-window/multi-profile simultaneous execution (not discussed — assume single active profile/run at a time unless the user specifies otherwise)

## 11. Open Decisions the Agent Should NOT Assume Silently

If any of these come up during implementation, they should be flagged back to the user rather than decided unilaterally:
- Exact profile storage path (AppData vs app-relative)
- Behavior when a fixed-duration run's timer expires mid-cycle (finish row vs finish full cycle vs cut off immediately)
- Whether hotkeys are user-rebindable in v1 or fixed defaults
- Whether the action list supports multi-select for bulk delete/reorder, or single-row operations only
