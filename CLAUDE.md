# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project status

Plasma Remote lets an Android phone (a PWA) control a KDE Plasma desktop on Wayland with several monitors. `PLAN.md` (in Spanish) is the single source for scope, architecture, endpoints and open decisions (marked **[DECIDIR]**: do not implement anything that depends on one until the user decides it). `docs/findings.md` has the exact commands verified in Phase 0. Read both before proposing code. Phases 1 (backend), 2 (PWA) and 3 (gestures, vibration) are built and in use from the phone.

## Commands

```sh
dotnet build                                   # whole solution (PlasmaRemote.slnx)
dotnet test                                    # tests/PlasmaRemote.Tests
dotnet test --filter WindowIdMustBeAGuid       # one test
node --test tests/web                          # gesture classifier (wwwroot/gestures.js)
dotnet run --project src/PlasmaRemote          # http://localhost:5247; must run inside the Plasma session
```

The installed service runs a self-contained build from `~/.local/share/plasma-remote` (install steps at the top of `deploy/plasma-remote.service`). To ship a change: `dotnet publish src/PlasmaRemote -c Release -r linux-x64 --self-contained -o ~/.local/share/plasma-remote && systemctl --user restart plasma-remote`. The phone reaches it through `tailscale serve --bg 5247` at `https://<host>.<tailnet>.ts.net`. Local `curl` POSTs need `-H 'Origin: http://localhost:5247'`.

## How the backend works

Everything is in `src/PlasmaRemote/Program.cs`. Settings that matter (URL, allowed hosts, web root) are set in code, never read from the current directory. Outside tools are started with `Cli.Exec`, which passes arguments as a list, never through a shell. `KWin.Run(expression)` writes a temporary KWin script that sends `JSON.stringify(expression)` back with `callDBus` to the backend's own D-Bus object (`org.plasmaremote.Backend`, via Tmds.DBus), then unloads it. `KWin.OnWindow(guid, script)` wraps a fixed action (from the `windowActions` list) around the window with that id. A JS error in the script shows up as a 2 s timeout. `GET /icons/{app}` finds an app's icon like the desktop does: its `.desktop` file's `Icon=`, then the icon theme from kdeglobals and the themes it inherits, then hicolor and `/usr/share/pixmaps`. The app name only picks a file name (`Icons.IsAppName`), and SVGs go out with a CSP that blocks scripts, since one opened directly is a page on this origin. `GET /media` reads the MPRIS players (`org.mpris.MediaPlayer2.*`, minus KDE Connect's, which are the phone's own media) with Tmds.DBus; the choice of player is the pure `Media.Pick`, so it is tested without a bus. The D-Bus connections open on first use, so the tests run without a session bus.

`POST /type` turns text into key chords with `Typing` (a fixed table for the PC's layout, US alt-intl: unknown characters are refused, never pasted through the clipboard) and writes them to ydotoold's socket, 10 ms apart. The touchpad uses a WebSocket (`/pointer`) instead of POSTs: text messages (`move dx dy`, `scroll notches`, `click left|right|back|forward`, and `down`/`up` with the same buttons for dragging) are checked by `Pointer.Parse` and written as raw `struct input_event`s to ydotoold's socket, with no process per movement. When the socket closes, buttons still held down are released, so a phone that drops mid-drag never leaves one stuck. The Origin check covers the WebSocket handshake too (it is a GET).

The PWA is plain JavaScript with no build step (`wwwroot/index.html` + `app.js`), copied next to the binary on build. Window captions come from other apps: render them with `textContent`, never `innerHTML`. `gestures.js` holds the gesture table, the pure `classify()` and the air-mouse maths `airDelta()` (gyroscope rates projected on the gravity axis), with no DOM access, so Node can test it; keep DOM code in `app.js`.

Tests (`tests/PlasmaRemote.Tests/ApiTests.cs`) only send requests that must be rejected before anything runs on the desktop. Keep it that way: a test that passes validation would really press keys, rotate monitors or lock the session.

## Non-obvious rules

- The backend must run **inside the graphical session** as a `systemd --user` service, because it needs the D-Bus session bus and `WAYLAND_DISPLAY`. It will not work as a system service or over plain SSH.
- Keep one project (`src/PlasmaRemote`, PWA in `wwwroot`). Do not split it without a reason.
- Prefer `invokeShortcut` on kglobalaccel over simulated keys, including for media, volume and session lock. ydotool is only for keys, sent as key codes (`ydotool key 29:1 46:1 46:0 29:0`), never `ydotool type`.
- Identify monitors by output name (`DP-1`), never by kscreen id: the id changes when monitors are plugged in.

## Hard constraints

- **Closed action list:** never accept arbitrary shell commands, or arguments that are passed through to a shell, from the client. Shortcut names, output names, rotation directions and key codes are validated against fixed lists.
- **Window ids go into the text of a KWin script,** so they must pass `Guid.TryParse` first. Anything else becomes JavaScript running inside KWin.
- The backend listens only on `localhost`; `tailscale serve` publishes it on the tailnet with a valid HTTPS certificate. Never use `tailscale funnel` or bind to other interfaces.
- There is no token in the MVP: the tailnet is the authentication. Because of that, reject every request whose `Host` is not `localhost` or the machine's `*.ts.net` name (stops DNS rebinding), and every `POST` whose `Origin` is not the PWA's own origin (stops web pages in the PC's browser from posting to `localhost`). If the tailnet is ever shared with other people, a token becomes necessary.
