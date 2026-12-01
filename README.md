# Browser Smooth Scroll

Smooth, momentum-based scrolling for Chrome and Edge on Windows — tuned for high-refresh
monitors up to 180 Hz, with a phone-style bounce at the top and bottom of every page.

Mouse-wheel scrolling in a browser moves the page in abrupt steps. This app turns each wheel
notch into an eased, momentum-based glide with acceleration when you scroll fast, and adds the
boundary bounce you already expect from a phone.

Free and open source. No account, no trial, no paid tier.

## What this fork changes

The original app felt jittery at high refresh rates. This fork rebuilds the timing path so it
doesn't, and adds the features people ask for first.

| | Before | Now |
|---|---|---|
| Frame pump | 8 ms (125 Hz), stalls up to 64 ms | 2 ms (500 Hz), 0 stalls over 540 frames |
| Wheel stream to the window | truncated whole pixels per frame | smoothed and paced to your display refresh |
| Distance accuracy | drift from rounding | exact (1199 px in, 1199 px out) |
| Boundaries | hard stop, partial scroll parked at the edge | phone-style rubber-band bounce |
| Arrow keys | unaffected | smoothed up/down/left/right |
| Debug logging | blocked the pump on disk I/O | written on its own thread |

Every number above comes from the built-in measurement mode, not from feel — see
[Verifying smoothness](#verifying-smoothness).

## Features

- Eased glides with acceleration on fast repeated notches
- **Boundary bounce** — spring-damped overscroll at the top and bottom, like iOS and Android
- **Refresh-rate aware** — the stream is paced to your actual display refresh (30–360 Hz)
- **Arrow-key smoothing** for up/down/left/right, with a short ramp so a tap steps once
- **Presets** — Default, iPhone, Opera and IE, each a complete tuning
- Per-app allow and block lists, Shift-scroll horizontal, Ctrl+wheel zoom passes through untouched
- Runs in the system tray, optional start with Windows

## Windows app

### Requirements

- Windows 10/11 (64-bit)
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) (free, one-time install, about 50 MB)

### Install

1. Turn off the browser's own smooth scrolling at `chrome://flags/#smooth-scrolling` (or
   `edge://flags/#smooth-scrolling`). Leaving it on smooths the scroll twice.
2. Download the latest `BrowserSmoothScroll_vX.Y.zip` from
   [Releases](https://github.com/DrGekoz/SmoothScroll/releases).
3. Extract the zip and run `BrowserSmoothScroll.exe`.

The app lives in the system tray, next to the clock. Right-click the tray icon to turn it on
or off, block an app, or open Settings. It starts with Windows by default.

Out of the box it smooths the wheel in every app, not only browsers. To limit it to Chrome and
Edge, untick **Enable for all apps by default** in Settings.

### Scrolling inactive windows

Enable **Scroll inactive windows when hovering over them** in Windows Settings >
Bluetooth & devices > Mouse (Windows 11), or Devices > Mouse (Windows 10).
This app does not enable that Windows setting for you.

### Settings

The six values, with their shipped defaults:

| Setting | Default | What it does |
|---|---|---|
| Step size | 100 px | Distance scrolled per wheel notch |
| Animation time | 400 ms | How long each glide lasts |
| Acceleration max | 3x | Ceiling for fast consecutive notches |
| Acceleration delta | 50 ms | How close two notches must be to count as fast |
| Pulse scale | 4x | Ratio of the glide's tail to its acceleration |
| Arrow key step size | 150 px | Speed of smoothed arrow-key scrolling |

Presets fill in all six at once and every value stays editable afterwards. **Boundary bounce**
can be switched off in the Profile section.

Ctrl + wheel (zoom) is passed through to the browser untouched.

### Uninstall

1. Right-click the tray icon, open Settings and untick **Auto start on login**, then exit the app.
2. Delete `BrowserSmoothScroll.exe`.
3. Optionally delete the settings folder `%APPDATA%\BrowserSmoothScroll`.

## Verifying smoothness

Smoothness is measurable, so this build ships the measurement:

```
BrowserSmoothScroll.exe --runtests                    # physics unit tests
BrowserSmoothScroll.exe --bounce                      # print the bounce spring trace
BrowserSmoothScroll.exe --selftest <log> --tick 2     # analyse a scroll session
BrowserSmoothScroll.exe --settings                    # open Settings directly
```

Turn on debug logging, scroll, then run `--selftest` against the newest file in
`%APPDATA%\BrowserSmoothScroll\logs`. You get frame intervals, stalls, step variance and a
0–100 smoothness score for the wheel stream the window actually received.

`BrowserSmoothScroll/tools/Measure-FrameStream.ps1` automates that loop: it starts the app,
injects a fixed 12-notch scroll, and reports the metrics.

## Browser extension

The extension runs the same scrolling model inside each page, so it cannot reach places where
extensions are not allowed, such as the PDF viewer, `chrome://` pages and the Web Store.

To load it from source, open `chrome://extensions`, turn on Developer mode, choose
**Load unpacked** and select the `SmoothScrollExtension` folder.

Do not run the Windows app and the extension at the same time; pick one.

## Build from source

```
dotnet publish BrowserSmoothScroll/BrowserSmoothScroll.csproj -c Release -r win-x64 \
  --self-contained false -p:PublishSingleFile=true -o publish/out
```

Release builds are produced by GitHub Actions from the tagged source
([workflow](.github/workflows/release.yml)).

## Credits

Fork of [kubi2811/SmoothScroll](https://github.com/kubi2811/SmoothScroll).

## License

[MIT](LICENSE)
