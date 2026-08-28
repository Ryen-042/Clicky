# Feature Specification: Mouse Record & Replay (Core Autoclicker)

**Feature Branch**: `001-mouse-record-replay`

**Created**: 2026-08-21

**Status**: Draft

**Input**: User description: "Build a Windows desktop app that records and replays mouse
actions (clicks and movement paths) as an editable, reusable sequence. Users can pick
positions, record real input (clicks-only or full movement), edit every row of the
sequence, replay it for a fixed number of cycles / fixed duration / infinitely with
separate start, stop, and mandatory kill shortcuts, optionally abort on manual mouse
move, get warned about elevation mismatches, save/load named profiles with auto-load
and hot reload, and optionally enable humanization (delay jitter + position offset).
Coordinates are absolute virtual-desktop screen coordinates only; window-relative
binding is out of scope. Primary use case is games, but must work generically against
any window." (Detailed behavior source: docs/autoclicker-project-spec.md)

## Clarifications

### Session 2026-08-21

- Q: Where should saved profiles be stored on disk? → A: Portable folder next to the
  executable (app-relative `Profiles\` folder).
- Q: Should the global shortcuts be user-rebindable in v1, or ship with fixed
  defaults? → A: Fixed defaults in v1; rebindability deferred to v2 (full description
  in docs/v2-deferred-features.md).
- Q: Are the proposed default keys — Pick = F6, Record = F7, Movement toggle = F8,
  Start = F9, Stop = F10, Kill = F12 — acceptable as the permanent v1 set? → A: Yes,
  accepted as the permanent v1 set.
- Q: Should the action list support multi-select for bulk delete and reorder in v1,
  or single-row operations only? → A: Single-row operations only in v1; multi-select
  deferred to v3 (full description in docs/v3-deferred-features.md).
- Q: How should the app record errors and diagnostics in v1? → A: Rolling log file
  in a `Logs` folder next to the executable.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Build and Edit an Action Sequence Manually (Priority: P1)

A user composes an action sequence without recording anything. They activate
"pick position" mode (via a button or its global shortcut), click anywhere on screen,
and the clicked point becomes a new click row at the end of their sequence. They then
refine the sequence in an ordered list: editing each row's mouse button, X/Y
coordinates, and delay-before-execution; reordering rows up/down; and deleting rows.

**Why this priority**: This is the foundational building block. Without the ability to
create and shape a sequence, no other feature (recording, playback, profiles) has
anything to operate on. It delivers standalone value: users can hand-craft automation
without ever using the recorder.

**Independent Test**: Can be fully tested by picking three screen positions, verifying
three correctly-ordered rows appear, editing their fields, reordering and deleting one,
and delivers a manually-built ready-to-run sequence.

**Acceptance Scenarios**:

1. **Given** the app is open with an empty sequence, **When** the user activates pick
   mode and clicks a screen point, **Then** a new click row appears at the end of the
   list carrying that exact coordinate, defaulting to left button, and pick mode exits
   automatically.
2. **Given** pick mode is active, **When** the user presses the pick shortcut again
   before clicking, **Then** pick mode cancels and no row is added.
3. **Given** the capturing click in pick mode, **When** the user clicks on a target
   application, **Then** that click is consumed by the app and NOT delivered to the
   underlying application (picking must not cause unintended clicks).
4. **Given** a sequence with at least two rows, **When** the user edits any row's
   button, X, Y, or delay value, **Then** the list reflects the change immediately and
   later playback uses the edited values.
5. **Given** a sequence with rows, **When** the user moves a row up/down or deletes it,
   **Then** the execution order updates accordingly and no other rows are altered.

---

### User Story 2 - Replay a Sequence with Run Modes and Guaranteed Abort (Priority: P1)

A user starts a run of the current sequence using a dedicated global start shortcut (or
button), choosing one of three mutually exclusive run modes beforehand: a fixed number
of cycles, a fixed duration, or infinite. A separate stop shortcut ends the run cleanly
at the next safe boundary, and a kill shortcut instantly aborts anything mid-action —
always, even if the app window is frozen or busy. Each row's delay is honored before
that row executes.

**Why this priority**: Replay is the product's core promise. The always-available kill
shortcut is a non-negotiable safety requirement: any feature that sends input or runs
indefinitely must be abortable at all times.

**Independent Test**: Can be fully tested by building a 2-row sequence, running it in
each mode (2 cycles / 10 seconds / infinite), pressing stop during an infinite run and
kill mid-movement, and delivers reliable playback with instant abort.

**Acceptance Scenarios**:

1. **Given** a 3-row sequence and run mode "fixed cycles = 2", **When** the user presses
   start, **Then** the entire sequence executes exactly twice consecutively and the run
   stops automatically.
2. **Given** a run in fixed-duration mode set to 10 seconds, **When** the duration
   elapses partway through a cycle, **Then** the current action finishes, no further
   actions begin, and the run ends.
3. **Given** a running infinite-mode run, **When** the user presses the stop shortcut,
   **Then** the run halts after the current action completes (no new action starts).
4. **Given** a run currently replaying a movement path, **When** the user presses the
   kill shortcut, **Then** all synthesized input ceases immediately (within a fraction
   of a second) — including mid-movement, mid-click, and mid-delay.
5. **Given** the main window is busy or unresponsive, **When** the user presses the
   kill shortcut, **Then** the run still aborts immediately (the kill path never
   depends on the window processing events).
6. **Given** an empty sequence, **When** the user presses start, **Then** no run begins
   and the user sees a clear explanation.
7. **Given** a run already in progress, **When** the user presses start again, **Then**
   the press is ignored (start never restarts or stacks runs; stop/kill are the only
   ways to end one).

---

### User Story 3 - Record Real Mouse Input (Priority: P2)

A user toggles record mode (button or global shortcut) and performs real clicks and/or
mouse movements over any application. With the movement toggle OFF (clicks-only), each
real click becomes a click row. With the movement toggle ON, continuous movement is
buffered into movement rows: a segment closes when the user clicks (the click attaches
to the end of that movement row) or when they press the record shortcut again; if still
recording, a new segment begins immediately. A press-and-hold-then-drag gesture (press,
move while holding, release) records as a single drag row that replays holding the
button from its start through its path. Recorded rows are visually distinguishable
from manually-added ones. Recording observes global input passively — real clicks still
reach the applications under them.

**Why this priority**: Recording is the fastest path to value for the primary gaming use
case (capturing real play patterns), but manual building (US1) plus playback (US2)
already form a complete MVP without it.

**Independent Test**: Can be fully tested by recording 3 clicks in clicks-only mode,
then re-recording with movement enabled (move → click → move → stop), verifying row
types, order, recorded badges, and that target apps received the real clicks.

**Acceptance Scenarios**:

1. **Given** record mode active with movement toggle OFF, **When** the user clicks three
   different points in other applications, **Then** exactly three click rows appear in
   order with correct positions and buttons, and no movement data is captured.
2. **Given** record mode active with movement toggle ON, **When** the user moves the
   mouse continuously and then clicks, **Then** one movement row is created containing
   that path with the click attached at its end, and a new segment starts immediately.
3. **Given** an open movement segment, **When** the user presses the record shortcut
   again, **Then** the segment closes as a movement row without a trailing click and
   recording ends.
4. **Given** record mode active with movement toggle ON, **When** the user presses and
   holds a mouse button while moving (a drag), then releases, **Then** one drag row is
   created whose path holds that button from its start point through its end point.
5. **Given** a drag gesture, **When** it is replayed, **Then** the button is pressed at
   the path's start, held while the cursor traces the recorded path, and released at
   the path's end (a true drag, not a click at the start).
6. **Given** a mixed sequence of picked, recorded, and edited rows, **When** the user
   views the list, **Then** recorded rows are visually distinguishable from manually
   added ones at a glance, and drag rows show a distinct "drag" cue.
7. **Given** record mode active over another application, **When** the user performs
   real clicks, **Then** those clicks reach the underlying application normally
   (recording does not block or consume live input).

---

### User Story 4 - Save, Load, and Reload Profiles (Priority: P2)

A user saves the current sequence together with its run settings as a named profile.
All profiles stored in the dedicated profiles folder load automatically at startup, and
a reload command rescans the folder at any time without restarting the app. Overwriting
an existing profile requires explicit confirmation. A malformed profile file never
crashes the app nor destroys work in progress.

**Why this priority**: Reusability across sessions is what turns a one-off run into a
durable tool, but it depends on sequences existing first (US1/US3).

**Independent Test**: Can be fully tested by saving a profile, restarting the app to see
it auto-loaded, dropping a new file into the folder and reloading, attempting an
overwrite (confirming), and corrupting a file to verify graceful handling.

**Acceptance Scenarios**:

1. **Given** a non-empty sequence, **When** the user saves it under a new name, **Then**
   a single profile entry appears in the profiles list and persists as one unit
   (sequence + run settings).
2. **Given** previously saved profiles, **When** the app starts, **Then** all profiles
   from the dedicated folder appear automatically without user action.
3. **Given** the app is open, **When** files are added, changed, or removed in the
   profiles folder and the user invokes reload, **Then** the list reflects the folder's
   current contents without restarting, and unsaved in-editor work is untouched.
4. **Given** a profile name that already exists, **When** the user saves with that name,
   **Then** an explicit confirmation is shown before anything is overwritten, and only
   that one profile file is replaced.
5. **Given** a folder containing a malformed or truncated profile file, **When** the app
   loads or reloads profiles, **Then** the invalid file is skipped with a visible
   warning, all valid profiles still load, and the app does not crash or lose the
   sequence currently being edited.

---

### User Story 5 - Elevation Mismatch Warning (Priority: P3)

A user working with an elevated (administrator) target window while the app itself runs
unelevated sees a persistent warning banner explaining that input will not reach that
window. The banner clears automatically when focus moves to a non-elevated window or
when the app is relaunched elevated. Failures caused by this mismatch are surfaced,
never silent.

**Why this priority**: It is a diagnostic aid rather than core functionality — the app
is fully usable without it — but it prevents baffling "nothing happens" situations.

**Independent Test**: Can be fully tested by focusing an elevated window (e.g., Task
Manager) with the app unelevated, verifying the banner appears, then focusing a normal
window and verifying it clears.

**Acceptance Scenarios**:

1. **Given** the app running unelevated, **When** the focused window belongs to an
   elevated process, **Then** a persistent warning banner explains that clicks/moves
   will not reach this window and why.
2. **Given** the warning banner is visible, **When** focus changes to a non-elevated
   window, **Then** the banner clears automatically without user action.
3. **Given** the app running elevated, **When** the focused window is also elevated,
   **Then** no mismatch warning is shown.

---

### User Story 6 - Abort Run on Manual Mouse Movement (Priority: P3)

A user can enable an optional safety switch: if they physically move the mouse during a
run, the run stops immediately. It is off by default (it would false-trigger for users
with secondary input devices) and the choice persists with the profile.

**Why this priority**: Pure safety convenience layer on top of working playback;
default-off keeps MVP behavior predictable.

**Independent Test**: Can be fully tested by running an infinite sequence with the
toggle off (movement does not stop it) and on (a physical mouse nudge stops the run).

**Acceptance Scenarios**:

1. **Given** the toggle at its default (off), **When** the user moves the physical mouse
   during a run, **Then** the run continues unaffected.
2. **Given** the toggle enabled, **When** the user physically moves the mouse during a
   run, **Then** the run stops promptly.
3. **Given** the toggle changed, **When** the profile is saved and reloaded, **Then**
   the toggle state is restored exactly.

---

### User Story 7 - Humanization (Priority: P3)

A user can enable humanization so repeated runs are not mechanically identical:
randomized delay jitter around each row's base delay, and/or a small randomized position
offset per click. Both are off by default, ranges are configurable, and settings
persist with the profile.

**Why this priority**: Cosmetic variation layered onto stable playback; zero impact on
core value until the fundamentals work.

**Independent Test**: Can be fully tested by running the same sequence five times with
humanization off (identical timing/positions) and on (delays vary within the configured
jitter range; click positions vary within the configured radius).

**Acceptance Scenarios**:

1. **Given** humanization disabled (default), **When** the same sequence runs twice,
   **Then** executed delays and click positions match the configured values exactly.
2. **Given** delay jitter enabled with range ±R ms, **When** a row executes repeatedly
   across runs, **Then** actual delays vary within base ± R and average near the base.
3. **Given** position offset enabled with radius r pixels, **When** a click row
   executes repeatedly, **Then** actual click points stay within r of the row's
   coordinate.
4. **Given** humanization settings changed, **When** the profile is saved and reloaded,
   **Then** settings are restored exactly.

---

### Edge Cases

- What happens when the user starts a run with an empty sequence? → Refused with a
  clear message; no run state change.
- What happens when a row has a 0 ms delay? → It executes immediately after the
  previous action with no artificial wait.
- What happens when a user edits a coordinate outside the visible multi-monitor
  virtual-desktop bounds? → The edit is validated and rejected with guidance; out-of-
  bounds values never persist.
- What happens with monitors arranged so valid coordinates are negative? → Negative
  virtual-desktop coordinates are fully supported; math spans all monitors, not just
  the primary.
- What happens when monitors have different DPI/scaling? → Coordinates remain
  consistent virtual-desktop values; a point picked on one monitor replays on the same
  visual spot regardless of scaling differences.
- What happens when a profile file is deleted or changed externally between reloads?
  → Reload reflects disk state; the in-editor sequence is never auto-replaced by disk
  content unless the user explicitly loads that profile.
- What happens when global input capture cannot be initialized (e.g., blocked by
  system policy)? → The app surfaces a clear error, disables the dependent features
  (record/pick/hotkeys) explicitly, and never fails silently.
- What happens when a chosen shortcut is already registered by another application?
  → The conflict is reported to the user; the affected shortcut does not silently stop
  working.
- What happens when the duration timer expires during the final action of a cycle?
  → That action finishes; the run ends without starting another cycle.
- What happens during very long recordings (thousands of captured points)? → The app
  stays responsive; capture keeps up with real input without dropping clicks.
- What happens if a drag is interrupted before release (e.g., the user presses a second
  button or stops recording mid-drag)? → The held gesture is resolved safely: a
  partially-drawn drag that already moved is closed as a drag row; only a press with no
  movement degrades to a click. Recording stop resolves any still-open gesture.
- What happens when the app loses focus during a run? → The run continues; shortcuts
  keep working because they are global.
- What happens when the user closes the app while a run is active? → The run is
  aborted safely and all global registrations are released before exit.
- What happens when the portable `Profiles` folder next to the executable is not
  writable (e.g., the app sits in a protected install location)? → Saving reports a
  clear error naming the folder; loading still works; nothing fails silently.
- What happens when the `Logs` folder cannot be created or written? → Logging is
  skipped for that session; in-app error reporting continues; the app is never
  impaired by a logging failure.

## Requirements *(mandatory)*

### Functional Requirements

**Sequence building & editing**

- **FR-001**: The system MUST provide pick-position mode via both an in-window button
  and a global shortcut.
- **FR-002**: In pick mode, the next click MUST capture the cursor's screen position
  and insert a click row at the end of the sequence, defaulting to left button.
- **FR-003**: Pick mode MUST exit automatically after one capture, and MUST cancel with
  no row added if the pick shortcut is pressed again first.
- **FR-004**: The capturing click in pick mode MUST be consumed by the app and MUST
  NOT be delivered to the underlying application.
- **FR-005**: The system MUST present the sequence as an ordered list supporting
  single-row delete, move-up, and move-down per row (no multi-select in v1), where
  reordering directly changes execution order.
- **FR-006**: Every click row MUST expose an editable mouse-button selector offering
  Left, Right, Middle, X1, and X2.
- **FR-007**: Every row MUST expose editable numeric X/Y coordinate fields and an
  editable delay-before-execution field measured in milliseconds.
- **FR-008**: Coordinate edits MUST be validated against the multi-monitor
  virtual-desktop bounds; out-of-bounds values MUST be rejected with guidance.
- **FR-009**: Movement rows MUST offer a speed-mode choice between Fixed (replay at a
  configurable constant speed regardless of recorded timing) and Real-time (replay
  using the actual recorded timing between points), and MUST preserve the underlying
  timestamped path data so either mode can be honored.
- **FR-010**: Rows created by recording MUST be visually distinguishable from rows
  added manually, as a presentation-only cue (not a behavioral difference).

**Recording**

- **FR-011**: The system MUST provide record mode via both an in-window button and a
  global shortcut, separate from pick mode.
- **FR-012**: Record mode MUST include a movement toggle with its own independent
  shortcut controlling whether movement is captured.
- **FR-013**: With the movement toggle off, each real mouse click during recording
  MUST become one click row (position + button); movement between clicks MUST NOT be
  captured.
- **FR-014**: With the movement toggle on, continuous movement MUST buffer into a
  single movement row that closes when the user clicks (click attached to that row's
  end) or when the record shortcut is pressed; if recording is still active after a
  segment closes, a new segment MUST begin immediately. A press-hold-move-release
  gesture MUST be recognized and captured as a single drag row that holds the button
  from its start through its end.
- **FR-014a**: Recording MUST distinguish a drag (press → move while held → release)
  from a static click (press → release with no meaningful movement): the former
  records a drag row, the latter a click row (which may attach to a preceding move's
  end).
- **FR-015**: Recording MUST capture real input globally — including input occurring
  outside the app's own window — and MUST do so passively, never blocking or consuming
  the user's live clicks.
- **FR-016**: Recording MUST keep pace with real input such that no click is dropped
  in normal interactive use.

**Playback & abort**

- **FR-017**: The system MUST support three mutually exclusive, user-selected run
  modes: fixed number of cycles, fixed duration, and infinite.
- **FR-018**: Start and stop MUST be separate global shortcuts (not one toggle); start
  MUST be ignored while a run is active.
- **FR-019**: Stop MUST end the run at the next safe boundary (current action
  completes, no new action starts).
- **FR-020**: A kill shortcut MUST exist, MUST be global, and MUST abort any run
  instantly — interrupting mid-action, mid-movement, and mid-delay — regardless of run
  mode. No run feature may exist without this abort path.
- **FR-021**: The kill shortcut MUST remain effective even when the main window is
  busy, frozen, or unresponsive; the abort path MUST NOT depend on the window
  processing events.
- **FR-022**: Each row's delay MUST be honored before that row executes during
  playback.
- **FR-023**: When a fixed-duration run's time elapses, the system MUST finish the
  current action and stop before starting the next (documented default).
- **FR-024**: Playback MUST honor each movement row's speed mode: constant configured
  speed for Fixed, recorded inter-point timing for Real-time.
- **FR-024a**: Playback of a drag row MUST press the start-button at the path's first
  point, trace the recorded path while holding the button, and release it at the path's
  last point. The held-button move MUST be delivered as a real drag to the target
  application (not merely a cursor teleport), and the button MUST be released even if
  the run is aborted mid-drag.
- **FR-025**: The system MUST synthesize input at absolute virtual-desktop screen
  coordinates spanning all monitors, so replayed actions land on the same visual spots
  they were picked/recorded, including negative coordinates and mixed-DPI layouts.
- **FR-026**: The UI's run-state indicator MUST reflect the true run state at all
  times; showing a run as active when it isn't (or vice versa) is a defect.
- **FR-027**: Closing the app during an active run MUST abort the run safely and
  release all global registrations before exit.

**Safety options**

- **FR-028**: The system MUST offer "abort run on manual mouse movement" as a
  user-toggleable option, defaulting to OFF, which stops the run promptly when
  physically-initiated mouse movement occurs during a run (synthesized movement from
  the app itself MUST NOT trigger it).

**Elevation awareness**

- **FR-029**: The system MUST detect when the currently focused window's process is
  elevated while the app itself is not, and MUST display a persistent warning banner
  explaining that input will not reach that window.
- **FR-030**: The banner MUST clear automatically when focus moves to a non-elevated
  window or when the app is running elevated; elevation-related injection failures
  MUST NEVER be swallowed silently.

**Profiles**

- **FR-031**: The system MUST save the current sequence plus its run settings as a
  named profile, one profile per file in a portable `Profiles` folder located next to
  the application executable, in a human-readable format.
- **FR-032**: Saving with an already-existing profile name MUST require explicit user
  confirmation before overwriting, and MUST overwrite only that profile.
- **FR-033**: All profiles in the folder MUST load automatically at startup into a
  selectable list.
- **FR-034**: A reload command MUST rescan the folder and update the list without
  requiring an app restart, preserving unsaved in-editor work.
- **FR-035**: Loading MUST tolerate missing, malformed, or partially written profile
  files: skip them with a visible warning, load all valid ones, and never crash or
  discard the in-memory sequence being edited. Saving MUST be atomic so a failure
  mid-save cannot corrupt the previous good version.

**Humanization**

- **FR-036**: The system MUST optionally apply randomized delay jitter (configurable
  ± range around each row's base delay) and randomized click position offset
  (configurable radius), both individually toggleable and both defaulting to OFF;
  settings MUST persist with the profile.

**Global shortcuts**

- **FR-037**: Global shortcuts MUST work while the app window is unfocused, covering:
  pick position, record toggle, movement toggle, start run, stop run, and kill.
- **FR-038**: Shortcut conflicts (already registered elsewhere) MUST be reported to
  the user; v1 ships with fixed defaults that are not user-rebindable.

**Diagnostics**

- **FR-039**: The system MUST write a rolling log file in a `Logs` folder located
  next to the application executable, capturing errors, warnings, and notable events
  (input-capture initialization failures, profile load warnings, elevation mismatch
  detections). Logging failures MUST be contained so they never crash or slow the app.

### Key Entities *(include if feature involves data)*

- **Action Row**: One step in the sequence. Either a *Click* (screen position + mouse
  button) or a *Movement* (ordered, timestamped path of points, optionally ending with
  an attached click and/or starting with a held (drag) button). Common attributes: X,
  Y, delay-before-execution, origin (manually added vs recorded). Movement-only
  attributes: speed mode (Fixed / Real-time), fixed speed value, optional start-click
  button (drag) and optional end-click button.
- **Sequence**: The ordered list of action rows forming one cycle of playback.
- **Profile**: A named, persisted unit combining a sequence with its run settings
  (run mode, cycle count, duration), comfort options (abort-on-manual-move), and
  humanization settings (enabled flags, jitter range, offset radius).
- **Run**: One execution of a sequence under a selected run mode. States: idle,
  running, stopping. Exactly one run may be active at a time.
- **Capture Session**: Transient state for pick mode or record mode, including the
  current movement-toggle setting and any open movement segment being buffered.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: A user can build a 5-click sequence entirely via pick position in under
  2 minutes.
- **SC-002**: Replayed clicks land on the same visual screen spots where they were
  picked or recorded, including on secondary monitors and negative-coordinate layouts.
- **SC-003**: Pressing the kill shortcut halts all synthesized input within 200
  milliseconds, including mid-movement, and works when the main window is unresponsive.
- **SC-004**: In recording sessions of up to 500 actions, 100% of performed clicks
  appear as rows in correct order (none dropped).
- **SC-005**: A save-then-load round trip reproduces a profile identically: row order,
  types, coordinates, buttons, delays, speed modes, and all settings.
- **SC-006**: Introducing a malformed profile file never crashes the app and never
  loses the sequence being edited; all valid profiles still load.
- **SC-007**: The elevation warning appears within 1 second of focusing an elevated
  window and clears within 1 second of leaving it.
- **SC-008**: The run-state indicator reflects any run state change within 100
  milliseconds of that change.
- **SC-009**: The app remains responsive (every UI interaction acknowledged in under
  100 milliseconds) while an infinite run is executing.
- **SC-010**: Profile list changes made on disk become visible via reload without
  restarting the app, in under 2 seconds for a folder of up to 100 profiles.
- **SC-011**: Every error surfaced in the UI also appears in the log file, with at
  most 1 second between the two.

## Assumptions

- **Default shortcuts (fixed in v1, confirmed via clarification)**: Pick = F6, Record
  toggle = F7, Movement toggle = F8, Start = F9, Stop = F10, Kill = F12;
  rebindability deferred to v2 — see docs/v2-deferred-features.md.
- **Duration expiry behavior**: finish current action, stop before starting the next
  (per project doc §6 default).
- **Single-row operations only** in v1: no multi-select bulk delete/reorder;
  multi-select deferred to v3 — see docs/v3-deferred-features.md.
- **Movement fixed-speed default**: movement rows default to a moderate constant speed
  (≈500 px/second), editable per row.
- **Humanization default ranges**: jitter ±20% of base delay (capped at ±100 ms);
  position offset radius ≤10 px. Exact values configurable.
- **One active run/profile at a time**: no simultaneous multi-profile execution.
- **Synthetic input visibility**: injected input may be flagged as synthetic by the OS
  or by anti-cheat software; the app makes no attempt to disguise it (explicit
  non-goal from project docs).
- **Keyboard input is out of scope**: only mouse actions (clicks, movement) are
  captured and replayed in v1.
- **Window-relative coordinate binding is explicitly out of scope** (per user input):
  all coordinates are absolute virtual-desktop screen coordinates only.

## Review Notes

All open decisions flagged in the project docs (docs/autoclicker-project-spec.md §11)
have been resolved via clarification: profile storage location (portable app-relative
folder), hotkey rebindability (deferred to v2, see docs/v2-deferred-features.md),
default key set (F6–F12 accepted), and multi-select editing (deferred to v3, see
docs/v3-deferred-features.md). Duration-expiry behavior was already settled by the
docs.
