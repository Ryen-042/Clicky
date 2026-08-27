<!--
SYNC IMPACT REPORT
==================
Version change: (unratified template scaffold) -> 1.0.0
Modified principles:
  - [PRINCIPLE_1_NAME] -> I. Safety First: Guaranteed Abort (NON-NEGOTIABLE)
  - [PRINCIPLE_2_NAME] -> II. Input Simulation Correctness
  - [PRINCIPLE_3_NAME] -> III. System Stability: Defensive Hooks & Hotkeys
  - [PRINCIPLE_4_NAME] -> IV. UI State Fidelity
  - [PRINCIPLE_5_NAME] -> V. Resilient Persistence
Added sections:
  - VI. Explicit Confirmation Over Silent Assumption (new principle)
  - VII. Test Strategy (new principle)
  - Platform Constraints (Section 2)
  - Development Workflow & Quality Gates (Section 3)
  - Governance (filled)
Removed sections: none (template example comments removed)
Follow-up TODOs: none
-->

# Clicky Constitution

## Core Principles

### I. Safety First: Guaranteed Abort (NON-NEGOTIABLE)

Every feature that can run indefinitely (playback loops, recording sessions,
repeat modes) or send input to arbitrary windows MUST have a guaranteed,
always-responsive way to stop it. A global kill hotkey MUST remain functional
even when the main/UI thread is busy or blocked; the stop path MUST NOT depend
on the same thread or lock that the runaway feature occupies. No feature may
ship, merge, or ship behind a flag without a working abort path. Rationale: an
autoclicker that cannot be stopped is actively hostile to the user's system —
a stuck click loop can make the machine unusable and force a hard power-off.

### II. Input Simulation Correctness

All coordinate math MUST operate in multi-monitor virtual-desktop space
(`SM_XVIRTUALSCREEN`/`SM_CXVIRTUALSCREEN` bounds), never assuming the primary
monitor origin is (0,0) or that negative coordinates are invalid. Absolute
input injection (`SendInput` with `MOUSEEVENTF_ABSOLUTE|VIRTUALDESK`) MUST use
normalized 0–65535 mapping across the full virtual desktop. Elevation/UIPI
limitations (this app failing to inject into elevated windows while itself
unelevated) MUST be detected and surfaced to the user with actionable guidance;
injection failures MUST NEVER be silently swallowed or logged-only. Rationale:
silent coordinate drift clicks the wrong targets; silent UIPI failure makes
features appear broken at random with no diagnostic trail.

### III. System Stability: Defensive Hooks & Hotkeys

Low-level hook callbacks (`WH_MOUSE_LL`, `WH_KEYBOARD_LL`) and hotkey handlers
MUST be fast and defensive: they MUST NOT block, wait on locks that may be held
elsewhere, perform disk or network I/O, or call into long-running work. Work
MUST be marshaled to worker threads; callbacks return promptly or the entire
system input pipeline stalls for every process. All hooks and hotkeys MUST be
unregistered on normal exit AND on crash paths (unhandled-exception handlers,
`finally` blocks); leaked hooks outliving the process destabilize the host
until reboot. Rationale: the app shares the OS-wide input pipeline with every
other application; a misbehaving hook degrades the whole desktop.

### IV. UI State Fidelity

The always-on-top window, the action list, and actual hook/playback/recording
state MUST stay in sync at all times. There MUST be a single source of truth
for run state; every state transition updates the UI synchronously with the
transition, not on a timer or best-effort refresh. Stale UI MUST NOT survive:
showing a run as active when it has stopped, or vice versa, is a defect of the
same severity as the underlying state bug. Rationale: users aim the mouse and
press keys based on what the UI claims; divergence causes real mis-clicks on
the user's real desktop.

### V. Resilient Persistence

Profile load/save MUST handle malformed, partially written, or missing files
without crashing the app and without losing the in-memory sequence being
edited. Loading MUST validate schema and fail soft (report, keep current
in-memory state, offer recovery); saving MUST be atomic (write-temp-then-
replace) so a crash mid-save cannot corrupt the previous good profile.
Rationale: profiles are user labor; a parser exception destroying hours of
recorded macros is unacceptable, and corrupt saves compound into data loss.

### VI. Explicit Confirmation Over Silent Assumption

Anything destructive (deleting a profile, overwriting an existing save,
clearing a recording) or ambiguous (behavior not covered by the spec) MUST
require explicit user confirmation before proceeding. The app MUST NOT assume
consent, auto-overwrite, or pick silent fallbacks for unspecified behavior;
ambiguity is resolved by asking the user or deferring to a spec decision, never
by guessing. Rationale: this app moves the user's cursor and types on their
behalf; silent surprises erode trust faster than any missing feature.

### VII. Test Strategy

Coordinate math (virtual-desktop mapping, normalization), hotkey parsing, and
profile serialization MUST have unit tests; these are pure logic and MUST be
covered before merge. Manual verification is acceptable — and expected — for
UI/timing-sensitive behavior (real input injection, hook latency, focus
interactions) where automated tests are flaky or non-representative; such
manual checks MUST be recorded in the feature's test notes. Rationale: the
error-prone core of this app is deterministic math and parsing, which tests
catch cheaply; forcing brittle end-to-end automation of real input adds cost
without comparable value.

## Platform Constraints

- Language/framework: C# with WPF on .NET; no migration away from WPF without
  a constitution amendment.
- OS integration exclusively through Win32 interop (P/Invoke): `SendInput`,
  low-level hooks via `SetWindowsHookEx`, `RegisterHotKey`. Third-party
  input-injection or hooking libraries are prohibited unless justified in the
  feature plan and approved during review.
- Target supported Windows versions (Windows 10 1809+ / Windows 11); behavior
  differences across versions relevant to input injection MUST be noted in
  feature plans.
- The app runs unelevated by default; any elevation-dependent behavior MUST
  follow Principle II (detect and surface, never swallow).
- Runtime development guidance lives in `.specify/` templates and feature
  specs; this constitution governs principles, not implementation recipes.

## Development Workflow & Quality Gates

- Every feature spec MUST identify which constitution principles it touches
  and how it complies; a spec for any indefinitely-running or input-sending
  feature MUST describe its abort path explicitly (Principle I).
- Review checklist gates (all MUST pass before merge):
  - Kill/abort mechanism present, independent of the busy main thread.
  - Coordinate math uses virtual-desktop space; unit tests updated.
  - Hook callbacks contain no blocking work; cleanup verified on success and
    exception paths.
  - UI transitions driven by the single source of truth; no polling-based
    state sync introduced.
  - Persistence round-trip covered by tests including malformed-input cases.
  - Destructive flows gated behind explicit confirmation.
- Manual test results for timing-sensitive behavior MUST be attached to the
  feature's pull request description.

## Governance

- This constitution supersedes all other development practices, conventions,
  and ad-hoc decisions within the Clicky repository. Conflicts are resolved in
  favor of the constitution.
- Amendments: any principle change requires an edit to this document, a Sync
  Impact Report comment, and a semantic version bump (MAJOR: removal or
  redefinition of a principle; MINOR: new principle or materially expanded
  guidance; PATCH: clarifications and wording).
- Compliance review: every pull request and code review MUST verify adherence
  to the review checklist above; unverifiable compliance blocks merge.
- Complexity beyond what a feature spec justifies MUST be rejected in review.

**Version**: 1.0.0 | **Ratified**: 2026-08-21 | **Last Amended**: 2026-08-21
