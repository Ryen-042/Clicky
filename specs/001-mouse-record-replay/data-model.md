# Data Model: Mouse Record & Replay (Core Autoclicker)

Feature: `001-mouse-record-replay` | Date: 2026-08-21
Entities from the spec's Key Entities section, expanded with fields, validation rules,
and state transitions. Coordinate space: physical pixels in virtual-desktop space
(see research.md D5).

## Enums

| Enum | Values | Notes |
|------|--------|-------|
| `ActionType` | `Click`, `Move` | Discriminator for `ActionRow` |
| `MouseButton` | `Left`, `Right`, `Middle`, `X1`, `X2` | FR-006 selector options |
| `RowOrigin` | `Manual`, `Recorded` | Presentation-only cue (FR-010); no behavioral difference |
| `SpeedMode` | `Fixed`, `RealTime` | Movement replay timing (FR-009) |
| `RunMode` | `Cycles`, `Duration`, `Infinite` | Mutually exclusive (FR-017) |
| `RunPhase` | `Idle`, `Running`, `Stopping` | Single source of truth in `RunStateService` |
| `CaptureKind` | `None`, `PickPosition`, `RecordClicksOnly`, `RecordMovement`, `AbortWatch` | Unified capture-session/hook-mode discriminator (canonical name across artifacts) |

## Entities

### PointSample

One timestamped sample along a recorded movement path.

| Field | Type | Validation | Notes |
|-------|------|------------|-------|
| `X` | int | virtual-desktop bounds | Physical pixel |
| `Y` | int | virtual-desktop bounds | Physical pixel |
| `TOffsetMs` | int | ≥ 0, monotonically non-decreasing within a path | Milliseconds since segment start; used by Real-time replay |

### ActionRow (abstract)

Common attributes of every sequence step.

| Field | Type | Validation | Notes |
|-------|------|------------|-------|
| `Id` | Guid | unique | Stable identity for UI operations |
| `Type` | ActionType | — | Discriminator |
| `X` | int | virtual-desktop bounds | Endpoint position; rejected with guidance if out of bounds (FR-008) |
| `Y` | int | virtual-desktop bounds | As above |
| `DelayMs` | int | 0..3_600_000 | Wait before executing this row during playback; 0 = no wait (FR-007, edge case) |
| `Origin` | RowOrigin | — | Set at creation, never mutated by edits |

### ClickRow : ActionRow

| Field | Type | Validation | Notes |
|-------|------|------------|-------|
| `Button` | MouseButton | required | Default `Left` when created via pick/record (FR-002, FR-013) |

(`X`,`Y` = click point.)

### MoveRow : ActionRow

| Field | Type | Validation | Notes |
|-------|------|------------|-------|
| `Points` | List\<PointSample\> | ≥ 2 samples; first is segment start; last equals (`X`,`Y`) with max `TOffsetMs` | Underlying path preserved verbatim so either speed mode is honorable (FR-009); not individually editable in v1 |
| `SpeedMode` | SpeedMode | required | Default `Fixed` |
| `FixedSpeedPxPerSec` | double | > 0 | Default 500; used only when `SpeedMode = Fixed` |
| `EndClickButton` | MouseButton? | nullable | Non-null when the segment closed on a user click (FR-014): the click executes immediately after the path completes |
| `StartClickButton` | MouseButton? | nullable | Non-null for a **drag**: the button is held down from the path's first point through its last point during playback (FR-014/024a). Mutually normal role with `EndClickButton`; a drag row has no standalone click row |

(`X`,`Y` = segment endpoint = final point.)

### Sequence

Ordered list of action rows forming one playback cycle. Order mutations
(move up/down, insert-at-end, delete) are direct and immediate (FR-005).
Empty sequence blocks run start (edge case). No multi-select in v1.

### RunSettings

| Field | Type | Validation | Default | Notes |
|-------|------|------------|---------|-------|
| `Mode` | RunMode | required | `Infinite` | Mutually exclusive selection |
| `CycleCount` | uint | 1..999_999_999 | 1 | Used when `Mode = Cycles`; one cycle = one full pass |
| `DurationSeconds` | double | > 0, ≤ 86_400 | 60 | Used when `Mode = Duration`; expiry finishes current action then stops (FR-023) |
| `AbortOnManualMove` | bool | — | `false` | FR-028; persisted per profile (US6 scenario 3) |

