# Changelog

## 2.2.0 - the extension and the app stop scrolling twice

Both pieces smooth the wheel and neither could see the other: the app swallowed the notch and
injected a stream, then the content script smoothed each injected event again. The README used to
say "pick one"; now they cooperate.

### Added

- **`ExtensionBridge`** - a loopback listener on 127.0.0.1:8757 that records "the extension is live
  in browser X". Plain TCP, one request line read per connection, 204 response, no files, no
  actions, no TLS. If the port is busy or the socket fails the app carries on smoothing as before.
- **`BrowserFamilies`** - process name (`opera`, `msedge`, `chrome`, ...) and user agent (`OPR/`,
  `Edg/`, `Chrome/`) mapped to the same family name, so an extension in Chrome cannot switch off
  smoothing in Opera.
- **Gate rule**: while the extension's announcement is fresh (6 s) and the wheel is over that
  browser, the notch passes through untouched (`extension-handles-wheel`). New setting
  **Stand down when the extension is running in the browser**, default on.
- **Extension 1.3**: `announceToApp()` pings on load, on focus, on visibility change and every 4 s
  while the tab has focus; `BSSWheelGate.bridgeFamily()` maps the user agent to the family name.
- The wheel's browser family is taken from the window **under the cursor**, not the foreground
  window - Windows scrolls unfocused windows on hover, so with one app focused and the cursor over
  another the foreground pid was the wrong process entirely (this is what made the first cut of the
  bridge look broken).

### Verified

One tagged notch in Opera GX with the extension installed, both pieces active, page scroll after
1.6 s:

| | travel |
|---|---|
| app and extension, before | 266 px |
| app and extension, after | **91 px** |
| extension alone | 91 px |

Debug log for the same notch:
`extension-probe family=opera active=True` then `extension-handles-wheel`.

Tests: 49 physics/gate/bridge tests (was 32) and 21 wheel-gate tests (was 20).

## 2.1.0 - zoom protection

Zoom is a discrete gesture, and it was being fed a stream. One wheel notch was swallowed and
replayed as ~30-120 smaller notches, so Ctrl+wheel in a browser and any scroll-to-zoom widget
(map, canvas editor, image viewer) advanced many steps per notch. That is now impossible.

### Added

- **Zoom gate** (`WheelGate.cs`, unit tested): every notch is decided individually - smooth, or
  hand it to the target untouched. Ctrl and Alt are separate switches, as is detected zoom
  surfaces, so any of the three can be turned off on its own.
- **Flush instead of pause.** `FlushPendingScroll` drops the queued impulses, the coast velocity,
  the sub-notch carry and the bounce the moment a zoom is detected. Pausing would have let the
  glide burst through when the key came up, in the middle of the zoom.
- **Release hold (200 ms).** Notches still arriving just after Ctrl comes up pass through, so the
  tail of a zoom gesture is not swallowed into a new glide.
- **Zoom-surface detection** for surfaces Win32 can describe: a burst that asks for more than a
  step of travel over a scrollable, mid-page window that does not move at all is treated as a
  zoom-only surface, and that spot is left alone for 4 s. Two misses are needed before it locks,
  so a slow first frame cannot trigger it.
- **Tray: Pause for 10 seconds.** A manual "leave my wheel alone" switch for zoom widgets in a
  browser, where no scroll range is reported.
- **Extension: `wheel-gate.js`.** The page is the only place a web zoom widget can be recognised,
  so the content script now listens in the bubble phase, after the page's own handlers, and steps
  in only if the page did not already consume the wheel. Also passes through Ctrl/Cmd/Alt, any
  element with `touch-action: none`, canvas/object/embed targets, pan-zoom class and attribute
  names, `role=application`, transformed-and-clipped surfaces, and a device-pixel-ratio change
  (a zoom that just landed). Glides in flight are flushed the same way.
- **Extension popup:** one "Zoom passthrough" switch; version 1.2.
- Assembly version is now reported properly (2.1.0 instead of 1.0.0).

### Verified

Real Chrome, one tagged notch with Ctrl pressed 150 ms into the glide, page-level zoom widget that
counts every wheel event as a step:

| | zoom steps during the window | of those, while Ctrl was held |
|---|---|---|
| 2.0.0 | 75 | **45** |
| 2.1.0 | 29 | **0** |

