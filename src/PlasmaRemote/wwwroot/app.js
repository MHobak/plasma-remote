const $ = (s) => document.querySelector(s);
const statusLine = $('#status');
const rotationNames = { 1: 'normal', 2: 'left', 4: 'inverted', 8: 'right' };
const rotationLabels = { normal: 'Normal', left: 'Izquierda', right: 'Derecha', inverted: 'Invertido' };
let outputs = [];

async function api(method, path, body) {
  const res = await fetch(path, {
    method,
    headers: body ? { 'Content-Type': 'application/json' } : {},
    body: body && JSON.stringify(body),
  });
  if (!res.ok) throw new Error(`${method} ${path}: ${res.status}`);
  if (Date.now() > errorUntil) statusLine.textContent = '';
  return res.status === 204 ? null : res.json();
}

// Keep each message up for a while: the next successful poll would otherwise wipe it within 1.5 s.
let errorUntil = 0;
function showError(text) {
  statusLine.textContent = text;
  errorUntil = Date.now() + 5000;
}
const report = (e) => showError(`Error: ${e.message}`);
const post = (path, body) => api('POST', path, body).catch(report);

function el(tag, props = {}, ...children) {
  const node = Object.assign(document.createElement(tag), props);
  node.append(...children);
  return node;
}

// --- Windows (polled while the tab is visible) ---
let lastWindows = '';
let polling = false;

async function refreshWindows() {
  if (polling) return;
  polling = true;
  try {
    const windows = await api('GET', '/windows');
    const json = JSON.stringify(windows);
    if (json !== lastWindows) renderWindows(windows); // re-rendering every poll would eat taps mid-press
    lastWindows = json;
  } catch (e) {
    report(e);
  } finally {
    polling = false;
  }
}

function renderWindows(windows) {
  const panel = $('#tab-windows');
  const groups = Map.groupBy(windows, (w) => w.output);
  panel.replaceChildren(...[...groups.keys()].sort().flatMap((name) => {
    const rotation = rotationNames[outputs.find((o) => o.name === name)?.rotation];
    return [
      el('h2', { textContent: rotation ? `${name} · ${rotationLabels[rotation]}` : name }),
      ...groups.get(name).map((w) => {
        // Captions come from other apps: textContent only, never innerHTML.
        const initial = el('span', { className: 'initial', textContent: (w.app.split('.').pop()[0] ?? '?').toUpperCase(), ariaHidden: 'true' });
        const icon = el('img', { className: 'initial', alt: '', src: `/icons/${encodeURIComponent(w.desktopFile || w.app)}` });
        icon.onerror = () => icon.replaceWith(initial); // no icon found: the app's initial, as before
        const button = el('button', { className: w.active ? 'window active' : 'window' },
          icon,
          el('span', { className: 'caption', textContent: [w.caption, w.minimized && 'minimizada', w.maximized && 'maximizada'].filter(Boolean).join(' · ') }));
        button.onclick = () => windowAction(w, 'activate');
        button.oncontextmenu = (e) => { e.preventDefault(); openWindowMenu(w); }; // long press: same menu as ⋯
        const more = el('button', { className: 'more', textContent: '⋯', ariaLabel: `Opciones de ${w.caption}` });
        more.onclick = () => openWindowMenu(w);
        return el('div', { className: 'row' }, button, more);
      }),
    ];
  }));
}

const windowAction = (w, action) => post(`/windows/${encodeURIComponent(w.id)}/${action}`).then(refreshWindows);

function openWindowMenu(w) {
  const menu = $('#window-menu');
  const item = (label, action) => {
    const button = el('button', { textContent: label });
    button.onclick = () => { menu.close(); windowAction(w, action); };
    return button;
  };
  const names = outputs.filter((o) => o.enabled).map((o) => o.name); // connected but switched off: KWin can't use it
  $('#menu-title').textContent = w.caption;
  $('#menu-actions').replaceChildren(
    w.minimized ? item('Restaurar', 'activate') : item('Minimizar', 'minimize'),
    w.maximized ? item('Tamaño normal', 'restore') : item('Maximizar', 'maximize'),
    ...names.filter((n) => n !== w.output).map((n) => item(`Mover a ${n}`, `move/${encodeURIComponent(n)}`)),
    el('button', { textContent: 'Cancelar', onclick: () => menu.close() }),
  );
  menu.showModal();
}

