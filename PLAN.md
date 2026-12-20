# Plasma Remote — Plan inicial

> Contexto para Claude Code: este archivo resume las decisiones tomadas antes de crear el repo.
> Léelo completo antes de proponer código. Empieza por la **Fase 0** (validación) y no avances
> a implementar sin confirmar con el usuario los puntos marcados como **[DECIDIR]**.

## 1. Problema

Controlar un PC con Linux + KDE Plasma (Wayland, 2 o más monitores) desde un teléfono Android
sin usar el táctil como touchpad. KDE Connect funciona, pero se queda corto:

- Hay que arrastrar el puntero por todos los monitores para llegar a una ventana.
- Los comandos ("Run commands") son una lista estática, sin estado ni gestos.
- El teclado remoto es incómodo para teclas especiales y combinaciones.

## 2. Objetivos (MVP)

1. **Ventanas con un toque:** ver las ventanas abiertas agrupadas por monitor y activar cualquiera con un toque.
2. **Monitores:** rotar (normal / izquierda / derecha / invertido) cada salida; opcionalmente activar o desactivar.
3. **Multimedia:** play/pausa, siguiente, anterior y volumen del reproductor activo (MPRIS).
4. **Teclas especiales:** flechas, Esc, Tab, Enter, Ctrl/Alt/Super/Shift como modificadores "pegajosos" y combinaciones.
5. **Gestos:** gestos táctiles mapeados a acciones (ver sección 6).
6. **Estado en vivo:** la lista de ventanas se actualiza sola cuando se abren, cierran o enfocan ventanas.

Fuera del MVP: ver miniaturas o el contenido de pantalla, control fuera de la red local, iOS.

## 3. Arquitectura

```
[Android: PWA instalada]  ──HTTPS: POST (comandos) + SSE (eventos)──▶  [PC: servicio .NET (systemd --user)]
                                                               │
                                ┌──────────────────────────────┼──────────────────────────────┐
                                ▼                              ▼                              ▼
                      KWin (scripting + D-Bus)        kscreen-doctor                   ydotool (uinput)
                      ventanas, escritorios,          monitores                        teclas
                      atajos globales (incl. multimedia,
                      volumen y bloqueo), MPRIS
```

- **Backend:** ASP.NET Core minimal API en .NET 10 (LTS), corriendo como servicio `systemd --user`
  dentro de la sesión gráfica (necesita el bus de sesión de D-Bus y `WAYLAND_DISPLAY`).
  D-Bus desde .NET con Tmds.DBus (recibir `callDBus` de KWin y leer MPRIS).
- **Tiempo real:** Server-Sent Events (`GET /events`). Los eventos solo van del PC al teléfono,
  así que no hace falta SignalR ni WebSocket, ni una librería en el cliente.
- **Frontend:** PWA instalable en Android. **[DECIDIR]** vanilla TS + Vite, o Blazor WASM.
  **Recomendado:** JavaScript sin paso de compilación, servido desde `wwwroot` (Blazor WASM descarga
  varios MB al arrancar). Prioridad: carga rápida, botones grandes, cero navegación.
- **Sin app nativa ni fork de KDE Connect:** se evaluó y se descartó por costo de mantenimiento
  (habría que modificar el plugin C++ de escritorio y la app Kotlin, y mantener el fork).

## 4. Integraciones con Plasma (todas en Wayland)

| Función | Herramienta | Notas |
|---|---|---|
| Listar y activar ventanas | KWin scripting (`workspace.windowList()`, `workspace.activeWindow = w`) | Ver opciones A/B abajo |
| Atajos de KWin sin simular teclas | `qdbus6 org.kde.kglobalaccel /component/kwin invokeShortcut "<Nombre>"` | Overview, Present Windows, cambiar de escritorio, etc. Más fiable que simular teclas |
| Escritorios virtuales | D-Bus `org.kde.KWin /VirtualDesktopManager` | |
| Rotar y configurar monitores | `kscreen-doctor output.<nombre>.rotation.<normal\|left\|right\|inverted>`; listar con `kscreen-doctor -j` | Usar el nombre (`DP-1`), no el id: el id cambia al conectar monitores |
| Multimedia y volumen | `invokeShortcut` en los componentes `mediacontrol` (`playpausemedia`, `nextmedia`, `previousmedia`) y `kmix` (`increase_volume`, `decrease_volume`) | Sin `playerctl` |
| Título y artista | Propiedades MPRIS por D-Bus (`PlaybackStatus`, `Metadata`) | Hay varios reproductores a la vez: elegir el que esté en `Playing` |
| Teclas y combinaciones | `ydotool` + `ydotoold` | Acceso a `/dev/uinput` por `uaccess` (ya lo dan las reglas de KDE Connect y Steam); usar códigos de tecla, no `ydotool type` |
| Fallback de teclas | Portal `org.freedesktop.portal.RemoteDesktop` | Pide permiso al usuario; evaluar si se puede dejar persistente |

### Ventanas: combinar A y B (validado en la Fase 0, ver `docs/findings.md`)

- **A. Bajo demanda (como `kdotool`):** el backend carga un script KWin temporal por D-Bus,
  lo ejecuta y lo borra. Se usa para los **comandos** (activar, minimizar, cerrar…):
  el ciclo completo tarda ~17 ms.
- **B. Script KWin persistente:** escucha `windowAdded`, `windowRemoved` y `windowActivated`
  y llama con `callDBus` a un servicio D-Bus que expone el backend. Se usa para los **eventos**.
  B no sirve para los comandos: el backend no tiene forma directa de llamar al script.
