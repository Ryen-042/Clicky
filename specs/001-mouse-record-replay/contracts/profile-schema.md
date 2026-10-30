# Contract: Profile File Schema (v1)

Feature: `001-mouse-record-replay` | Date: 2026-08-21

The profile file is the app's only user-facing data contract — users may hand-edit
or version-control these files (project doc §7). Any change to this schema that
breaks readers of the same `schemaVersion` is a breaking change requiring a version
bump and migration notes.

## File layout

- Location: `Profiles\<Name>.json` next to the executable (`AppContext.BaseDirectory`).
- One profile per file. `<Name>` = profile name (case-insensitive uniqueness on
  default Windows filesystems).
- Encoding: UTF-8. Format: JSON, indented for human readability.
- Writes are atomic: content goes to `<Name>.json.tmp` then replaces the target;
  readers must tolerate (and skip with warning) leftover `.tmp` files.

## Schema (version 1)

```jsonc
{
  "schemaVersion": 1,
  "name": "Quest Farm Loop",
  "savedAtUtc": "2026-08-21T14:30:00.000Z",
  "runSettings": {
    "mode": "Cycles",              // "Cycles" | "Duration" | "Infinite"
    "cycleCount": 5,               // used when mode = Cycles; >= 1
    "durationSeconds": 60.0,       // used when mode = Duration; > 0
    "abortOnManualMove": false,
    "startDelaySeconds": 5         // 0..3600; wait before the first action (0 = immediately); default 5
  },
  "movement": {                    // optional; defaults for newly recorded movement rows
    "speedMode": "RealTime",       // "Fixed" | "RealTime"
    "fixedSpeedPxPerSec": 500.0,
    "realTimeScale": 1.0           // 0.1..10; RealTime speed multiplier (2 = twice as fast)
  },
  "humanization": {
    "delayJitterEnabled": true,
    "jitterPercent": 20,           // 0..100; effective cap +/-100 ms
    "positionOffsetEnabled": true,
    "offsetRadiusPx": 10.0         // 1..100
  },
  "rows": [
    {
      "rowType": "Click",          // discriminator
      "id": "7f6c2a10-9d3e-4a1f-b8e2-0c5d4f1a2b3c",
      "x": -1920,
      "y": 340,
      "delayMs": 250,
      "origin": "Recorded",        // "Manual" | "Recorded" (presentation only)
      "enabled": true,             // optional, default true; false = kept but skipped during playback
      "group": null,               // optional label (max 64 chars) tying rows together; no playback effect
      "button": "Left"             // "Left"|"Right"|"Middle"|"X1"|"X2"
    },
    {
      "rowType": "Move",
      "id": "0a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d",
      "x": 512,
      "y": 384,
      "delayMs": 100,
      "origin": "Manual",
      "speedMode": "RealTime",     // "Fixed" | "RealTime"
      "fixedSpeedPxPerSec": 500.0,
      "realTimeScale": 1.0,        // optional, default 1.0; multiplies RealTime playback speed (0.1..10)
      "endClickButton": null,      // or a MouseButton string when segment closed on click
      "startClickButton": null,    // or a MouseButton string for a drag: button held from path start through end
      "points": [
        { "x": 300, "y": 200, "tOffsetMs": 0 },
        { "x": 402, "y": 291, "tOffsetMs": 48 },
        { "x": 512, "y": 384, "tOffsetMs": 97 }
      ]
    }
  ]
}
```

## Validation rules (loader)

1. **Unknown `schemaVersion`** greater than 1 → treat as malformed: skip file, warn.
2. **Required fields** missing / wrong types / unknown enum strings → malformed:
   skip file, warn, log. Never throw into the caller; never mutate editor state.
3. Per-row validation mirrors [data-model.md](../data-model.md): bounds-checked
   coordinates (`X`/`Y`/point samples), `delayMs` in 0..3_600_000, Move rows need
   ≥ 2 points with non-decreasing `tOffsetMs`, last point equals row `x`/`y`,
   `fixedSpeedPxPerSec` > 0.
