# Contract: Internal Service Interfaces

Feature: `001-mouse-record-replay` | Date: 2026-08-21

Contracts between the service layer (`src/Services/`) and view models. These are the
app's internal seams: every constitution principle maps onto one of these boundaries.
Signatures are C#-shaped for precision; exact files may adjust names during tasks.

## IRunStateService — run lifecycle single source of truth (Principle IV)

```csharp
enum RunPhase { Idle, Running, Stopping }

interface IRunStateService {
    RunPhase Current { get; }
    event Action<RunPhase> PhaseChanged;   // raised on the state change, marshaled to UI thread by subscribers
    RunMode ActiveRunMode { get; }         // valid while not Idle
}
```

Rules: only `PlaybackEngine` transitions phases; every transition raises the event
before any further engine work; UI binds to `Current` — no polling copies
(FR-026, SC-008).

## IPlaybackEngine — run execution & abort paths (Principle I)

```csharp
interface IPlaybackEngine {
    bool TryStart(SequencePlan plan);      // false when empty sequence or already running (FR-018)
    void RequestGracefulStop();            // finish current action, then stop (FR-019)
    void Kill();                           // immediate abort, safe from any thread (FR-020/021)
}
```

Rules: `Kill()` is idempotent and MUST NOT touch the UI thread or dispatcher; it only
signals cancellation observed by the engine loop at ≤ ~20 ms granularity. `TryStart`
validates non-empty sequence. Duration expiry follows FR-023 boundary semantics.

## IHotkeyService — global shortcuts on an isolated pump thread (Principle I/III)

```csharp
enum HotkeyId { PickPosition, RecordToggle, MovementToggle, StartRun, StopRun, Kill }

interface IHotkeyService {
    event Action<HotkeyId> Pressed;                       // raised on hotkey thread; subscribers marshal
    IReadOnlyDictionary<HotkeyId, HotkeyResult> RegisterAll(IReadOnlyList<VKBinding> bindings);
    void UnregisterAll();                                  // must run on app exit (FR-027)
}

sealed record VKBinding(HotkeyId Id, string KeyName, uint VirtualKey, HotkeyModifiers Mods);
```

Rules: registration happens on a dedicated message-pump thread that is never the UI
thread; a failed registration surfaces per-key in the result map (FR-038 conflict
reporting) rather than throwing. Fixed defaults come from `HotkeyMap.Defaults`
(F6/F7/F8/F9/F10/F12 — clarified Q3).

## IInputCapture — recording + pick + abort-watch (Principle III)

```csharp
interface IInputCapture {
    void Start(CaptureKind kind);          // installs LL mouse hook on hook thread
    void Stop();
    event Action<CapturedClick> ClickObserved;        // marshaled off the hook thread
    event Action<MoveSegmentDelta> MoveSampled;       // batched point samples
    event Action<CapturedClick> GestureDownObserved;  // press seen during RecordMovement
    event Action<CapturedGesture> GestureUpObserved;  // release resolved as drag-or-click
    event Action PhysicallyMovedDuringWatch;          // abort-on-move signal (FR-028)
}
```

Rules: the low-level callback enqueues timestamped events and returns immediately;
all aggregation happens downstream. Click events are never dropped under flood
(grow/block); only movement samples may be coalesced (SC-004). In `PickPosition`
kind exactly one click is swallowed (return nonzero) then capture auto-stops
(FR-002..004). In `RecordClicksOnly`/`RecordMovement` kinds nothing is ever
swallowed (FR-015). In `RecordMovement` kind, presses and releases are tracked as
gestures (`GestureDownObserved`/`GestureUpObserved`): a release after held movement
denotes a drag, a release with no movement denotes a click (FR-014a). In
`AbortWatch` kind, injected events (`LLMHF_INJECTED`) are ignored and physical moves
raise the signal.

## IInputInjector — synthesis (Principle II)

```csharp
interface IInputInjector {
    void Click(MouseButton button, int x, int y);                 // absolute virtual-desktop px
    void MoveTo(int x, int y);
    void SendPath(IReadOnlyList<PointSample> points, SpeedMode mode, double fixedSpeedPxPerSec,
                  CancellationToken kill);                        // polls kill each slice (~16 ms)
    void SendDrag(MouseButton button, IReadOnlyList<PointSample> points, SpeedMode mode,
                  double fixedSpeedPxPerSec, CancellationToken kill);  // press-hold-move-release
}
```

Rules: all coordinates are physical virtual-desktop pixels normalized internally via
`CoordinateMath` (D5). Every public method accepts the kill token where work can span
time; mid-path cancellation leaves the cursor at the last completed sample.
`SendDrag` presses `button` at the first point, traces the path while holding it, and
releases at the last point; the held-button moves are delivered as injected mouse-move
events (not cursor teleports) so the target receives a true drag (FR-024a). The button
is released even if the token is cancelled mid-drag (finally-style guarantee).

## IProfileStore — persistence (Principle V, FR-031..035)

```csharp
interface IProfileStore {
    IReadOnlyList<ProfileSummary> LoadOrScan();            // startup load & reload rescan
    ProfileLoadResult Read(string name);
    void Save(Profile profile);                             // atomic tmp+replace
    event Action<IReadOnlyList<string>> WarningsSeen;      // malformed-file names for banner/log
}
```

Rules: malformed files never throw out of the store — they are skipped, named in
warnings, and logged; `Save` overwrites exactly `<name>.json` after caller-supplied
confirmation (FR-032 lives in the view model). Reload preserves editor state by
design: the store never pushes content into the editor.

## IElevationMonitor — mismatch surfacing (Principle II, FR-029/030)

```csharp
interface IElevationMonitor {
    bool SelfElevated { get; }
    bool ForegroundElevated { get; }
    event Action ElevationStateChanged;     // foreground change / startup re-check
}
```

Rules: computed via own token + foreground process token query (D7); access-denied
treated as elevated (fail visible). Banner logic derives purely from these values.

## ILogService — contained diagnostics (FR-039, SC-011)

```csharp
interface ILogService {
    void Info(string message);
    void Warn(string message);
    void Error(string message, Exception? ex = null);
}
```

Rules: rolling daily file in `Logs\`; writer consumes an internal channel so callers
never block; internal failures are swallowed (never propagate). The app's central
error-report helper writes to both UI surface and this log, guaranteeing SC-011.

## IVirtualDesktopMetrics / CoordinateMath — pure geometry (Principle II)

```csharp
interface IVirtualDesktopMetrics {
    Rect PhysicalBounds { get; }           // SM_XVIRTUALSCREEN family, refreshed on demand
}
static class CoordinateMath {
    static Point16 NormalizeToAbsolute(int x, int y, Rect bounds);  // 0..65535 virtual-desk mapping
    static bool IsInBounds(int x, int y, Rect bounds, out string guidance);
    static Point ApplyOffset(Point origin, double radiusPx, Random rng); // humanization; result clamped in-bounds
}
```

Rules: pure functions of inputs only — no Win32 calls inside math (unit-test target).
