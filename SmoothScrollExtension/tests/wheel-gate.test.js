/**
 * Wheel-gate tests. Plain Node, no dependencies:
 *
 *     node SmoothScrollExtension/tests/wheel-gate.test.js
 *
 * The gate is what stops Ctrl+wheel, Alt+wheel and zoom-only surfaces from being turned into a
 * stream of notches, so its rules are worth pinning down independently of a browser.
 */
const assert = require('node:assert');
const gate = require('../wheel-gate.js');

let passed = 0;
const failures = [];

function test(name, fn) {
    try {
        fn();
        passed++;
    } catch (error) {
        failures.push(`${name}: ${error.message}`);
    }
}

function element(tag, options) {
    const opts = options || {};
    return {
        tagName: tag,
        className: opts.cls || '',
        id: opts.id || '',
        parentElement: opts.parent || null,
        scrollHeight: opts.scrollHeight || 0,
        clientHeight: opts.clientHeight || 0,
        getAttribute(name) {
            return Object.prototype.hasOwnProperty.call(opts.attrs || {}, name) ? opts.attrs[name] : null;
        },
        getRootNode() {
            return { host: null };
        },
    };
}

function styles(map) {
    return (node) => (map.has(node) ? map.get(node) : {});
}

// --- surface detection ---------------------------------------------------------------------

test('plain element is scrollable, not zoomable', () => {
    const node = element('DIV');
    assert.strictEqual(gate.isZoomSurface(node, styles(new Map())).zoom, false);
});

test('canvas is a zoom surface', () => {
    const node = element('CANVAS');
    const verdict = gate.isZoomSurface(node, styles(new Map()));
    assert.strictEqual(verdict.zoom, true);
    assert.strictEqual(verdict.why, 'canvas');
});

test('map container class is a zoom surface', () => {
    const node = element('DIV', { cls: 'leaflet-container leaflet-touch' });
    assert.strictEqual(gate.isZoomSurface(node, styles(new Map())).zoom, true);
});

test('role=application is a zoom surface', () => {
    const node = element('DIV', { attrs: { role: 'application' } });
    assert.strictEqual(gate.isZoomSurface(node, styles(new Map())).why, 'role=application');
});

test('data-zoom opt-in is a zoom surface', () => {
    const node = element('DIV', { attrs: { 'data-zoom': 'true' } });
    assert.strictEqual(gate.isZoomSurface(node, styles(new Map())).zoom, true);
});

test('touch-action:none means the element owns the gesture', () => {
    const node = element('DIV');
    const map = new Map([[node, { touchAction: 'none' }]]);
    assert.strictEqual(gate.isZoomSurface(node, styles(map)).why, 'touch-action');
});

test('clipped transformed surface is a zoom surface', () => {
    const node = element('DIV');
    const map = new Map([[node, { transform: 'matrix(2, 0, 0, 2, 0, 0)', overflow: 'hidden' }]]);
    assert.strictEqual(gate.isZoomSurface(node, styles(map)).why, 'transformed-surface');
});

test('a real scroll container wins over an ancestor zoom surface', () => {
    const page = element('DIV', { cls: 'map-shell' });
    const scroller = element('DIV', { parent: page, scrollHeight: 4000, clientHeight: 800 });
    const leaf = element('SPAN', { parent: scroller });
    const map = new Map([[scroller, { overflowY: 'auto' }]]);
    const verdict = gate.isZoomSurface(leaf, styles(map));
    assert.strictEqual(verdict.zoom, false);
    assert.strictEqual(verdict.why, 'scroll-container');
});

test('a plain page image is not a zoom surface', () => {
    const node = element('IMG');
    assert.strictEqual(gate.isZoomSurface(node, styles(new Map())).zoom, false);
});

// --- decision ------------------------------------------------------------------------------

const settings = { enabled: true, pauseOnCtrl: true, pauseOnAlt: true, pauseOnZoomSurfaces: true, pauseHoldMs: 250 };

