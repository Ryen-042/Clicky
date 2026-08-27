# V3 Deferred Features

Features explicitly deferred beyond v2, recorded here so they can be picked up without
re-litigating decisions. Each entry captures the decision made, why it was deferred,
and a full description for future implementation. (See also `v2-deferred-features.md`
for earlier deferrals.)

---

## 1. Multi-Select Bulk Operations in the Action List

**Status**: Deferred to v3 (decided during clarification session 2026-08-21,
feature `001-mouse-record-replay`).

**Source decision**: v1 keeps every list interaction single-row (delete / move up /
move down on one row at a time). Bulk selection adds selection state, modifier-click
handling, and batch-edit semantics to every list interaction before the core
record/replay value is proven. The data model is unaffected by this deferral — rows
are independent entries, so bulk operations can be layered on later without touching
the profile format.

### Current v1 behavior (baseline)

The sequence list supports exactly one operation target at a time: delete a row, move
a row up, or move a row down. There is no concept of selection, no Ctrl/Shift-click,
and no way to remove or reorder more than one row per interaction.

### Proposed v3 behavior

- **Selection model**: click selects one row; Ctrl-click toggles individual rows;
  Shift-click selects a contiguous range; Ctrl+A selects all; Escape clears selection.
- **Bulk delete**: a single command removes all selected rows. Because deletion is
  destructive, it MUST require explicit confirmation whenever more than one row is
  selected (consistent with the project constitution's confirmation principle).
- **Bulk reorder**: two supported strategies, evaluated during v3 design:
  - Move the entire selected block up/down as a unit using the existing up/down
    controls (block moves as if pre-hewn, preserving internal order).
  - Drag-and-drop repositioning of the selected block between two drop indicators.
- **Selection persistence rules**: selection is cleared when switching profiles,
  reloading the profile list, or starting/stopping a run; it is clamped (not silently
  discarded) when rows above the selection are deleted.
- **Visual state**: selected rows get a distinct highlight that does not conflict
  with the recorded-vs-manual row distinction introduced in v1.
- **Optional bulk field edit** (stretch): apply one delay value to all selected rows
  via a small inline editor; coordinates and buttons stay per-row.

### Edge cases to handle in v3

- Deleting selected rows while a run is active — either block editing during runs or
  define whether the running cycle uses the pre-edit snapshot; must be decided, never
  implicit.
- Selection containing both recorded and manually-added rows — bulk ops treat them
  identically (the recorded badge is presentation-only).
- Select-all followed by delete on a very long recording (thousands of rows) —
  confirmation dialog should show the count; operation must remain responsive.
- Profile loaded externally changed between selection and bulk operation — stale
  selections must not act on rows the user did not see.

### Open questions for v3 design

- Drag-and-drop versus button-based block moves (or both).
- Whether bulk delay editing makes the cut or stays out of scope.
- Whether undo for bulk delete is required or the confirmation dialog suffices.
