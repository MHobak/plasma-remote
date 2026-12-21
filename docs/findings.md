# Fase 0 — Hallazgos

Equipo de prueba: CachyOS, Plasma/KWin **6.8.4**, sesión **Wayland** (`XDG_SESSION_TYPE=wayland`),
.NET SDK **10.0.402** (`~/.dotnet`). Fecha: 2026-12-19.

## Resumen

| Pieza | Estado | Comando / detalle |
|---|---|---|
| Listar ventanas (opción A) | ✅ | Script KWin temporal, ver abajo |
| Activar ventana (opción A) | ✅ ~17 ms | Script temporal con `workspace.activeWindow = w` |
| Eventos KWin → backend (opción B) | ✅ parcial | `callDBus` sale de KWin (visto con `dbus-monitor`); falta el receptor en .NET |
| Atajos de KWin | ✅ | `invokeShortcut` sobre `kglobalaccel` |
| Multimedia y volumen | ✅ | Atajos de `kglobalaccel`, sin `playerctl` |
| Título y artista (MPRIS) | ✅ | Propiedades D-Bus de `org.mpris.MediaPlayer2.*` |
| Monitores | ✅ | `kscreen-doctor -j` para leer; rotación en ~25–35 ms |
| Teclas (`ydotool`) | ✅ ~25 ms | `ydotool key <código>:1 <código>:0` con el servicio `ydotool` del usuario |

## Ventanas

Cargar, ejecutar y descargar un script KWin por D-Bus:

```sh
id=$(qdbus6 org.kde.KWin /Scripting org.kde.kwin.Scripting.loadScript /ruta/absoluta/script.js nombre)
qdbus6 org.kde.KWin /Scripting/Script$id org.kde.kwin.Script.run
qdbus6 org.kde.KWin /Scripting org.kde.kwin.Scripting.unloadScript nombre
```

- `print()` del script va al journal: `journalctl --user -t kwin_wayland -o cat`.
- La ruta del script tiene que ser absoluta.

Listar (solo ventanas normales):

```js
for (const w of workspace.windowList()) if (w.normalWindow)
  print(w.internalId + " | " + w.output.name + " | " + w.resourceClass + " | " + w.desktopFileName
        + " | " + w.desktops.map(d => d.name) + " | min=" + w.minimized + " | act=" + w.active + " | " + w.caption);
```

Campos confirmados: `internalId` (UUID entre llaves), `caption`, `resourceClass`, `desktopFileName`,
`output.name` (`DP-1`, `HDMI-A-1`), `desktops[]`, `minimized`, `active`. Con dos monitores cada ventana
sale con su monitor correcto.

Activar: `workspace.activeWindow = w`. El ciclo completo cargar → ejecutar → descargar tarda
**16–17 ms** (5 mediciones), así que un script temporal por comando es suficiente.

**Iconos:** `w.icon` no se puede enviar por D-Bus. Hay que resolverlo desde `desktopFileName`
(archivo `.desktop` → clave `Icon=` → tema de iconos). Fuera del MVP.

### Opción B (eventos)

`callDBus(servicio, ruta, interfaz, método, args...)` funciona desde el script:

```js
callDBus("org.plasmaremote.Probe", "/", "org.plasmaremote.Probe", "Ping", "hello-from-kwin");
```

`dbus-monitor --session "destination='org.plasmaremote.Probe'"` recibió la llamada con el argumento.
Falta: un servicio D-Bus en .NET (Tmds.DBus) que la reciba, y el script persistente con
`windowAdded`, `windowRemoved` y `windowActivated`.

Conclusión: **B para los eventos (KWin → backend) y A para los comandos (backend → KWin).**

## Atajos de KWin y Plasma

```sh
qdbus6 org.kde.kglobalaccel /component/<componente> org.kde.kglobalaccel.Component.invokeShortcut "<Nombre>"
# listar nombres:
qdbus6 org.kde.kglobalaccel /component/<componente> org.kde.kglobalaccel.Component.shortcutNames
```