4. Duplicate `id`s within one file → malformed (skip).
5. Trailing garbage / truncated JSON → malformed (skip) — this is why atomic writes
   exist on the write side.

## Compatibility rules

- Adding new optional fields with sane defaults = **non-breaking** (readers ignore
  unknown JSON properties by policy).
- **`startClickButton` (v1.1)**: added as an optional Move-row field — non-breaking.
  Older readers ignore it (rendering such a row as a plain move); current readers
  treat a missing `startClickButton` as a plain non-drag move (backward compatible),
  including when `endClickButton` is also absent.
- Removing/renaming fields, changing enum value sets, or tightening validation =
  **breaking** → bump `schemaVersion`, keep v1 reader for migration window.
- The `name` inside the file should match the filename; on mismatch the filename
  wins and the mismatch is logged (filename is the identity anchor for overwrite
  confirmation flows).

## Example minimal valid file

```json
{
  "schemaVersion": 1,
  "name": "Single Click",
  "savedAtUtc": "2026-08-21T00:00:00Z",
  "runSettings": {
    "mode": "Cycles",
    "cycleCount": 1,
    "durationSeconds": 60.0,
    "abortOnManualMove": false
  },
  "humanization": {
    "delayJitterEnabled": false,
    "jitterPercent": 20,
    "positionOffsetEnabled": false,
    "offsetRadiusPx": 10.0
  },
  "rows": [
    {
      "rowType": "Click",
      "id": "11111111-1111-1111-1111-111111111111",
      "x": 100,
      "y": 100,
      "delayMs": 0,
      "origin": "Manual",
      "button": "Left"
    }
  ]
}
```


## Additions: keyboard rows and profile shortcuts (additive, still `schemaVersion` 1)

Top-level optional field:

```jsonc
"shortcut": "Ctrl+Alt+1"   // global shortcut that plays this profile directly; omitted/null = none
```

Shortcut grammar: `Modifier+...+Key` where modifiers are `Ctrl`, `Alt`, `Shift`, `Win` and the key is
a letter, digit, F-key or a named key. At least one modifier is required unless the key is an F-key.
Shortcuts that clash with the built-in F6-F12 hotkeys or another profile are ignored at runtime.
An unparsable shortcut is ignored (with a log warning); it never makes the profile invalid.

New row type `Key`:

```jsonc
{
  "rowType": "Key",
  "id": "...", "x": 0, "y": 0,   // x/y unused for keyboard rows
  "delayMs": 0,                  // delay before the row starts
  "origin": "Manual",
  "keys": ["LCtrl", "C"],        // key names (WPF Key names / the friendly names the app shows)
  "mode": "Chord",               // "Sequence" = press each key in turn, "Chord" = hold all together, "Down" = press and keep held, "Up" = release held keys (anything still held is released when the run ends)
  "holdMs": 50,                  // how long each key stays down (0..60000)
  "gapMs": 50                    // pause between presses, Sequence mode only (0..60000)
}
```

Older builds do not understand `Key` rows and will reject profiles that contain them.

## Additions: per-profile input method (additive, still `schemaVersion` 1)

Optional field inside `runSettings`:

```jsonc
"inputMethod": "SendInput"   // "SendInput" (default) | "NativeSyscall"
```

- `SendInput`: inject through the user32 `SendInput` API. Default — an omitted field means this.
- `NativeSyscall`: inject through the win32u `NtUserInjectMouseInput` / `NtUserInjectKeyboardInput`
  syscalls instead of the user32 `SendInput` entry point.
- Both paths mark synthesized input as injected (`LLMHF_INJECTED` / `LLKHF_INJECTED`); the native
  path only bypasses the user32 `SendInput` code path. If the syscalls are unavailable or fail, the
  injector permanently falls back to `SendInput` for the session and the UI is informed.
- An unknown value is malformed (the loader rejects unknown enum strings), same as other enums.

