# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project status

There is no code yet. `PLAN.md` (in Spanish) records the decisions so far, and `docs/findings.md` records the exact commands verified in Phase 0 and what is still pending. Read both before proposing code. Phase 0 (validation) is in progress. Do not implement anything that depends on an item marked **[DECIDIR]** until the user has decided it (see "Open decisions" below).

There are no build, lint or test commands yet. Add them to this file when the projects are scaffolded.

## What it is

Plasma Remote lets an Android phone control a Linux PC running KDE Plasma on **Wayland** with two or more monitors, without using the phone as a touchpad. From the phone you can activate windows grouped by monitor, rotate outputs, control media (MPRIS), send special keys with sticky modifiers, and use configurable gestures. The window list updates live. KDE Connect was evaluated and rejected, and so was forking it, because of the maintenance cost.

## Planned architecture

```
Android PWA ──HTTPS: POST commands + SSE events──▶ .NET 10 minimal API (systemd --user service)
                                              ├─ KWin scripting + D-Bus  (windows, desktops, global shortcuts, MPRIS)
                                              ├─ kscreen-doctor (outputs)
                                              └─ ydotool via uinput (keys)
```

- The backend must run **inside the graphical session** as a `systemd --user` service, because it needs the D-Bus session bus and `WAYLAND_DISPLAY`. It will not work as a system service or over plain SSH.
- Planned layout: `src/PlasmaRemote.Api` (minimal API + SSE endpoint), `src/PlasmaRemote.Plasma` (adapters for KWin, kscreen, MPRIS, ydotool), `src/web` (PWA), `kwin-script/` (persistent KWin script), `deploy/` (the systemd unit and a udev rule for `/dev/uinput`), `docs/findings.md` (Phase 0 output).
- **Windows use two mechanisms.** Events (KWin → backend) come from option B: a persistent KWin script listens for `windowAdded`, `windowRemoved` and `windowActivated` and uses `callDBus` to call a D-Bus service that the backend exposes (Tmds.DBus). Commands (backend → KWin) use option A: load, run and unload a temporary KWin script, which takes about 17 ms. B cannot carry commands, because the backend has no direct way to call into the script.
- **Prefer KWin shortcuts over simulated keys.** For Overview, Present Windows, desktop switching and similar actions, call `qdbus6 org.kde.kglobalaccel /component/kwin invokeShortcut "<Name>"` instead of sending keystrokes through ydotool. This also covers media (`mediacontrol`), volume (`kmix`) and session lock (`ksmserver`), so `playerctl` is not used. ydotool is only for keys.
- Identify monitors by output name (`DP-1`), never by kscreen id: the id changes when monitors are plugged in.
- Planned Phase 1 endpoints: `GET /windows`, `POST /windows/{id}/activate`, `GET /outputs`, `POST /outputs/{name}/rotate/{dir}`, `POST /media/{action}`, `POST /keys` (a key combination as JSON), `POST /shortcuts/{name}` (allowlisted names only), and `GET /events` (SSE).
- Gestures are mapped to actions in a JSON config file and implemented with Pointer Events, without heavy libraries.

## Hard constraints

- **Closed action list:** never accept arbitrary shell commands, or arguments that are passed through to a shell, from the client. Every action maps to a fixed, validated invocation.
- Listen only on the LAN and/or the Tailscale interface. Never expose the service to the internet.
- Pairing works through a QR code that the backend shows, containing the URL and a token. The PWA stores the token and sends it with every request.
- HTTPS is required, because the PWA needs a secure context for its service worker.

## Open decisions ([DECIDIR] in PLAN.md)

1. Frontend: vanilla TS + Vite, or Blazor WASM. Recommended: plain JS with no build step, served from `wwwroot`.
2. HTTPS: `tailscale serve` or `mkcert` with the CA installed on Android. Recommended: `tailscale serve`.
3. Whether to add a fallback touchpad mode.
4. Whether remote access over Tailscale is in the MVP or comes later.
5. The final project name.