| Componente | Nombres útiles |
|---|---|
| `kwin` | `Overview`, `Expose`, `ExposeAll`, `Show Desktop`, `Walk Through Windows` (+ `(Reverse)`), `Switch to Desktop N`, `Switch One Desktop to the Left/Right` (cambia de escritorio; `Window One Desktop…` mueve la ventana activa) |
| `mediacontrol` | `playpausemedia`, `nextmedia`, `previousmedia`, `stopmedia` |
| `kmix` | `increase_volume`, `decrease_volume`, `*_small` |
| `ksmserver` | `Lock Session` (botón de pánico) |

## MPRIS (título y artista)

```sh
busctl --user list | grep org.mpris.MediaPlayer2
busctl --user get-property <player> /org/mpris/MediaPlayer2 org.mpris.MediaPlayer2.Player PlaybackStatus
busctl --user get-property <player> /org/mpris/MediaPlayer2 org.mpris.MediaPlayer2.Player Metadata
```

`PlaybackStatus` y `Metadata` son **propiedades**: con `qdbus6 ... Player.PlaybackStatus` da `UnknownMethod`.
Hay varios reproductores a la vez (Chromium, KDE Connect, plasma-browser-integration), así que hay que
elegir uno; por ejemplo, el que esté en `Playing`.

## Teclas (ydotool 1.0.4)

```sh
systemctl --user start ydotool      # demonio; socket en /run/user/1000/.ydotool_socket (0600)
ydotool key 58:1 58:0               # pulsar y soltar Caps Lock
ydotool key 29:1 46:1 46:0 29:0     # Ctrl+C: modificador abajo, tecla, tecla arriba, modificador arriba
```

- Prueba: Caps Lock dos veces. El LED (`/sys/class/leds/*::capslock/brightness`) pasó de 0 a 1 y
  volvió a 0. Cada llamada tarda ~25 ms. El dispositivo aparece como `ydotoold virtual device`.
- Los códigos son los de `linux/input-event-codes.h` (posición física, no carácter): Esc 1, Tab 15,
  Enter 28, Ctrl izq. 29, Shift izq. 42, Alt izq. 56, Super izq. 125, flechas 103/108/105/106.
  Para combinaciones no usar `ydotool type`, que depende de la distribución del teclado.
- **Acceso a `/dev/uinput`:** no hace falta el grupo `input` ni una regla udev propia. Las reglas
  `40-kdeconnect-uinput.rules` y `60-steam-input.rules` ya ponen `TAG+="uaccess"`, que le da al usuario
  de la sesión activa una ACL `user:mike:rw-`. Si se desinstalan KDE Connect y Steam, hará falta una
  regla con `uaccess` en `deploy/`.
- El servicio `ydotool` viene instalado pero desactivado. El servicio del backend debería declarar
  `Wants=ydotool.service` y `After=ydotool.service`.

## Monitores

```sh
kscreen-doctor -j   # JSON: outputs[].id, name, enabled, rotation, pos, size
kscreen-doctor output.<nombre>.rotation.<normal|left|right|inverted>
```

Estado actual:

| id | nombre | rotación | posición | tamaño |
|---|---|---|---|---|
| 1 | HDMI-A-1 | 8 (`right`) | 3072,0 | 1440x2560 |
| 2 | DP-1 | 1 (`normal`) | 0,311 | 3840x2160 (escala 1.25) |

- En el JSON, `rotation` usa la enumeración de KScreen: 1 = normal, 2 = left, 4 = inverted, 8 = right.
- El `id` cambió al conectar el segundo monitor (DP-1 pasó de 1 a 2). **Usar el nombre, no el id.**
- Rotación probada: `output.DP-1.rotation.left` (24 ms, `rotation` pasó a 2) y de vuelta a `normal`
  (36 ms, `rotation` 1). La posición de ambos monitores quedó igual que antes.
- No se probó si al girar un monitor el otro se mueve para no solaparse; Plasma no pide confirmación.

## Pendiente

- Script KWin persistente con eventos (opción B): fuera del MVP, la PWA consulta la lista cada 1–2 s.
- [x] Salida de un script temporal: `callDBus` hacia el objeto D-Bus del backend (Tmds.DBus 0.95.2).
  `GET /windows` tarda ~25 ms (la primera llamada ~200 ms, al abrir la conexión D-Bus).
