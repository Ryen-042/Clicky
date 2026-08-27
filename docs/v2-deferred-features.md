# V2 Deferred Features

Features explicitly deferred from v1, recorded here so they can be picked up without
re-litigating decisions. Each entry captures the decision made, why it was deferred,
and a full description for future implementation.

---

## 1. User-Rebindable Global Shortcuts

**Status**: Deferred to v2 (decided during clarification session 2026-08-21,
feature `001-mouse-record-replay`).

**Source decision**: v1 ships with fixed default shortcuts and no rebinding UI. The
shortcut set is small and core-loop; a settings surface would delay proving the core
record/replay value. Rebinding can be added later without breaking the profile format
or existing saved data.

### Current v1 behavior (baseline)

Global shortcuts are hard-coded defaults (proposed: Pick = F6, Record toggle = F7,
Movement toggle = F8, Start = F9, Stop = F10, Kill = F12). They work system-wide while
the app is unfocused. If another application has already registered a conflicting key,
the app reports the conflict but offers no remedy beyond manual workarounds.

### Proposed v2 behavior

- **Settings screen** with one row per shortcut action: Pick Position, Record Toggle,
  Movement Toggle, Start Run, Stop Run, Kill Run.
- Each row shows the current binding and a **capture control**: click it, press the
  desired key combination, and the new binding takes effect immediately.
- **Key combinations**: support single keys plus modifier combos (Ctrl/Alt/Shift/Win +
  key). Plain letter/number keys should be allowed but discouraged via a confirmation
  prompt, since they are likely to collide with typing and games.
- **Conflict detection at bind time**: when the chosen combination is already used by
  another action in the app, reject with an inline message. When it cannot be
  registered with the OS (already claimed elsewhere), show a clear error and keep the
  previous binding — never leave the user with a silently dead shortcut.
- **Persistence**: bindings are stored in an app-level settings store (not inside
  individual profiles), so all profiles share one keyboard map. Reset-to-defaults
  button restores the v1 key set.
- **Safety rule (non-negotiable)**: the Kill shortcut must always remain registered
  and functional. During rebinding, kill is never left unassigned: the user must pick
  a new key before the old one is released, and any failed re-bind of kill falls back
  to the previous working binding automatically.
- **Migration**: on first run after upgrade, settings default to the v1 keys; no user
  action required.

### Edge cases to handle in v2

- Binding a key that some games consume exclusively (raw input) — surface a warning
  that the shortcut may not fire in those games.
- Two actions bound to the same combination across app restarts (e.g., settings file
  hand-edited) — detect at startup, keep the first action bound, unassign the second,
  and warn.
- Modifier-only or invalid captures (pressing only Shift, holding multiple modifiers)
  — ignore and keep listening until a valid combo is captured, with Escape canceling.

### Open questions for v2 design

- Whether mouse-button combinations (e.g., X1+X2) may be bound as shortcuts.
- Whether per-profile shortcut overrides make sense or the single global map is enough.
- Whether a "double-tap" gesture option is worth supporting for kill.
