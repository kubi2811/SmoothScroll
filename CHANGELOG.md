# Changelog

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