- Atajo posible: empezar solo con A, consultando la lista cada 1–2 s mientras la PWA está abierta,
  y agregar B si la demora molesta.

Datos por ventana: `internalId`, `caption`, `resourceClass`, `desktopFileName`, `output.name` (monitor),
escritorio virtual, minimizada sí/no, activa sí/no. El icono (`w.icon`) no se puede enviar por D-Bus:
habría que resolverlo desde `desktopFileName` (`.desktop` → `Icon=` → tema de iconos). Fuera del MVP.

## 5. UI de la PWA (borrador)

- **Pestaña Ventanas (principal):** una columna o sección por monitor (nombre + orientación).
  Cada ventana es un botón grande con título y la inicial de la app (iconos reales después del MVP). Un toque la activa; mantener presionado
  abre acciones (minimizar, maximizar, cerrar, mover a otro monitor).
- **Barra fija inferior:** Esc, Tab, flechas, Enter y modificadores Ctrl/Alt/Super/Shift "pegajosos"
  (tocas Ctrl y luego C = Ctrl+C).
- **Pestaña Monitores:** cada salida con botones de rotación y encendido/apagado.
- **Pestaña Media:** controles del reproductor activo, con título y artista.
- **Zona de gestos:** un área táctil (o toda la pantalla en un modo específico).
- **[DECIDIR]** si se agrega un modo "touchpad" de respaldo para casos raros.

## 6. Gestos (configurables desde un archivo JSON)

| Gesto | Acción por defecto |
|---|---|
| Deslizar 1 dedo izquierda/derecha | Ventana anterior/siguiente (Alt+Tab) |
| Deslizar 2 dedos izquierda/derecha | Escritorio virtual anterior/siguiente |
| Deslizar 2 dedos arriba/abajo | Volumen arriba/abajo |
| Deslizar 3 dedos arriba | Overview de KWin |
| Pellizcar | Mostrar escritorio |
| Doble toque | Play/pausa |

Implementar con Pointer Events, sin librerías pesadas. La zona de gestos necesita
`touch-action: none` para que el pellizco no haga zoom. Algunos fabricantes (Xiaomi, OnePlus) usan
el deslizamiento con 3 dedos para capturas: debe poder reasignarse.

## 7. Seguridad y red

- Escuchar solo en la LAN y/o en la interfaz de Tailscale. Nunca exponer a internet.
- Emparejamiento: el backend muestra un QR con URL + token; la PWA guarda el token.
- Lista cerrada de acciones: **nunca** aceptar comandos de shell arbitrarios desde el cliente.
- **HTTPS es obligatorio para que la PWA se instale** (los service workers exigen contexto seguro).
  **[DECIDIR]** `tailscale serve` (certificado válido automático) o `mkcert` con la CA instalada en Android.
  **Recomendado:** `tailscale serve`, que además resuelve el acceso fuera de casa (pregunta 4).

## 8. Fases

**Fase 0 — Validación (antes de escribir la app)** — en curso, ver `docs/findings.md`
- [x] Plasma 6.8.4 en Wayland.
- [x] Listar y activar ventanas con scripts KWin temporales (~17 ms), con el monitor de cada ventana.
- [x] `callDBus` desde KWin hacia un servicio D-Bus.
- [x] `invokeShortcut` para KWin, multimedia, volumen y bloqueo; MPRIS por D-Bus.
- [x] `kscreen-doctor -j` con dos monitores.
- [x] Rotar un monitor con `kscreen-doctor` (~30 ms).
- [x] `ydotool key` (~25 ms; acceso a `/dev/uinput` por `uaccess`, sin grupo `input`).
- [ ] Receptor D-Bus en .NET + script KWin persistente con eventos.

**Fase 1 — Backend MVP**
- Minimal API + servicio systemd de usuario.
- Endpoints: `GET /windows`, `POST /windows/{id}/activate`, `GET /outputs`,
  `POST /outputs/{name}/rotate/{dir}`, `POST /media/{action}`, `POST /keys` (combinación como JSON),
  `POST /shortcuts/{name}` (solo nombres de una lista cerrada).
- `GET /events` (SSE) para eventos de ventanas.

**Fase 2 — PWA MVP**
- Pestaña Ventanas + barra de teclas + Media + Monitores. Instalable con HTTPS.

**Fase 3 — Gestos y pulido**
- Gestos configurables, modificadores pegajosos, vibración háptica al tocar, tema oscuro.

**Fase 4 — Extras (opcional)**
- Perfiles por contexto (trabajo, juego, presentación), macros, botón de pánico (bloquear sesión con el atajo `ksmserver` / `Lock Session`).

## 9. Estructura sugerida del repo

```
plasma-remote/
├── PLAN.md
├── CLAUDE.md            # convenciones para Claude Code (generar en la Fase 0)
├── docs/findings.md
├── src/
│   ├── PlasmaRemote.Api/        # .NET minimal API + SSE
│   ├── PlasmaRemote.Plasma/     # adaptadores: KWin, kscreen, MPRIS, ydotool
│   └── web/                     # PWA
├── kwin-script/                 # script KWin persistente (opción B)
├── deploy/
│   ├── plasma-remote.service    # systemd --user
│   └── 60-uinput.rules          # udev con uaccess, solo si falta (ver findings)
└── tests/
```

## 10. Preguntas abiertas [DECIDIR]

1. Frontend: vanilla TS + Vite o Blazor WASM.
2. HTTPS: Tailscale o mkcert.
3. ¿Modo touchpad de respaldo sí o no?
4. ¿Acceso fuera de casa (solo por Tailscale) desde el MVP o después?
5. Nombre final del proyecto.
