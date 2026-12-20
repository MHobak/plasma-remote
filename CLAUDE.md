# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project status

There is no code yet. Plasma Remote lets an Android phone (a PWA) control a KDE Plasma desktop on Wayland with several monitors. `PLAN.md` (in Spanish) is the single source for scope, architecture, endpoints and open decisions (marked **[DECIDIR]**: do not implement anything that depends on one until the user decides it). `docs/findings.md` has the exact commands verified in Phase 0. Read both before proposing code. Phase 1 (backend) is next.

There are no build, lint or test commands yet. Add them to this file when the project is scaffolded.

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
