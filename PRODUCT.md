# Product

<!-- impeccable:product-schema 1 -->

## Platform

web

## Users

- **Desktop gamers on Linux (especially Wayland) and Windows:** Automating repetitive in-game loops, resource farming, context-menu actions, and inventory drag-and-drop while relying on natural pointer trajectories (`WindMouse`) and a guaranteed emergency stop.
- **Desktop & productivity users:** Automating repetitive GUI clicks, form actions, and multi-step desktop routines without writing or maintaining scripts.
- **Developers & QA testers:** Running repeatable manual UI interaction sequences across desktop or web windows.

## Product Purpose

**Autoclicker** is a cross-platform desktop mouse automation tool that lets users configure, order, and execute single-point clicks or mixed multi-step mouse sequences (`Click`, `DoubleClick`, `Hold`, and two-point `Drag`) across Windows, Linux (X11), and Linux (Wayland).

Success means a user can launch the app, capture or enter target coordinates in seconds, run a reliable click or mixed sequence with optional human-like movement, and stop execution immediately at any moment without ever leaving a mouse button stuck down.

## Positioning

First-class, user-space **Linux Wayland** mouse automation alongside Windows and Linux X11 — requiring no `root` privileges, `/dev/uinput` permissions, or external scripting Daemons — paired with safe high-level step sequences (`ClickStep`), `WindMouse` trajectory physics, and mandatory per-session Wayland emergency-stop verification.

Autoclicker is intentionally scoped as a fast, specialized mouse automation utility (growing toward portable sequence presets/profiles) rather than a complex general-purpose macro recorder or scripting language.

## Operating Context

- **Runtime & UI stack:** Native desktop application built with **.NET 8**, **C#**, and **Avalonia UI** (`FluentTheme`), structured into `Autoclicker` (core + UI), `Autoclicker.Desktop` (entry point), and `Autoclicker.Tests` (xUnit test suite).
- **Real usage scene:** Configured side-by-side with target games, desktop apps, or browsers. When execution starts, the main window hides (with an optional `0`, `3`, or `5 s` translucent full-screen countdown overlay) so targets underneath are unobstructed, and restores automatically when stopped.
- **Display-server integration:**
  - **Windows:** Win32 `SendInput` and global `ESC` hotkey listener.
  - **Linux (X11):** XTest / X11 input injection and global `ESC` hotkey listener.
  - **Linux (Wayland):** `org.freedesktop.portal.RemoteDesktop` + `ScreenCast` stream coordinate calibration (`WaylandPointerCalibrator`, `AxisTransform`), paired with `org.freedesktop.portal.GlobalShortcuts` or user-session D-Bus (`com.autoclicker.app` `Stop`) for emergency interruption.
- **Persistence & diagnostics:** Auto-saves settings and sequences atomically to `~/.config/Autoclicker/settings.json` (Linux) or `%APPDATA%\Autoclicker\settings.json` (Windows), and writes rolling daily logs via Serilog under `$XDG_STATE_HOME/Autoclicker/logs` or `%LOCALAPPDATA%\Autoclicker\logs`.

## Capabilities and Constraints

### Confirmed Capabilities
- **Mixed step sequences (`ClickStep[]`):** Ordered steps combining `Click`, `DoubleClick`, `Hold` (`1..60000 ms`), and `Drag` (`Start → End`), each with its own mouse button (`Left`, `Right`, `Middle`), repeat count (`×1..×999`), and optional post-action delay (`DelayAfterMs`).
- **Two-mode coordinate input:** Interactive translucent multi-monitor crosshair overlay (`PickCoordinateAsync` for 1-point steps; two-phase `PickDragCoordinatesAsync` with origin marker and live guide line for `Drag`), plus manual `X, Y` coordinate entry/editing for 1-point steps.
- **Hybrid timing:** Global *start-to-start* cadence (`[Min, Max]` ms fixed or randomized) when a step's delay is `0`, and full *post-action* pause after button release when a step defines `DelayAfterMs > 0`.
- **Natural pointer movement:** Optional `WindMouse` human-like trajectories (`Slow`, `Normal`, `Fast`) and per-action coordinate jitter (`±0..50 px`).
- **Preferences & maintenance:** `System` / `Light` / `Dark` theme selection, `Always on top` toggle, start countdown (`0`, `3`, `5 s`), factory-defaults reset (preserving saved steps), Wayland shortcut verification wizard, and in-app log folder inspection/cleanup.

### Technical & Product Constraints
- **Wayland single-monitor portal bound:** A Wayland `ScreenCast`/`RemoteDesktop` session shares one monitor at a time; cross-monitor drags and cross-monitor step sequences are validated and blocked upfront on Wayland.
- **Mandatory Wayland stop-key verification:** Because Wayland isolates global keystrokes, `Start Autoclick` remains disabled every Wayland session until the user triggers their configured emergency shortcut once to prove live signal delivery.
- **Guaranteed button release:** Cancellation mid-`Hold` or mid-`Drag` always executes `ButtonAsync(..., isDown: false)` inside `finally` blocks.
- **Scope boundary:** Keyboard macro scripting, conditional branching, and low-level `MouseDown`/`MouseUp` primitives are intentionally excluded to keep the tool fast, predictable, and safe.

### Open / Deferred Product Decisions
- **UI localization:** Interface copy and documentation are maintained in English for now; multi-language localization (`EN` / `ES`) remains an optional future enhancement after core functionality stabilizes.
- **Release packaging:** Currently versioned as `0.1.0-dev (<commit>)`. Planned open-source distribution via GitHub Releases (standalone binaries, with Linux AppImage / Flatpak packaging formats to be finalized at first release).
- **Sequence profiles:** Exportable/importable named sequence presets (`.json`) are planned on the roadmap (`Docs/ROADMAP.md`).

## Brand Commitments

- **Name & repository:** `Autoclicker` (`https://github.com/skb127/Autoclicker`).
- **Voice:** Concise, technical-clear English UI copy where controls name their exact action and validation dialogs state both the constraint and how to recover.
- **Assets:** Currently ships with the scaffold placeholder icon (`Autoclicker/Assets/avalonia-logo.ico`); no custom brand mark has been locked yet.

## Evidence on Hand

- **Production source & tests:** `Autoclicker/`, `Autoclicker.Desktop/`, and `Autoclicker.Tests/` (89 automated xUnit tests).
- **Technical documentation:** `README.md`, `Docs/windmouse_explanation.md`, `Docs/analysis_wayland_hotkey.md`, and `Docs/ROADMAP.md`.
- **Absences not to fabricate:** No published release versions, benchmark claims, user testimonials, or custom logo/brand assets exist yet.

## Product Principles

1. **Safety before execution:** Never let an automated loop trap the user — require verified stop mechanisms on restricted display servers and guarantee mouse button release on every cancellation path.
2. **Zero-friction default, capable sequence ceiling:** Launching the app must always start ready for an immediate `Left · Click`, while scaling smoothly to mixed multi-step sequences without exposing error-prone low-level primitives.
3. **Cause and effect stay together:** Step configuration, coordinate capture, and sequence inspection belong in one continuous workflow, clearly separated from global loop and cursor-physics settings.
4. **Respect OS boundaries in user space:** Work cleanly with native platform APIs and Wayland XDG portals rather than demanding elevated privileges or brittle kernel workarounds.
5. **Focused mouse specialist:** Add depth through high-value mouse automation workflows (such as saved presets) rather than drifting into a bloated scripting environment.
