# Plasma Remote — Plan

> Contexto para Claude Code: este archivo resume las decisiones tomadas. Léelo completo antes de
> proponer código, junto con `docs/findings.md` (comandos exactos validados en la Fase 0).
> No implementes nada que dependa de un punto marcado **[DECIDIR]** sin confirmarlo con el usuario.

## 1. Problema

Controlar un PC con Linux + KDE Plasma (Wayland, 2 o más monitores) desde un teléfono Android
sin usar el táctil como touchpad. KDE Connect funciona, pero se queda corto:

- Hay que arrastrar el puntero por todos los monitores para llegar a una ventana.
- Los comandos ("Run commands") son una lista estática, sin estado ni gestos.
- El teclado remoto es incómodo para teclas especiales y combinaciones.

## 2. Objetivos (MVP)

1. **Ventanas con un toque:** ver las ventanas abiertas agrupadas por monitor y activar cualquiera con un toque.
2. **Monitores:** rotar (normal / izquierda / derecha / invertido) cada salida.
3. **Multimedia:** play/pausa, siguiente, anterior y volumen.
4. **Teclas especiales:** flechas, Esc, Tab, Enter, Ctrl/Alt/Super/Shift como modificadores "pegajosos" y combinaciones.
5. **Gestos:** gestos táctiles mapeados a acciones (ver sección 6).
6. **Estado en vivo:** la lista de ventanas se actualiza sola (consulta cada 1–2 s mientras la PWA está visible).

Fuera del MVP: miniaturas o contenido de pantalla, iOS, encender o
apagar monitores, cerrar ventanas desde el teléfono,
gestos configurables, eventos en vivo por script KWin persistente (opción B).

## 3. Arquitectura

```
[Android: PWA instalada] ──HTTPS (tailscale serve)──▶ [PC: servicio .NET en localhost (systemd --user)]
                                                          │
                              ┌───────────────────────────┼───────────────────────────┐
                              ▼                           ▼                           ▼
                    KWin por D-Bus (qdbus6)        kscreen-doctor              ydotool (uinput)
                    ventanas (scripts temporales),  monitores                   teclas
                    atajos globales (incl. multimedia,
                    volumen y bloqueo)
```

- **Backend:** un solo proyecto ASP.NET Core minimal API en .NET 10 (LTS), corriendo como servicio
  `systemd --user` dentro de la sesión gráfica (necesita el bus de sesión de D-Bus y `WAYLAND_DISPLAY`).
  Todo se hace llamando a `qdbus6`, `kscreen-doctor` y `ydotool` con argumentos fijos;
  Tmds.DBus solo para recibir la salida de los scripts KWin (ver sección 4).
- **Estado en vivo:** la PWA consulta `GET /windows` cada 1–2 s mientras está visible. Sin SSE ni WebSocket.
- **Frontend:** PWA instalable en Android, archivos estáticos servidos por el mismo backend (`wwwroot`).
  **Decidido:** JavaScript sin paso de compilación (`index.html` + `app.js`). Prioridad: carga rápida,
  botones grandes, cero navegación.
- **Sin app nativa ni fork de KDE Connect:** se evaluó y se descartó por costo de mantenimiento
  (habría que modificar el plugin C++ de escritorio y la app Kotlin, y mantener el fork).

## 4. Integraciones con Plasma (todas en Wayland)

| Función | Herramienta | Notas |
|---|---|---|
| Listar y activar ventanas | Script KWin temporal (`workspace.windowList()`, `workspace.activeWindow = w`) cargado por D-Bus | ~17 ms por ciclo cargar → ejecutar → descargar |
| Atajos de KWin sin simular teclas | `qdbus6 org.kde.kglobalaccel /component/kwin invokeShortcut "<Nombre>"` | Overview, Present Windows, cambiar de escritorio, etc. |
| Multimedia y volumen | `invokeShortcut` en `mediacontrol` (`playpausemedia`, `nextmedia`, `previousmedia`) y `kmix` (`increase_volume`, `decrease_volume`) | Sin `playerctl` |
| Rotar monitores | `kscreen-doctor output.<nombre>.rotation.<normal\|left\|right\|inverted>`; listar con `kscreen-doctor -j` | Usar el nombre (`DP-1`), no el id: el id cambia al conectar monitores |
| Teclas y combinaciones | `ydotool key` + servicio `ydotool` del usuario | Acceso a `/dev/uinput` por `uaccess` (ya lo dan las reglas de KDE Connect y Steam); usar códigos de tecla, no `ydotool type` |
| Fallback de teclas | Portal `org.freedesktop.portal.RemoteDesktop` | Solo si `ydotool` deja de funcionar |

Datos por ventana: `internalId`, `caption`, `resourceClass`, `output.name` (monitor), escritorio virtual,
minimizada sí/no, activa sí/no. El script temporal devuelve su resultado con `callDBus` a un objeto D-Bus
del backend (`org.plasmaremote.Backend`). Leer el journal se descartó: escribiría la lista de ventanas
en el log del sistema cada 1–2 s.

## 5. UI de la PWA (borrador)

- **Pestaña Ventanas (principal):** una sección por monitor (nombre + orientación).
  Cada ventana es un botón grande con título y el icono de la app (del tema de iconos del escritorio; la
  inicial si no se encuentra). Un toque la activa.
  El botón ⋯ (o mantener pulsada la ventana) abre un panel desde abajo: minimizar o restaurar,
  maximizar o tamaño normal, y mover a cada otro monitor. Cerrar queda fuera a propósito.