- [x] `Walk Through Windows` por `invokeShortcut` sin Alt pulsado: cambia de ventana y el foco se queda,
  igual que un Alt+Tab rápido (alterna entre las dos ventanas más recientes). En las primeras pruebas el
  foco volvía a Chrome a los ~2 s, pero era actividad del usuario: una activación directa nunca se revirtió.

## Tailscale (1.106.6)

```sh
sudo tailscale up --operator=mike   # o abrir el enlace de `tailscale status` y luego `sudo tailscale set --operator=mike`
tailscale serve --bg 5247           # https://<equipo>.<tailnet>.ts.net → http://127.0.0.1:5247, solo tailnet
tailscale serve --https=443 off     # quitarlo
```

- `tailscale serve` **conserva el `Host`** (`*.ts.net`): un `POST` con el `Origin` real pasa el filtro
  (404 en un atajo inexistente) y uno con `Origin` ajeno da 403. Certificado HTTPS válido.
- El primer acceso tarda unos segundos mientras Tailscale obtiene el certificado.
- `--operator=mike` permite usar `tailscale serve` sin `sudo`.
- `sudo` no funciona desde el `!` de Claude Code (pide huella o contraseña sin terminal): usar Konsole.
- Aviso de salud en este PC: systemd-resolved y NetworkManager mal enlazados, MagicDNS puede no resolver
  nombres **en el PC**. No afecta al teléfono. Para probar desde el PC: `curl --resolve <nombre>:443:<IP tailscale>`.

## Prueba en el teléfono (S25 Ultra, Chrome, por `tailscale serve`)

- Ctrl pegajoso + `t` en el campo "Letra…" abrió **una** pestaña nueva en Chrome del PC: la tecla no
  se repitió con el teclado del teléfono.
- Tocar una ventana la activa en el PC, también si está minimizada.
- Chrome ofreció instalar la app **sin service worker** (solo manifiesto + iconos).
- Servicio `systemd --user` instalado: recibe `WAYLAND_DISPLAY`, `DBUS_SESSION_BUS_ADDRESS` y
  `XDG_RUNTIME_DIR` de Plasma, y todo funciona igual que en desarrollo.
- Los 9 gestos funcionan con dedos reales en el S25 (incluido el de 3 dedos: One UI no lo intercepta).

## Puntero (touchpad)

- `ydotoold` acepta `struct input_event` crudos (24 bytes: timeval a cero, `u16` tipo, `u16` código,
  `s32` valor) en su socket de datagramas `$XDG_RUNTIME_DIR/.ydotool_socket`. Enviarlos directamente
  tarda microsegundos, frente a ~25 ms por proceso `ydotool`.
- KWin aplica la aceleración del ratón al dispositivo virtual: 100 px relativos movieron el puntero 184 px.
- Botones laterales: `BTN_SIDE` (0x113) = atrás, `BTN_EXTRA` (0x114) = adelante; scroll con `REL_WHEEL` (8).
- El WebSocket pasa por `tailscale serve` (handshake 101). Origin ajeno o ausente → 403.
- Leer la posición del puntero para comprobarlo: script KWin con `print(workspace.cursorPos.x + "," + workspace.cursorPos.y)`.
- Touchpad probado en el S25: movimiento, clics, scroll y botones Atrás / Adelante funcionan con `SPEED = 2`.
- Air mouse, primera prueba (S25 en vertical): con el mapeo de la especificación (alpha = Z, beta = X,
  gamma = Y) girar a la izquierda bajaba el puntero e inclinar hacia arriba lo llevaba a la izquierda.
  Chrome en Android entrega `rotationRate` como alpha/beta/gamma = ejes x/y/z del teléfono (la lectura
  antigua de MDN). Inclinar hacia arriba = +alpha; girar a la izquierda = -beta. Segunda prueba: el eje horizontal salía
  invertido, lo que indica que `accelerationIncludingGravity` apunta hacia abajo en el S25 (y ≈ -9,8 en vertical).
- Tercera prueba: el air mouse funciona bien en las cuatro direcciones con el S25 en vertical.
- Uso con una mano (S25): pestañas abajo y barra de teclas plegable (botón ⌨) probadas; funcionan bien,
  incluido el campo "Letra…" con el teclado del teléfono abierto.

## Acciones de ventana