// --- Outputs ---
async function refreshOutputs() {
  try {
    outputs = (await api('GET', '/outputs')).outputs.filter((o) => o.connected);
  } catch (e) {
    return report(e);
  }
  $('#tab-outputs').replaceChildren(...outputs.flatMap((o) => [
    el('h2', { textContent: o.name }),
    el('div', { className: 'grid' }, ...Object.entries(rotationLabels).map(([dir, label]) => {
      const button = el('button', { textContent: label });
      button.setAttribute('aria-pressed', rotationNames[o.rotation] === dir);
      button.onclick = () => post(`/outputs/${encodeURIComponent(o.name)}/rotate/${dir}`).then(refreshOutputs);
      return button;
    })),
  ]));
  lastWindows = ''; // headings show the rotation, so redraw them
}

// --- Media: what is playing (titles come from other apps: textContent only) ---
async function refreshMedia() {
  try {
    const now = await api('GET', '/media'); // null (204) when nothing has a title
    $('#np-title').textContent = now?.title ?? 'Nada sonando';
    $('#np-artist').textContent = now?.artist ?? '';
    $('#np-state').textContent = now ? (now.playing ? 'Sonando' : 'En pausa') : '';
  } catch (e) {
    report(e);
  }
}

// --- Tabs ---
for (const tab of document.querySelectorAll('[role="tab"]')) {
  tab.onclick = () => {
    for (const t of document.querySelectorAll('[role="tab"]')) {
      t.setAttribute('aria-selected', t === tab);
      document.getElementById(t.getAttribute('aria-controls')).hidden = t !== tab;
    }
    if (tab.id === 't-outputs') refreshOutputs();
    if (tab.id === 't-windows') refreshWindows();
    if (tab.id === 't-media') refreshMedia();
  };
}

// Key bar folds away so the pad and the gesture zone can use the bottom of the screen.
function showKeys(open) {
  $('#keys').hidden = !open;
  $('#t-keys').setAttribute('aria-pressed', open);
  localStorage.setItem('keys-open', open); // reopen the app the way it was left
}
$('#t-keys').onclick = () => showKeys($('#keys').hidden);
showKeys(localStorage.getItem('keys-open') === 'true');

// --- Media and other shortcuts ---
document.addEventListener('click', (e) => {
  const button = e.target.closest('[data-shortcut]');
  if (!button) return;
  post(`/shortcuts/${button.dataset.shortcut}`);
  if (button.closest('#tab-media')) setTimeout(refreshMedia, 400); // the player takes a moment to switch tracks
});

// --- Keys: sticky modifiers apply to the next key, then release ---
const mods = new Set();

function sendKey(key, extra = []) {
  post('/keys', [...new Set([...mods, ...extra, key])]);
  mods.clear();
  for (const b of document.querySelectorAll('[data-mod]')) b.setAttribute('aria-pressed', 'false');
}

for (const b of document.querySelectorAll('[data-mod]')) {
  b.onclick = () => {
    const on = !mods.has(b.dataset.mod);
    on ? mods.add(b.dataset.mod) : mods.delete(b.dataset.mod);
    b.setAttribute('aria-pressed', on);
  };
}
for (const b of document.querySelectorAll('[data-key]')) b.onclick = () => sendKey(b.dataset.key);

// Phone keyboards don't send usable keydown events, so read what lands in the field and clear it.
// Whole text from the phone keyboard (autocorrect and dictation work here, unlike the one-letter field).
let sending = false; // a second send while typing would interleave both texts letter by letter
$('#text-form').onsubmit = async (e) => {
  e.preventDefault();
  const field = $('#text');
  if (!field.value || sending) return;
  sending = true;
  const res = await fetch('/type', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(field.value) })
    .catch(() => null);
  sending = false;
  if (res?.ok) field.value = '';
  else if (res?.status === 400) {
    const { unsupported } = await res.json();
    showError(unsupported ? `Sin tecla para: ${unsupported}` : 'Texto demasiado largo (máximo 1000)');
  } else showError(`Error al escribir${res ? `: ${res.status}` : ''}`);
};

