// Fixed defaults; a config file comes after the MVP. Each entry: [shortcut, action label, gesture label].
const gestures = {
  'swipe-1-left': ['previous-window', 'Ventana anterior', '1 dedo ←'],
  'swipe-1-right': ['next-window', 'Ventana siguiente', '1 dedo →'],
  'swipe-2-left': ['desktop-left', 'Escritorio izquierdo', '2 dedos ←'],
  'swipe-2-right': ['desktop-right', 'Escritorio derecho', '2 dedos →'],
  'swipe-2-up': ['volume-up', 'Subir volumen', '2 dedos ↑'],
  'swipe-2-down': ['volume-down', 'Bajar volumen', '2 dedos ↓'],
  'swipe-3-up': ['overview', 'Vista general', '3 dedos ↑'],
  'pinch': ['show-desktop', 'Mostrar escritorio', 'Pellizcar'],
  'double-tap': ['play-pause', 'Play / Pausa', 'Doble toque'],
};

/**
 * Names a finished gesture from its touches ({x0, y0} where each finger went down, {x, y} where it lifted).
 * Returns 'tap', 'pinch', 'swipe-<fingers>-<left|right|up|down>', or null when it is too small to tell.
 */
function classify(touches) {
  const n = touches.length;
  const avg = (key) => touches.reduce((sum, t) => sum + t[key], 0) / n;
  const dx = avg('x') - avg('x0');
  const dy = avg('y') - avg('y0');
  if (n === 2) {
    const [a, b] = touches;
    const start = Math.hypot(a.x0 - b.x0, a.y0 - b.y0);
    const end = Math.hypot(a.x - b.x, a.y - b.y);
    // Fingers drift together during a two-finger swipe; a pinch closes more than the whole hand moves.
    if (end < 0.6 * start && start - end > Math.hypot(dx, dy)) return 'pinch';
  }
  if (Math.hypot(dx, dy) < 30) return n === 1 ? 'tap' : null;
  const dir = Math.abs(dx) > Math.abs(dy) ? (dx < 0 ? 'left' : 'right') : (dy < 0 ? 'up' : 'down');
  return `swipe-${n}-${dir}`;
}

if (typeof module !== 'undefined') module.exports = { gestures, classify };
