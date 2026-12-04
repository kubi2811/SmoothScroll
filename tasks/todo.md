# Zoom protection (2.1.0)

- [x] Read the current wheel path and confirm where zoom gets amplified
      (hook passes Ctrl, but the pump kept injecting the glide already in flight).
- [x] Add `WheelGate` (pure decision layer) + `AppSettings` switches.
- [x] Flush in-flight scroll when the gate says pass; enforce it inside the pump, not only at
      notch time.
- [x] Release hold so late notches of a zoom gesture are not swallowed.
- [x] Zoom-surface probe for windows that report a scroll range.
- [x] Tray "Pause for 10 seconds".
- [x] Settings dialog: three zoom switches.
- [x] Extension: `wheel-gate.js`, bubble-phase listener, flush, popup switch, manifest 1.2.
- [x] Tests: 32 physics/gate (C#), 20 wheel-gate (Node).
- [x] Measured before/after in real Chrome (see CHANGELOG 2.1.0).
- [x] README + CHANGELOG, version 2.1.0, release.