### HumanizationSettings

| Field | Type | Validation | Default | Notes |
|-------|------|------------|---------|-------|
| `DelayJitterEnabled` | bool | — | `false` | FR-036 |
| `JitterPercent` | int | 0..100 | 20 | ± % of base delay; effective jitter capped at ±100 ms |
| `PositionOffsetEnabled` | bool | — | `false` | Applies to ClickRow positions only |
| `OffsetRadiusPx` | double | 1..100 | 10 | Uniform random offset within radius; endpoint stays in-bounds after offset (clamped to nearest valid point on the radius) |

### Profile

Named persisted unit (one file per profile, portable `Profiles\` folder).

| Field | Type | Validation | Notes |
|-------|------|------------|-------|
| `Name` | string | non-empty, ≤ 64 chars, valid Windows filename chars, unique case-insensitively (= filename sans `.json`) | Overwriting an existing name requires confirmation (FR-032) |
| `SchemaVersion` | int | currently `1` | Loader rejects higher major versions as malformed-with-warning |
| `Rows` | List\<ActionRow\> | each row individually valid | Order = execution order |
| `RunSettings` | RunSettings | valid | — |
| `Humanization` | HumanizationSettings | valid | — |
| `SavedAtUtc` | DateTimeOffset | — | Metadata only |

Disk contract: [contracts/profile-schema.md](contracts/profile-schema.md).

### Run (transient)

Exactly one active at a time (assumption). Owned by `PlaybackEngine`; observable
state exposed solely through `RunStateService`.

State machine:

```text
Idle --start(non-empty seq)--> Running
Running --stop pressed-->      Stopping   (finishes current action, no new one)
Stopping --> Idle              (boundary reached)
Running --kill / abort-move--> Idle       (immediate, any point incl. mid-action)
Running --cycles done-->       Idle       (automatic)
Running --duration elapsed & boundary reached--> Idle
Idle --start(empty seq)-->     Idle       (refused + message)
Idle --start while Running-->  ignored    (FR-018)
```

`Kill` and duration-expiry-during-final-action are valid from any running sub-state;
app close while running forces kill before teardown (FR-027).

### CaptureSession (transient)

At most one capture kind active; `CaptureKind` is the single discriminator shared
with the InputCapture contract.

```text
None --pick shortcut/button-->        PickPosition
PickPosition --next click-->          None   (row appended; click swallowed, FR-004)
PickPosition --pick shortcut-->       None   (cancel, no row)
None --record toggle (F7)-->          RecordClicksOnly or RecordMovement
                                      (per current movement-toggle state, FR-012)
RecordClicksOnly:
    each real click -> one ClickRow appended (FR-013)
RecordMovement (gesture-aware, FR-014/014a):
    open segment --press held + move + release--> drag row: MoveRow closed with
        StartClickButton set (button held from start through end); next segment opens
        if still recording (FR-014a)
    open segment --static press + release (no move)--> click row appended; the
        preceding open segment, if any, closes tagged with EndClickButton (preserves
        the move-then-click representation)
    open segment --record toggle-->   segment finalized without click; session -> None
    any gesture still open when recording stops --> resolved safely (closed as drag if
        it moved, as click otherwise)
Any Recording kind --record toggle--> None
RecordClicksOnly <--F8--> RecordMovement  (movement toggle flips kind; applies to the NEXT segment)
AbortWatch: engine-scoped watch during runs with abort-on-move enabled (FR-028);
            never combined with Pick/Recording sessions.
```

## Invariants & cross-entity rules

1. Coordinates anywhere in the system live in the same virtual-desktop physical-pixel
   space; no conversion at storage boundaries (D5).
2. A `MoveRow.Points` last sample always agrees with the row's `X`,`Y` (enforced at
   record time and validated at load).
3. `RowOrigin.Recorded` never changes behavior — list rendering only (FR-010).
4. Only `RunStateService` mutates `RunPhase`; UI reads it reactively (Principle IV).
5. Profile save replaces exactly one file; load failure never mutates editor state
   (Principle V, FR-034/035).
6. Hotkeys are fixed constants mapped in `HotkeyMap` — no persistence in v1 (Q2/Q3
   clarifications); parser kept pure and unit-tested for v2 groundwork.
