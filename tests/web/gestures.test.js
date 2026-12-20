const test = require('node:test');
const assert = require('node:assert');
const { gestures, classify } = require('../../src/PlasmaRemote/wwwroot/gestures.js');

const finger = (x0, y0, x, y) => ({ x0, y0, x, y });

test('swipes by finger count and direction', () => {
  assert.equal(classify([finger(200, 300, 80, 310)]), 'swipe-1-left');
  assert.equal(classify([finger(100, 300, 220, 290)]), 'swipe-1-right');
  assert.equal(classify([finger(100, 400, 100, 250), finger(160, 400, 165, 255)]), 'swipe-2-up');
  assert.equal(classify([finger(100, 200, 100, 350), finger(160, 200, 160, 350)]), 'swipe-2-down');
  assert.equal(classify([finger(80, 500, 80, 300), finger(140, 500, 140, 300), finger(200, 500, 200, 300)]), 'swipe-3-up');
});

test('two fingers closing is a pinch, not a swipe', () => {
  assert.equal(classify([finger(50, 300, 140, 300), finger(250, 300, 160, 300)]), 'pinch');
  // Two fingers 50 px apart swiping up, drifting 25 px closer on the way: still a swipe.
  assert.equal(classify([finger(100, 400, 112, 250), finger(150, 400, 138, 250)]), 'swipe-2-up');
});

test('small movements are a tap with one finger and nothing with more', () => {
  assert.equal(classify([finger(100, 100, 110, 105)]), 'tap');
  assert.equal(classify([finger(100, 100, 105, 100), finger(160, 100, 162, 104)]), null);
});

test('every gesture maps to a shortcut the backend allows', () => {
  const allowed = ['overview', 'show-desktop', 'next-window', 'previous-window', 'desktop-left', 'desktop-right',
    'play-pause', 'volume-up', 'volume-down'];
  for (const [shortcut] of Object.values(gestures)) assert.ok(allowed.includes(shortcut), shortcut);
});
