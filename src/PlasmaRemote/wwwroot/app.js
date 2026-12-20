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
        const button = el('button', { className: w.active ? 'window active' : 'window' },
          el('span', { className: 'initial', textContent: (w.app.split('.').pop()[0] ?? '?').toUpperCase(), ariaHidden: 'true' }),
          el('span', { className: 'caption', textContent: w.minimized ? `${w.caption} · minimizada` : w.caption }));
        button.onclick = () => post(`/windows/${encodeURIComponent(w.id)}/activate`).then(refreshWindows);
        return button;
      }),
    ];
  }));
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

// --- Tabs ---
for (const tab of document.querySelectorAll('[role="tab"]')) {
  tab.onclick = () => {
    for (const t of document.querySelectorAll('[role="tab"]')) {
      t.setAttribute('aria-selected', t === tab);
      document.getElementById(t.getAttribute('aria-controls')).hidden = t !== tab;
    }
    if (tab.id === 't-outputs') refreshOutputs();
    if (tab.id === 't-windows') refreshWindows();
  };
}

// --- Media and other shortcuts ---
document.addEventListener('click', (e) => {
  const button = e.target.closest('[data-shortcut]');
  if (button) post(`/shortcuts/${button.dataset.shortcut}`);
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

// --- Start ---
refreshOutputs().then(refreshWindows);
setInterval(() => {
  if (document.visibilityState === 'visible' && !$('#tab-windows').hidden) refreshWindows();
}, 1500);
document.addEventListener('visibilitychange', () => {
  if (document.visibilityState === 'visible') refreshWindows();
});
