# Lessons

## Workflow Rules (from user)
- **Plan First**: Write plan to `tasks/todo.md` with checkable items
- **Verify Plan**: Check in before starting implementation
- **Track Progress**: Mark items complete as you go
- **Explain Changes**: High-level summary at each step
- **Document Results**: Add review section to `tasks/todo.md`
- **Capture Lessons**: Update `tasks/lessons.md` after corrections

## Core Principles
- **Simplicity First**: Make every change as simple as possible. Minimal code impact.
- **No Laziness**: Find root causes. No temporary fixes. Senior developer standards.
- **Minimal Impact**: Changes should only touch what's necessary. Avoid introducing bugs.

## Workflow Orchestration
- Enter plan mode for ANY non-trivial task (3+ steps or architectural decisions)
- If something goes sideways, STOP and re-plan immediately
- Use subagents liberally for research/exploration
- After ANY correction from the user: update lessons.md
- Never mark a task complete without proving it works
- For non-trivial changes: pause and ask "is there a more elegant solution?"
- When given a bug report: just fix it. Don't ask for hand-holding.

## Verification notes (2026-12)
- Chrome reports **no** scroll range through Win32 (`GetScrollInfo` returns FALSE for the top-level
  window, `Chrome_RenderWidgetHostHWID` and the renderer child). Any "did the page move?" heuristic in
  the Windows app therefore cannot work in a browser - DOM-side detection has to live in the
  extension. Probe script pattern: `GetScrollInfo` on every child window before/after a wheel.
- The app ignores injected wheel input unless it is started with `BSS_ALLOW_TEST_INJECTED=1` **and** the
  event carries `dwExtraInfo = 0x42535454`. Without both, a test harness only measures native
  scrolling and looks like the app did nothing.
- Recent Chrome refuses `--load-extension` for unpacked builds (and
  `--enable-unsafe-extension-debugging` did not restore it here). To exercise a content script in a
  real page, inject `chrome.storage` shim + `wheel-gate.js` + `content.js` through
  `Page.addScriptToEvaluateOnNewDocument` and drive wheels with `Input.dispatchMouseEvent`.
- Synthetic CDP wheels never trigger browser zoom, so measure Zoom-axis behaviour with
  `devicePixelRatio` only when the wheel comes from real OS input; otherwise count the widget's own
  per-event steps.
- Driving the physical cursor makes tests depend on where the user's mouse is. Prefer a full-page
  widget that counts events, so only window focus matters.
