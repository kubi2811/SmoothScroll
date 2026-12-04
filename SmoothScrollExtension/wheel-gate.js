/**
 * Browser Smooth Scroll - wheel gate
 *
 * Decides whether the smooth-scroll engine should take a wheel event, or hand it back to the
 * page untouched.
 *
 * Two cases must never be smoothed:
 *
 *   1. Zoom keys. Ctrl/Cmd+wheel (browser zoom) and Alt+wheel are discrete steps: the page
 *      zooms one notch per wheel event, so turning a single notch into a stream of a dozen
 *      events multiplies the zoom and the view rockets past what was asked for.
 *   2. Zoom surfaces. A map, a canvas editor, a 3D viewer, an image lightbox all treat the
 *      wheel as their own zoom control. Smoothing there does the same thing: one notch becomes
 *      a dozen zoom steps.
 *
 * The strongest signal for (2) is that the page already handled the event: `defaultPrevented`
 * is true once the page's own listener ran. That is why content.js listens in the bubble phase
 * rather than the capture phase — it lets the page go first, then steps in only if the wheel
 * would otherwise have done nothing.
 *
 * Pure functions only: no DOM access beyond the nodes passed in, no listeners registered here,
 * so the rules can be tested in Node.
 */
(function (root, factory) {
    const api = factory();
    if (root) root.BSSWheelGate = api;
    if (typeof module !== 'undefined' && module.exports) module.exports = api;
})(typeof globalThis !== 'undefined' ? globalThis : this, function () {
    'use strict';

    const DEFAULT_GATE_SETTINGS = {
        pauseOnCtrl: true,
        pauseOnAlt: true,
        pauseOnZoomSurfaces: true,
        pauseHoldMs: 250,
    };

    // Elements that are a canvas or a drawing surface in their own right.
    const ZOOM_TAGS = new Set(['CANVAS', 'OBJECT', 'EMBED']);

    // Class/id fragments used by pan-and-zoom libraries and editors.
    const ZOOM_NAME_HINT =
        /(^|[-_ ])(map|maps|maplibre|mapbox|leaflet|cesium|openlayers|arcgis|canvas|panzoom|pan-zoom|zoomable|zoom-container|viewer|imageviewer|pswp|lightbox|photo|diagram|cad|blueprint|graph|plot|chart|cy|cytoscape|scene|viewport|three|babylon|pixi|konva|fabric|sketch|figma|whiteboard|mindmap|timeline|waveform|spectrogram)([-_ ]|$)/i;

    // Explicit opt-ins a page can add to say "this is a zoomable surface".
    const ZOOM_ATTRIBUTES = ['data-zoom', 'data-zoomable', 'data-pan-zoom', 'data-panzoom', 'data-scale', 'data-zoomer'];

    function tagOf(node) {
        return node && node.tagName ? String(node.tagName).toUpperCase() : '';
    }

    function attrOf(node, name) {
        try {
            return node && typeof node.getAttribute === 'function' ? node.getAttribute(name) : null;
        } catch (_) {
            return null;
        }
    }

    function nameOf(node) {
        let name = '';
        try {
            if (typeof node.className === 'string') name += ' ' + node.className;
            else if (node.className && typeof node.className.baseVal === 'string') name += ' ' + node.className.baseVal;
        } catch (_) {
            // SVGAnimatedString and friends: ignore.
        }
        if (typeof node.id === 'string') name += ' ' + node.id;
        return name;
    }

    function parentOf(node) {
        if (!node) return null;
        if (node.parentElement) return node.parentElement;
        // Shadow boundary: continue from the host.
        try {
            const root = node.getRootNode ? node.getRootNode() : null;
            if (root && root.host) return root.host;
        } catch (_) {
            // Cross-origin frame: stop climbing.
        }
        return null;
    }

    /**
     * Walks up from the element under the cursor looking for something that owns the wheel as
     * a zoom gesture. Stops at a real scroll container, because past that point the page scrolls
     * normally and smoothing is correct.
     */
    function isZoomSurface(element, getStyle, maxDepth) {
        const limit = typeof maxDepth === 'number' ? maxDepth : 6;
        let node = element;

        for (let depth = 0; node && depth <= limit; depth++) {
            const tag = tagOf(node);

            if (ZOOM_TAGS.has(tag)) {
                return { zoom: true, why: 'canvas' };
            }

            for (const attribute of ZOOM_ATTRIBUTES) {
                if (attrOf(node, attribute) !== null) {
                    return { zoom: true, why: attribute };
                }
            }

            const role = attrOf(node, 'role');
            if (role === 'application' || role === 'graphics-document' || role === 'img') {
                return { zoom: true, why: 'role=' + role };
            }

            if (ZOOM_NAME_HINT.test(nameOf(node))) {
                return { zoom: true, why: 'name-hint' };
            }

            if (typeof getStyle === 'function') {
                let style = null;
                try {
                    style = getStyle(node);
                } catch (_) {
                    style = null;
                }

                if (style) {
                    // The element declared it handles pan/zoom itself.
                    if (style.touchAction === 'none') {
                        return { zoom: true, why: 'touch-action' };
                    }

                    const transform = style.transform || '';
                    const zoomed = style.zoom && style.zoom !== 'normal' && style.zoom !== '1';
                    const transformed = transform && transform !== 'none';
                    const clipped = style.overflow === 'hidden' || style.overflowX === 'hidden' || style.overflowY === 'hidden';
                    if ((transformed || zoomed) && clipped) {
                        return { zoom: true, why: 'transformed-surface' };
                    }

                    var overflow = (style.overflowY || style.overflow || '').toLowerCase();
                    if ((overflow === 'auto' || overflow === 'scroll' || overflow === 'overlay') &&
                        node.scrollHeight > Math.ceil(node.clientHeight) + 1) {
                        // A genuine scrolling container: the wheel belongs to it, not to a zoom
                        // surface higher up the tree.
                        return { zoom: false, why: 'scroll-container' };
                    }
                }
            }

            node = parentOf(node);
        }

        return { zoom: false, why: '' };
    }

    /**
     * Which browser this page is in, in the terms the Windows app uses for process names.
     * The content script sends this with its announcement; the app only stands down for the
     * matching browser, so an extension in Chrome does not disable smoothing in Opera.
     */
    function bridgeFamily(userAgent) {
        const ua = userAgent || '';
        if (ua.indexOf('OPR/') !== -1) return 'opera';
        if (ua.indexOf('Edg/') !== -1) return 'edge';
        if (/Brave/i.test(ua)) return 'brave';
        if (/Vivaldi/i.test(ua)) return 'vivaldi';
        if (ua.indexOf('Chrome/') !== -1) return 'chrome';
        return 'other';
    }

    function gateSettings(settings) {
        return Object.assign({}, DEFAULT_GATE_SETTINGS, settings || {});
    }

    function modifierHeld(input, settings) {
        if (settings.pauseOnCtrl && (input.ctrlKey || input.metaKey)) return 'modifier-zoom';
        if (settings.pauseOnAlt && input.altKey) return 'modifier-zoom';
        return '';
    }

    /** Pushes the resume deadline out by the hold, never shortening an existing one. */
    function nextPauseUntil(now, pauseUntil, holdMs) {
        const candidate = now + Math.max(0, holdMs || 0);
        return candidate > (pauseUntil || 0) ? candidate : (pauseUntil || 0);
    }

    /**
     * The whole decision for one wheel event.
     *
     * input: { ctrlKey, metaKey, altKey, defaultPrevented, zoomSurface, dprChanged, now,
     *          pauseUntil, settings }
     * returns: { pass, reason, pauseUntil }
     */
    function decide(input) {
        const settings = gateSettings(input.settings);
        const now = input.now || 0;
        const pauseUntil = input.pauseUntil || 0;

        if (settings.enabled === false) {
            return { pass: true, reason: 'disabled', pauseUntil: pauseUntil };
        }

        const modifier = modifierHeld(input, settings);
        if (modifier) {
            return { pass: true, reason: modifier, pauseUntil: nextPauseUntil(now, pauseUntil, settings.pauseHoldMs) };
        }

        // A zoom the browser just applied (Ctrl+wheel, or a pinch) changes the device pixel
        // ratio; the notches in its wake must not be smoothed either.
        if (input.dprChanged) {
            return { pass: true, reason: 'zoom-just-applied', pauseUntil: nextPauseUntil(now, pauseUntil, settings.pauseHoldMs) };
        }

        if (now < pauseUntil) {
            return { pass: true, reason: 'zoom-release-hold', pauseUntil: pauseUntil };
        }

        // The page already consumed this wheel event: it is a zoom/pan control, or the page
        // scrolls itself. Either way, doing our own scrolling as well would fight it.
        if (input.defaultPrevented) {
            return { pass: true, reason: 'page-handled', pauseUntil: nextPauseUntil(now, pauseUntil, settings.pauseHoldMs) };
        }

        if (settings.pauseOnZoomSurfaces && input.zoomSurface) {
            return { pass: true, reason: 'zoom-surface', pauseUntil: nextPauseUntil(now, pauseUntil, settings.pauseHoldMs) };
        }

        return { pass: false, reason: 'smooth', pauseUntil: pauseUntil };
    }

    return {
        DEFAULT_GATE_SETTINGS: DEFAULT_GATE_SETTINGS,
        bridgeFamily: bridgeFamily,
        isZoomSurface: isZoomSurface,
        gateSettings: gateSettings,
        nextPauseUntil: nextPauseUntil,
        decide: decide,
    };
});