- En un script de KWin: `w.minimized = true`, `w.setMaximize(true, true)` / `w.setMaximize(false, false)`,
  `workspace.sendClientToScreen(w, output)` con `output` de `workspace.screens` (cada uno con `.name`).
  `w.maximizeMode === 3` es "maximizada en los dos ejes".
- Probado con una ventana de Konsole propia por `POST /windows/{id}/...`: maximizar, tamaño normal,
  minimizar, restaurar, mover a HDMI-A-1 y volver a DP-1 dieron 204 y el estado cambió; monitor
  desconocido e id inexistente dieron 404.
- Opciones de ventana probadas en el S25 (botón ⋯ y panel desde abajo): funcionan bien, incluida la
  pulsación larga (abre el panel sin activar la ventana) y mover una ventana maximizada a otro monitor.

## Escribir texto

- Distribución del PC: `us`, variante `alt-intl` (`~/.config/kxkbrc`). En ella `'` `"` `` ` `` `~` y `^` son
  teclas muertas: esos signos salen con AltGr (AltGr+' = ', AltGr+Shift+' = ", AltGr+` = `, AltGr+Shift+` = ~,
  AltGr+6 = ^). Acentos: `'` + vocal; ñ: Shift+`` ` `` + n; ü: Shift+' + u. ¿ y ¡ no tienen tecla.
- Descartado el portapapeles + Ctrl+V: Klipper guardaría en su historial todo lo escrito (contraseñas
  incluidas) y en Konsole pegar es Ctrl+Shift+V.
- Enviadas todas de golpe al socket de ydotoold, las letras compuestas (á, ñ, ü) llegaron **antes** que el
  resto. Con 10 ms entre caracteres llegan en orden: 88 caracteres con todos los casos difíciles, escritos en
  una ventana de Konsole propia, llegaron idénticos en 0,93 s.
- Campo "Escribir texto…" probado en el S25: funciona, también en Chrome (acentos y ñ incluidos).
- Arrastre con el touchpad (mantener quieto 0,4 s) y botón de bloqueo 🔒 probados en el S25: funcionan.
  Chrome en Android no cancela la pulsación larga sobre el touchpad.
- La barra de teclas recuerda si quedó abierta al cerrar y reabrir la app en el S25.

## Lo que suena (MPRIS)

- Reproductores en el bus de sesión: `org.mpris.MediaPlayer2.*`. Aparecen los de KDE Connect (lo que suena en el
  teléfono: se descartan), `chromium.instanceN` (título crudo de la página, sin artista) y
  `plasma-browser-integration` (la misma pestaña con título y canal limpios). Con el mismo estado se prefiere
  la integración, como el widget de Plasma. `playerctl` no está instalado; no hace falta.
- Tmds.DBus 0.95: un método `GetAsync(string)` en una interfaz `[DBusInterface("org.mpris.MediaPlayer2.Player")]`
  se convierte en `Properties.Get` sobre esa interfaz. Declarar la interfaz `org.freedesktop.DBus.Properties`
  con `GetAsync(string, string)` falla al crear el proxy.
- `GET /media` responde en ~4 ms. Probado: una pestaña de YouTube en pausa sale con título, canal y "En pausa".
- Probado en el S25: la pestaña Media muestra lo que suena en la PC y se actualiza al cambiar de canción.

## Iconos de las aplicaciones

- KWin da `w.desktopFileName` (`google-chrome`, `Alacritty`, `com.microsoft.VSCode`): el nombre del archivo
  `.desktop`, cuyo `Icon=` da el nombre del icono (`vscode` para VS Code).
- Tema: `kreadconfig6 --file kdeglobals --group Icons --key Theme` = `candy-icons` (en `~/.local/share/icons`),
  que hereda `breeze-dark,Adwaita,hicolor`. Las carpetas cambian entre temas (`apps/scalable`, `apps/48`,
  `48x48/apps`): el índice toma cualquier ruta con `/apps/` y prefiere SVG, luego el PNG más grande.
- El índice se construye en la primera petición (0,24 s); después cada icono sale en ~1 ms. Chrome, Alacritty,
  VS Code, Dolphin y Brave salen de candy-icons, como en el escritorio.
- Iconos probados en el S25: se ven en la lista de ventanas.