Counted from the app's own debug log over the same gesture: 118 wheel events emitted by 2.0.0,
53 of them after Ctrl went down; 2.1.0 emits 0 after Ctrl and logs one
`modifier-zoom-passthrough-flush`.

Extension, same page with a canvas widget and real wheel events over it:

| | page scrolled while the widget zoomed | notches the widget received |
|---|---|---|
| before | 482 px | 3 of 3 |
| after | **0 px** | 3 of 3 |

Plain text still glides in both (final offset ~290 px, eased over ~6 frames).

Tests: 32 physics/gate tests (`--runtests`, includes the gate truth table via `--gate`), and 20
`wheel-gate.js` tests run with plain Node.

## Maintenance — Windows inactive-window scrolling

- Documented the Windows setting required for scrolling inactive windows on hover.
- Discarded the uncommitted hover-routing and diagnostics experiment and restored the
  existing 2.0.0 scrolling implementation; no experimental routing changes are shipped.
- Rebuilt the Windows app successfully. The user confirmed scrolling works after restoration.

## 2.0.0 — smoothness rebuild, boundary bounce, arrow keys

### Fixed — the jitter

Every change below was isolated and measured on a real 180 Hz display before it was kept.

- **Frame pump runs at 2 ms (500 Hz), was 8 ms.** A 180 Hz panel redraws every 5.5 ms, so an
  8 ms pump could only land on every second or third refresh slot. Per-frame step variance
  fell from 4.33 px to 0.97 px at 4 ms and to 0.97 px at 2 ms with double the updates.
- **Debug logging no longer blocks the pump.** Log writes were synchronous on the frame thread
  with `AutoFlush`, which produced 32–64 ms stalls in the decay tail of every scroll. The
  logger now queues and writes on a low-priority thread. Tick interval sd went 3.04 ms → 0.10 ms
  and stalls went to zero.
- **Acceleration ceiling now honours `Acceleration max`.** The clamp used the internal 3.5x cap
  instead of the configured value, so a user setting of 3x was silently overridden.
- **`Acceleration delta = 0` no longer floors to a 1.2x boost.** The early-out skipped the combo
  reset, so every notch still received the flat combo bonus and distance stopped matching the
  configured step size.
- **Wheel stream is smoothed before injection.** Truncating the per-frame pixel count emitted
  `1,1,0,1,1,0`, a ratchet the eye reads as judder. Samples are now boxcar-filtered over the
  last five frames and paced to the display refresh rate, with a carried remainder so total
  travel stays exact (1199 px in, 1199 px out).
- **Sub-pixel residue no longer keeps the pump alive.** A decaying tail trickled 1 px frames for
  a second after the scroll had visibly stopped, stretching the session and the last frames of
  the stream.

### Added

- **Boundary bounce.** A rubber-band curve plus a damped spring gives the pull-back at the top
  and bottom of a page: over-damped while the wheel is still turning so it stays attached to
  the wheel, softer on release for one gentle overshoot. Capped at 16% of the viewport so it
  cannot park the view off-page. Toggle in Settings.
- **Refresh-rate detection** (`EnumDisplaySettings`), so the emit cadence matches the panel.
- **Arrow-key smoothing** for up/down/left/right with a 140 ms ramp, so a tap steps once and a
  hold glides. Keys are sampled rather than hooked, so arrow keys keep working in text fields,
  games and scrollable panes.
- **Presets** — Default (100 px / 400 ms / 3x / 50 ms / 4x / 150 px), iPhone, Opera and IE.
- **Settings rebuilt** to match the reference layout: label, input, italic cyan default note and
  grey hint per row, arrow-key step in its own group below a wider gap.
- **Measurement built in** — `--runtests` (12 physics tests), `--selftest <log>` (frame and
  stream analysis with a 0–100 smoothness score), `--bounce` (spring trace), `--settings`.
- `tools/Measure-FrameStream.ps1` — starts the app, injects a fixed scroll, reports the metrics.

### Verified

- 540-frame scroll session at 2 ms: interval sd 0.04 ms, max 2.58 ms, zero stalls.
- Wheel stream paced at 174 Hz against a 180 Hz panel with sub-pixel precision.
- 12/12 physics tests pass; bounce pulls to 117 px over 1 s and settles with one 8 px overshoot.
- Settings dialog captured and checked at runtime against all four presets.
