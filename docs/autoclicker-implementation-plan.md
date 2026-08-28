# Mouse Autoclicker/Recorder — Implementation Plan

Stack assumption: C# / WPF (.NET), MVVM, Win32 interop via P/Invoke for `SendInput`, `SetWindowsHookEx`, `RegisterHotKey`.

Mark items `[x]` as they're completed.

---

## Phase 0 — Project Setup
- [X] Create WPF project, set target framework
- [X] Add application manifest requiring admin elevation (`requireAdministrator`), or a runtime self-elevation prompt if you want it optional
- [X] Set up MVVM scaffolding (ViewModel base, RelayCommand/ICommand helper)
- [X] Basic main window: always-on-top (`Topmost="True"`), minimal placeholder layout

## Phase 1 — Win32 Interop Core
- [X] `SendInput` wrapper for mouse move/click (left, right, middle, X1, X2)
- [X] Virtual-desktop coordinate normalization (`SM_XVIRTUALSCREEN`/`SM_CYVIRTUALSCREEN`, `MOUSEEVENTF_VIRTUALDESK`) so clicks land correctly across monitors
- [X] Admin-elevation detection: check if this process is elevated (`WindowsIdentity`/token check)
- [X] Foreground-window elevation detection: check if the currently focused window belongs to an elevated process
- [X] Wire the two checks into the "can't click into this window" warning banner

## Phase 2 — Global Hooks & Hotkeys
- [X] Low-level mouse hook (`WH_MOUSE_LL`) for capturing real clicks/movement during recording
- [X] Low-level keyboard hook or `RegisterHotKey` for global shortcuts (works while app isn't focused)
- [X] Wire up shortcuts: pick-position, record toggle (clicks-only vs movement), start run, stop run, kill/abort
- [X] Hotkey conflict handling (warn if a shortcut is already bound)

## Phase 3 — Action Data Model
- [X] `ActionRow` model: type (click/move), X, Y, mouse button, delay (ms), for movement rows also duration/speed-mode
- [X] `ObservableCollection<ActionRow>` bound to the UI list
- [X] Pick-position mode: click-to-capture a coordinate, insert as a row
- [X] Recording mode (clicks-only): each real click becomes a row, visually flagged as "recorded" vs manually added
- [X] Recording mode (movement): buffer points into one row per continuous segment, closing the segment on click or on record-toggle shortcut
- [X] Drag gestures: a press-hold-move-release is recorded as a drag row (button held from path start through end); a press without movement stays a click
- [X] Fixed-speed vs real-time replay toggle per movement row

## Phase 4 — Action List UI
- [X] Row template: delete, move up/down, button-type dropdown, editable X/Y fields, editable delay field
- [X] Distinct visual style for recorded vs manually-added rows
- [X] Empty-state and basic list scroll/virtualization if lists get long

## Phase 5 — Playback Engine
- [X] Sequential player that walks the action list, respecting per-row delay and movement speed mode
- [X] Drag playback: press button at path start, trace path while held (injected moves), release at path end; releases even on abort
- [X] Run modes: fixed cycle count, fixed duration, infinite
- [X] Stop hotkey and kill hotkey wired into the running player (must interrupt mid-cycle, not just after)
- [X] Optional: abort-on-manual-mouse-move detection (toggleable)

## Phase 6 — Profiles
- [X] JSON schema for a profile (action list + run settings)
- [X] Save current sequence to a named file in the profiles subfolder
- [X] Load all profiles from the subfolder at startup
- [X] "Reload profiles" command (rescan folder, pick up new/changed files without restart)
- [X] Save-specific-profile (overwrite one file without touching others)

## Phase 7 — Humanization (Optional Features)
- [X] Randomized delay jitter (± range around the set delay)
- [X] Optional small randomized position offset per click
- [X] Toggle to enable/disable humanization per profile or globally

## Phase 8 — Polish & Packaging
- [X] Handle edge cases: empty action list, 0ms delays, DPI-scaled multi-monitor coordinate drift
- [X] Basic error handling/logging for hook install failures (common on some systems)
- [ ] App icon, about/version info
- [ ] Publish as a self-contained single-file build (or installer) for easy sharing/running without a dev environment

---

## Notes
- Window-relative coordinates were deliberately deferred (see project notes) — absolute virtual-desktop coordinates only for now.
- The v1 implementation follows the spec-kit feature branch in
  `specs/001-mouse-record-replay/` (plan.md, research.md, data-model.md,
  contracts/, quickstart.md, tasks.md). Task-level status lives in that
  folder's `tasks.md`; unit tests live in `tests/` (CoordinateMath, HotkeyMap,
  Humanization, ProfileSerialization). Manual GUI verification scenarios are
  defined in `specs/001-mouse-record-replay/quickstart.md`.
- Deliberately not done yet: app icon/about box and single-file publish
  packaging (see unchecked items above).