const typeField = $('#type');
typeField.addEventListener('input', () => {
  const ch = typeField.value.slice(-1);
  typeField.value = '';
  const lower = ch.toLowerCase();
  if (ch === ' ') sendKey('space');
  else if (/^[a-z0-9]$/.test(lower)) sendKey(lower, ch !== lower ? ['shift'] : []);
  else if (ch) showError(`Tecla no disponible: ${ch}`);
});

// --- Gestures (classify() and the gesture table live in gestures.js) ---
const zone = $('#gesture-zone');
const gestureLabel = $('#gesture-label');
const touches = new Map(); // pointerId -> {x0, y0, x, y, up}
let lastTap = 0;

zone.addEventListener('pointerdown', (e) => {
  touches.set(e.pointerId, { x0: e.clientX, y0: e.clientY, x: e.clientX, y: e.clientY, up: false });
});
zone.addEventListener('pointermove', (e) => {
  const t = touches.get(e.pointerId);
  if (t) Object.assign(t, { x: e.clientX, y: e.clientY });
});
zone.addEventListener('pointercancel', () => touches.clear());
zone.addEventListener('pointerup', (e) => {
  const t = touches.get(e.pointerId);
  if (!t) return;
  t.up = true;
  if (![...touches.values()].every((t) => t.up)) return; // wait for the last finger
  let name = classify([...touches.values()]);
  touches.clear();
  if (name === 'tap') {
    const now = performance.now();
    name = now - lastTap < 350 ? 'double-tap' : null;
    lastTap = name ? 0 : now;
  }
  const gesture = gestures[name];
  if (!gesture) return;
  navigator.vibrate?.(15);
  gestureLabel.textContent = gesture[1];
  post(`/shortcuts/${gesture[0]}`);
});

// The legend doubles as buttons, so every gesture action also works without gestures.
$('#gesture-legend').replaceChildren(...Object.values(gestures).map(([shortcut, action, how]) => {
  const button = el('button', { textContent: `${how}\n${action}` });
  button.dataset.shortcut = shortcut;
  return button;
}));

// Short buzz on every button press.
document.addEventListener('pointerdown', (e) => {
  if (e.target.closest('button')) navigator.vibrate?.(10);
});

// --- Mouse: touchpad and side buttons over one WebSocket (a POST per movement would lag) ---
const SPEED = 2; // phone px -> desktop px, before KWin's own pointer acceleration
const SCROLL_STEP = 30; // finger px per wheel notch
let socket;

function mouse(message) {
  if (socket?.readyState === WebSocket.OPEN) return message && socket.send(message); // no message = just connect
  if (!socket || socket.readyState >= WebSocket.CLOSING) {
    socket = new WebSocket(`${location.protocol === 'https:' ? 'wss' : 'ws'}://${location.host}/pointer`);
    socket.onclose = (e) => { if (e.code !== 1000) showError('Ratón desconectado, toca de nuevo para reconectar'); };
  }
  if (message) socket.addEventListener('open', () => socket.send(message), { once: true });
}

// Batch moves to one message per frame; keep the fractions for the next frame.
const pendingMove = { x: 0, y: 0 };
let moveFrame = 0;
function queueMove(dx, dy, speed = SPEED) {
  pendingMove.x += dx * speed;
  pendingMove.y += dy * speed;
  moveFrame ||= requestAnimationFrame(flushMove);
}
function flushMove() {
  moveFrame = 0;
  const x = Math.round(pendingMove.x), y = Math.round(pendingMove.y);
  pendingMove.x -= x;
  pendingMove.y -= y;
  if (x || y) mouse(`move ${x} ${y}`);
}

const pad = $('#pad');
const padFingers = new Map(); // pointerId -> last {x, y}
const HOLD_MS = 400; // one finger still this long: the left button goes down and moving drags
let padStart = 0, padTravel = 0, padMaxFingers = 0, scrollRest = 0, holdTimer = 0, dragging = false;

