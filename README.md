# Clicky

A Windows desktop **auto-clicker and macro recorder**. Build a sequence of mouse clicks, mouse movements and keyboard presses, either by picking positions on screen or by recording what you do, then replay it on a loop, for a fixed time, or a set number of cycles. Save sequences as named profiles and launch them from global hotkeys.

Built with C# / .NET 10 and WPF. No third-party runtime dependencies.

---

## Contents

- [Features](#features)
- [Requirements](#requirements)
- [Getting started](#getting-started)
- [Using Clicky](#using-clicky)
- [Global hotkeys](#global-hotkeys)
- [Action rows](#action-rows)
- [Run settings](#run-settings)
- [Humanization](#humanization)
- [Profiles](#profiles)
- [Safety](#safety)
- [Data and file locations](#data-and-file-locations)
- [Development](#development)
- [Project layout](#project-layout)
- [Limitations](#limitations)

---

## Features

**Building sequences**
- **Pick position**: press a hotkey, click anywhere on screen, and a Click row is added. The pick click is swallowed, so it never reaches the app underneath.
- **Record**: capture clicks (and optionally full mouse movement and drags) as you perform them. Recording is passive; the target apps still receive your input.
- **Keyboard rows**: add key presses by capturing them, as a sequence (`A` then `B`), a chord (`Ctrl+C`), or separate key-down / key-up rows for holding keys.
- **Trim pauses** while recording to drop long idle gaps.
- Edit any row's coordinates, button, delay and keys afterwards.

**Organising**
- Enable/disable rows without deleting them.
- **Groups**: label rows, then select, enable, disable, rename or remove a whole group from the Groups tab.
- Bulk actions: duplicate, move up/down, delete, set delay, jump to a step number. Everything is also on the row context menu.
- **Positions overlay**: show every click target as a numbered marker on screen.

**Playback**
- Run modes: **Cycles**, **Duration**, or **Infinite**.
- Configurable **start delay** so you can switch windows before the first action.
- Movement speed: **Fixed** px/s, or **Real-time** replay of the recorded timing with a speed multiplier.
- Optional **humanization**: delay jitter and click-position offset.
- Two input injection methods (`SendInput` or native syscall).

**Profiles and shortcuts**
- Save and load named profiles as plain JSON.
- Assign a **global shortcut** (e.g. `Ctrl+Alt+1`) to any profile to play it directly.
- Rebind the app's own hotkeys from the Shortcuts tab.
- Light and dark theme, always-on-top option.

**Safety**
- A **Kill** hotkey that stops input immediately and never depends on the UI thread.
- Optional abort when you move the mouse manually during a run.
- Warning when the target window is elevated and Clicky is not, with a one-click restart as administrator.

## Requirements

| | |
|---|---|
| OS | Windows 10 (1809+) or Windows 11, x64 |
| To run a published build | Nothing else (self-contained) |
| To build from source | [.NET 10 SDK](https://dotnet.microsoft.com/download) |
| Optional | [`just`](https://just.systems) task runner (`winget install Casey.Just`) |

## Getting started

### Build and run from source

```powershell
git clone https://github.com/Ryen-042/Clicky.git
cd Clicky
dotnet run --project src/Clicky.csproj
```

### Publish a standalone executable

```powershell
just publish
# or, without just:
dotnet publish src/Clicky.csproj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist
```

The single-file `Clicky.exe` lands in `dist/`.

### Task runner recipes

| Command | What it does |
|---|---|
| `just restore` | Restore NuGet packages |
| `just build` | Debug build of the app and tests |
| `just release` | Release build of the app |
| `just test` | Run the unit tests |
| `just verify` | Build, then test (pre-commit gate) |
| `just run` | Launch the app |
| `just publish` | Self-contained single-file exe into `dist/` |
| `just clean` | Remove build output |

## Using Clicky

### Quick start

1. Launch Clicky. Press **F6**, then click a spot on screen. A Click row appears.
2. Repeat for each target, or press **F7** to record a sequence by performing it.
3. Pick a run mode on the **Options** tab (Cycles, Duration, Infinite) and set the start delay.
4. Press **F10** to start. Press **F11** to stop, or **F12** to kill.
5. Give the profile a name and **Save As…** to reuse it later.

### Recording

- **F7** toggles recording. A small indicator window shows while it is active.
- **F8** toggles movement capture. With it **off**, only clicks are recorded. With it **on**, mouse movement and click-drag gestures are recorded as Move rows.
- Recorded rows are visually distinct from manual ones.

### Tabs

| Tab | Purpose |
|---|---|
| Sequence (main) | The row list, row toolbar, and Start / Stop / Kill buttons |
| Options | Run mode, appearance, recording, safety, humanization, profiles |
| Shortcuts | View and rebind the app's global hotkeys |
| Groups | Browse and act on row groups |

## Global hotkeys

These work system-wide, even when Clicky is not focused.

| Default | Action |
|---|---|
| `F6` | Pick a position (press again to cancel) |
| `F7` | Start / stop recording |
| `F8` | Toggle movement recording |
| `F9` | Show / hide the positions overlay |
| `F10` | Start run |
| `F11` | Stop run (after the current action) |
| `F12` | **Kill**: stop immediately |

Hotkeys can be rebound on the **Shortcuts** tab. If another program already owns a key, Clicky tells you rather than leaving a silently dead shortcut.

## Action rows

| Type | Fields | Notes |
|---|---|---|
| **Click** | X, Y, button (Left / Right / Middle / X1 / X2), delay | Coordinates are virtual-desktop pixels, so multi-monitor and negative coordinates work |
| **Move** | Recorded path, speed mode, speed, optional start/end click button, delay | Fixed px/s or real-time replay with a 0.1x to 10x multiplier |
| **Key** | Keys, mode, hold time, gap, delay | Modes below |

**Key modes**

| Mode | Behavior |
|---|---|
| Sequence | Press and release each key in turn (down, hold, up, gap, next) |
| Chord | Hold all keys together, then release (e.g. `Ctrl+C`) |
| Down | Press and keep held until a later Up row, or the end of the run |
| Up | Release keys held by an earlier Down row |

Every row has a **delay** (0 to 3,600,000 ms) applied before it runs, an **enabled** flag, and an optional **group** label.

## Run settings

| Setting | Range / values | Default |
|---|---|---|
| Mode | Cycles, Duration, Infinite | Infinite |
| Cycle count | 1 to 999,999,999 | 1 |
| Duration | up to 86,400 s | 60 s |
| Start delay | 0 to 3,600 s | 5 s |
| Abort on manual mouse move | on / off | on |
| Input method | SendInput, NativeSyscall | SendInput |

In **Duration** mode the action running at the deadline completes, and nothing further starts.

## Humanization

Both options are off by default.

| Option | Range | Effect |
|---|---|---|
| Delay jitter | 0 to 100 % (max 100 ms) | Randomizes each delay |
| Position offset | radius 1 to 100 px | Lands clicks at a random point near the target |

> Note: both injection methods mark events as injected at the OS level (`LLMHF_INJECTED` / `LLKHF_INJECTED`). Humanization changes timing and position only. It does not make input indistinguishable from hardware.

## Profiles

A profile stores the row list, run settings, humanization settings, movement defaults and an optional shortcut. Profiles are stored as readable JSON, one file per profile.

- **Save As… / Load / Reload / Play** are on the Options tab.
- Names are up to 64 characters and must be valid Windows file names.
- Give a profile a shortcut such as `Ctrl+Alt+1` or `Shift+F5` to play it from anywhere. Modifiers are `Ctrl`, `Alt`, `Shift` and `Win`.
- Malformed or unrecognised profile files are rejected with an error and do not crash the app.

## Safety

- **Kill (F12)** halts injected input regardless of UI state.
- **Abort on manual move** stops a run if you move the mouse yourself.
- Held keys from Down rows are released when a run ends or is stopped, so no key is left stuck.
- **Elevated windows**: Windows blocks input from a normal process into an administrator window. Clicky detects this and offers **Restart as Administrator**.
- Use responsibly. Many online games and services prohibit automated input; check the rules of whatever you automate.

## Data and file locations

Clicky is portable and stores everything next to the executable:

| Path | Contents |
|---|---|
| `Profiles\*.json` | Saved profiles |
| `Logs\clicky-YYYYMMDD.log` | Daily logs (old logs are pruned) |
| `settings.json` | App-level settings (theme, hotkeys, always-on-top, etc.) |

## Development

```powershell
just verify        # build + test
just test          # tests only
```

Tests live in `tests/` (xUnit) and cover coordinate math, hotkey parsing, humanization bounds, profile serialization (round-trip and malformed input), keyboard and shortcut handling, and playback fixes.

The project was built with the [Spec Kit](https://github.com/github/spec-kit) workflow. Design artifacts are in `specs/001-mouse-record-replay/` (spec, plan, data model, contracts, quickstart validation scenarios) and `docs/`.

## Project layout

```
src/
  Models/            Rows, profile, run/humanization/movement settings
  Services/          Playback engine, input capture and injection, hotkeys,
                     profile store, settings, logging, theme, elevation monitor
  ViewModels/        MVVM view models (main window, groups, selection, shortcuts)
  Views/             WPF windows, overlays, recording indicator, key capture
  Infrastructure/    Paths, error reporting, relay command, converters
tests/               Unit tests
docs/                Project spec, implementation plan, deferred-feature notes
specs/               Spec Kit feature artifacts
```

## Limitations

- Windows only (uses Win32 hooks and input injection).
- Coordinates are absolute screen pixels. A change in monitor layout or DPI scaling can shift recorded positions.
- Cannot send input to elevated windows unless Clicky itself runs as administrator.
- Some games and anti-cheat systems block or flag injected input.
- Profile shortcuts and app hotkeys use global registration, so a key already claimed by another program cannot be used.

## License

No license has been specified yet, so all rights are reserved by default. Add a `LICENSE` file to grant reuse rights.