function decide(overrides) {
    return gate.decide(Object.assign({
        ctrlKey: false,
        metaKey: false,
        altKey: false,
        defaultPrevented: false,
        zoomSurface: false,
        dprChanged: false,
        now: 10000,
        pauseUntil: 0,
        settings,
    }, overrides || {}));
}

test('plain wheel is smoothed', () => {
    const verdict = decide();
    assert.strictEqual(verdict.pass, false);
    assert.strictEqual(verdict.reason, 'smooth');
});

test('ctrl+wheel passes through and arms the hold', () => {
    const verdict = decide({ ctrlKey: true });
    assert.strictEqual(verdict.pass, true);
    assert.strictEqual(verdict.reason, 'modifier-zoom');
    assert.strictEqual(verdict.pauseUntil, 10250);
});

test('cmd+bwheel passes through on mac layout', () => {
    assert.strictEqual(decide({ metaKey: true }).pass, true);
});

test('alt+wheel passes through', () => {
    assert.strictEqual(decide({ altKey: true }).pass, true);
});

test('page that handled the wheel keeps it', () => {
    const verdict = decide({ defaultPrevented: true });
    assert.strictEqual(verdict.pass, true);
    assert.strictEqual(verdict.reason, 'page-handled');
});

test('zoom surface passes through', () => {
    assert.strictEqual(decide({ zoomSurface: true }).reason, 'zoom-surface');
});

test('notches inside the release hold pass through', () => {
    assert.strictEqual(decide({ now: 10100, pauseUntil: 10250 }).reason, 'zoom-release-hold');
    assert.strictEqual(decide({ now: 10300, pauseUntil: 10250 }).pass, false);
});

test('a just-applied zoom passes the next notches through', () => {
    const verdict = decide({ dprChanged: true });
    assert.strictEqual(verdict.pass, true);
    assert.strictEqual(verdict.reason, 'zoom-just-applied');
    assert.strictEqual(verdict.pauseUntil, 10250);
});

test('protection can be switched off per rule', () => {
    const off = { enabled: true, pauseOnCtrl: false, pauseOnAlt: false, pauseOnZoomSurfaces: false, pauseHoldMs: 0 };
    assert.strictEqual(decide({ ctrlKey: true, settings: off }).pass, false);
    assert.strictEqual(decide({ zoomSurface: true, settings: off }).pass, false);
});

test('disabled extension never touches the wheel', () => {
    const off = { enabled: false };
    assert.strictEqual(decide({ settings: off }).reason, 'disabled');
});

test('bridge family matches what the Windows app calls each browser', () => {
    assert.strictEqual(gate.bridgeFamily('Mozilla/5.0 Chrome/143 Safari/537.36 OPR/127.0.0.0'), 'opera');
    assert.strictEqual(gate.bridgeFamily('Mozilla/5.0 Chrome/143 Safari/537.36 Edg/143.0.0.0'), 'edge');
    assert.strictEqual(gate.bridgeFamily('Mozilla/5.0 Chrome/143 Safari/537.36'), 'chrome');
    assert.strictEqual(gate.bridgeFamily('Mozilla/5.0 Chrome/143 Safari/537.36 Brave/143'), 'brave');
    assert.strictEqual(gate.bridgeFamily('Mozilla/5.0 Chrome/143 Safari/537.36 Vivaldi/7.0'), 'vivaldi');
    assert.strictEqual(gate.bridgeFamily('Mozilla/5.0 Firefox/146.0'), 'other');
    assert.strictEqual(gate.bridgeFamily(''), 'other');
});

test('hold extension never shortens an existing deadline', () => {
    assert.strictEqual(gate.nextPauseUntil(1000, 5000, 200), 5000);
    assert.strictEqual(gate.nextPauseUntil(1000, 900, 200), 1200);
    assert.strictEqual(gate.nextPauseUntil(1000, 900, 0), 1000);
});

console.log(`wheel-gate tests: ${passed} passed, ${failures.length} failed`);
for (const failure of failures) {
    console.log('  FAIL ' + failure);
}

process.exit(failures.length === 0 ? 0 : 1);