pad.addEventListener('pointerdown', (e) => {
  if (!padFingers.size) {
    padStart = performance.now();
    padTravel = padMaxFingers = scrollRest = 0;
    holdTimer = setTimeout(() => {
      if (padFingers.size !== 1 || padTravel >= 10) return;
      dragging = true;
      navigator.vibrate?.(30);
      mouse('down left');
    }, HOLD_MS);
  }
  padFingers.set(e.pointerId, { x: e.clientX, y: e.clientY });
  padMaxFingers = Math.max(padMaxFingers, padFingers.size);
});

// Last finger off (or the touch was cancelled): drop what was being dragged.
function padEnd() {
  clearTimeout(holdTimer);
  if (!dragging) return false;
  dragging = false;
  // Now, not in a frame: a hidden page (home gesture mid-drag) runs no frames and would keep the button down.
  cancelAnimationFrame(moveFrame);
  flushMove();
  mouse('up left');
  return true;
}
pad.addEventListener('pointermove', (e) => {
  const last = padFingers.get(e.pointerId);
  if (!last) return;
  const dx = e.clientX - last.x, dy = e.clientY - last.y;
  Object.assign(last, { x: e.clientX, y: e.clientY });
  padTravel += Math.abs(dx) + Math.abs(dy);
  if (padFingers.size === 1) return queueMove(dx, dy);
  if (e.pointerId !== padFingers.keys().next().value) return; // two fingers: follow only the first one
  scrollRest += dy;
  const notches = Math.trunc(scrollRest / SCROLL_STEP);
  scrollRest -= notches * SCROLL_STEP;
  if (notches) mouse(`scroll ${notches}`); // fingers up scroll the page down, like a phone
});
pad.addEventListener('pointerup', (e) => {
  if (!padFingers.delete(e.pointerId) || padFingers.size) return;
  if (padEnd()) return;
  if (padTravel < 10 && performance.now() - padStart < 250) {
    navigator.vibrate?.(10);
    mouse(`click ${padMaxFingers >= 2 ? 'right' : 'left'}`);
  }
});
pad.addEventListener('pointercancel', (e) => {
  if (padFingers.delete(e.pointerId) && !padFingers.size) padEnd();
});

for (const b of document.querySelectorAll('[data-click]')) b.onclick = () => mouse(`click ${b.dataset.click}`);
$('#t-mouse').addEventListener('click', () => mouse()); // connect early so the first touch isn't lost

// Air mouse (experiment): while the button is held, turning the phone moves the pointer. Maths in gestures.js.
const AIR_PX_PER_DEGREE = 30;
const air = $('#air');
let airUp = { x: 0, y: 0, z: 1 }; // last gravity reading; rotation alone can't tell which way is up
let airSeen = false;

function airMotion(e) {
  const g = e.accelerationIncludingGravity;
  if (g?.x != null) airUp = { x: g.x, y: g.y, z: g.z };
  if (e.rotationRate?.alpha == null) return; // phones without a gyroscope send events with no rotation
  airSeen = true;
  const d = airDelta(e.rotationRate, airUp, e.interval || 16);
  queueMove(d.x * AIR_PX_PER_DEGREE, d.y * AIR_PX_PER_DEGREE, 1);
}

function airStop() {
  window.removeEventListener('devicemotion', airMotion);
  air.setAttribute('aria-pressed', 'false');
}

air.addEventListener('pointerdown', () => {
  mouse();
  airSeen = false;
  window.addEventListener('devicemotion', airMotion);
  air.setAttribute('aria-pressed', 'true');
  setTimeout(() => { if (!airSeen && air.getAttribute('aria-pressed') === 'true') showError('No llegan datos del giroscopio'); }, 1000);
});
air.addEventListener('pointerup', airStop);
air.addEventListener('pointercancel', airStop);
air.addEventListener('contextmenu', (e) => e.preventDefault()); // a long press must not open a menu

// --- Start ---
refreshOutputs().then(refreshWindows);
setInterval(() => {
  if (document.visibilityState !== 'visible') return;
  if (!$('#tab-windows').hidden) refreshWindows();
  if (!$('#tab-media').hidden) refreshMedia();
}, 1500);
document.addEventListener('visibilitychange', () => {
  if (document.visibilityState === 'visible') refreshWindows();
});