- **Pestañas abajo** (zona del pulgar) y **barra de teclas plegable** con el botón ⌨ (recuerda si quedó abierta): Esc, Tab, flechas, Enter y modificadores Ctrl/Alt/Super/Shift "pegajosos"
  (tocas Ctrl y luego C = Ctrl+C). Arriba, un campo "Escribir texto…" + Enviar manda texto completo
  (autocorrector y dictado del teléfono) como teclas: letras, números, signos, acentos, ñ y ü; ¿ ¡ y emojis no.
- **Pestaña Monitores:** cada salida con botones de rotación y un "volver a normal" siempre visible.
- **Pestaña Media:** título, artista y estado de lo que suena (MPRIS por D-Bus, consultado cada 1,5 s
  mientras la pestaña está visible), play/pausa, anterior, siguiente y volumen.
- **Zona de gestos:** un área táctil.
- **Pestaña Ratón:** touchpad (1 dedo mueve, toque = clic, mantener quieto 0,4 s = arrastrar con el botón
  izquierdo pulsado, 2 dedos = scroll, toque con 2 dedos = clic derecho)
  y botones Atrás / Adelante (botones laterales del ratón). Usa un WebSocket (`/pointer`): un `POST` por
  movimiento sería lento. El backend escribe los eventos directamente en el socket de `ydotoold`, y si la
  conexión se corta a mitad de un arrastre suelta el botón.
- **Botón de pánico 🔒** a la izquierda de las pestañas, siempre visible: bloquea la sesión (`ksmserver` /
  `Lock Session`).

## 6. Gestos (valores fijos en el código; archivo de configuración después del MVP)

| Gesto | Acción |
|---|---|
| Deslizar 1 dedo izquierda/derecha | Ventana anterior/siguiente (`Walk Through Windows`) |
| Deslizar 2 dedos izquierda/derecha | Escritorio virtual anterior/siguiente (`Switch One Desktop to the Left/Right`) |
| Deslizar 2 dedos arriba/abajo | Volumen arriba/abajo |
| Deslizar 3 dedos arriba | Overview de KWin |
| Pellizcar | Mostrar escritorio |
| Doble toque | Play/pausa |

Implementar con Pointer Events, sin librerías. La zona de gestos necesita `touch-action: none` para que
el pellizco no haga zoom. Algunos fabricantes (Xiaomi, OnePlus) usan el deslizamiento con 3 dedos para
capturas: si choca, cambiar ese gesto en el código.

## 7. Seguridad y red

- El backend escucha solo en `localhost`. `tailscale serve` lo publica en la red de Tailscale con un
  certificado HTTPS válido. Nunca exponer a internet (no usar `tailscale funnel`).
- La red de Tailscale hace de autenticación: solo entran tus dispositivos. **Si se comparte la red de
  Tailscale con otras personas, hace falta agregar un token.** Sin QR ni `mkcert` en el MVP.
- Como no hay token, cualquier página web abierta en el navegador del PC podría hacer `POST` a
  `localhost`. Por eso el backend rechaza:
  - toda petición cuyo `Host` no sea `localhost` ni el nombre `*.ts.net` del equipo (evita DNS rebinding);
  - todo `POST` cuyo `Origin` no sea el de la propia PWA (evita CSRF).
- Lista cerrada de acciones: **nunca** aceptar comandos de shell arbitrarios desde el cliente.
  Los nombres de atajos, monitores, direcciones y códigos de tecla se validan contra listas fijas.
- El id de ventana se escribe dentro del texto del script KWin temporal: debe pasar `Guid.TryParse`
  antes, o cualquier texto se ejecutaría como JavaScript dentro de KWin.
- El acceso fuera de casa viene incluido por usar Tailscale.

## 8. Fases

**Fase 0 — Validación** — terminada, ver `docs/findings.md`.

**Fase 1 — Backend MVP** — hecha (`src/PlasmaRemote/Program.cs`, `deploy/plasma-remote.service`)
- Minimal API + servicio systemd de usuario (`Wants=ydotool.service`).
- Endpoints: `GET /windows`, `POST /windows/{id}/activate`, `GET /outputs`,
  `POST /outputs/{name}/rotate/{dir}`, `POST /keys` (combinación como JSON),
  `POST /shortcuts/{name}` (lista cerrada; incluye multimedia y volumen).

**Fase 2 — PWA MVP** — hecha y probada en el teléfono (`src/PlasmaRemote/wwwroot`), instalada como app y como servicio `systemd --user`
- Pestaña Ventanas + barra de teclas + Media + Monitores. Instalable con HTTPS (`tailscale serve`).

**Fase 3 — Gestos y pulido** — hecha y probada en el teléfono (pestaña Gestos, `wwwroot/gestures.js`)
- Gestos, vibración háptica al tocar, tema oscuro (sale de los colores del sistema).

**Fase 4 — Extras (opcional)**
- Lo que quedó fuera del MVP (sección 2), perfiles por contexto, macros.

## 9. Estructura del repo

```
plasma-remote/
├── PLAN.md
├── CLAUDE.md
├── docs/findings.md
├── src/PlasmaRemote/            # minimal API (.NET 10) + wwwroot con la PWA
└── deploy/
    └── plasma-remote.service    # systemd --user
```

## 10. Preguntas abiertas [DECIDIR]

1. Nombre final del proyecto.

Decidido: HTTPS y acceso fuera de casa con `tailscale serve`; frontend en JavaScript sin compilación; touchpad sí; air mouse sí (botón "Mantener para apuntar", calibrado en el S25 en vertical).
