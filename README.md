# DeskCast

Streams your Windows desktop to a [verpixeld](https://github.com/Jan1503/verpixeld) LED wall: a whole monitor, an area of it, or one window, mouse pointer included.

![DeskCast while streaming](docs/deskcast-streaming.png)

DeskCast talks to the panels directly with [PixPlane](https://github.com/Jan1503/pixplane), the same library verpixeld uses: `PanelStreamer` for the 256×128 RP2350 + W6300 panels ([verpixeld-panel](https://github.com/Jan1503/verpixeld-panel)), `RgbStreamer` for verpixeld receivers (a Pi with a HUB75 wall). verpixeld can keep running: DeskCast switches its output off while it streams (Settings → *Output enabled*) and back on when you stop.

```
[ Windows PC ]                                        [ LED wall ]
DeskCast  ── UDP 7777, PixPlane (acks, pacing) ──────▶ panels / receivers
    │
    └──── HTTPS: pause / resume output ──────────────▶ verpixeld (keeps running, preview stays live)
```

## Features

- **Source:** a monitor, a rectangle you drag out on screen, or a window that DeskCast follows when it moves or resizes.
- **Fit:** *Fit* (black bars), *Fill* (crop) or *Stretch*.
- **Mouse pointer:** drawn into the stream at a size you choose, so it stays visible on a 128-pixel-high wall.
- **Picture:** frame rate (5–60 fps), brightness, gamma. Importing from verpixeld also takes over its gamma, contrast, white balance and seam correction.
- **Wall:** any number of panels and receivers placed on one virtual wall. Take them over from verpixeld, find them with a LAN scan, or add them by address.
- **Live view:** the preview shows exactly what the wall gets. Below it you see captured and sent fps, network rate, panel ack time and DeskCast's own CPU load, plus the same figures per panel.
- **Stays out of its own picture:** DeskCast's window and the area frame are hidden from the capture, so the wall never shows a hall of mirrors.
- **HDR desktops** are tone mapped with Windows' own *SDR content brightness*, so the wall looks like what you see.

![DeskCast ready, showing the wall layout](docs/deskcast-ready.png)

## Requirements

- Windows 10 2004 or newer (Windows 11 recommended), a GPU with Direct3D 11.
- .NET 10 SDK to build.
- [PixPlane](https://github.com/Jan1503/pixplane) cloned **next to** this repository:

```
RGB-Display/
  pixplane/       C# panel protocol library
  DesktopStreamer/  this repository (deskcast)
```

```powershell
git clone https://github.com/Jan1503/pixplane.git
git clone https://github.com/Jan1503/deskcast.git DesktopStreamer
cd DesktopStreamer
dotnet run -c Release
```

## Using it

1. **Wall.** Either link verpixeld (enter its address, for example `nas.local:5006`, then *Link*; with an empty panel list DeskCast takes over its panels right away), or use *Scan* / *Add* in the *Panels* card. Select a panel to change its position on the wall.
2. **Source.** Pick *Screen*, *Area* (then *Select area…*; Shift keeps the wall's shape, Enter takes the whole monitor) or *Window*.
3. **Start streaming.** If verpixeld is linked and *Pause verpixeld while streaming* is on, its output is paused first and resumed when you stop or close DeskCast. Without verpixeld, the wall goes black when you stop.

Settings are saved to `%APPDATA%\DeskCast\settings.json`.

| Option | Meaning |
|--------|---------|
| `--start` | Start streaming right away, for example from a shortcut in the Startup folder |
| `--config <file>` | Use another settings file, for a second wall or a test setup |

## How it works

**Capture.** DeskCast uses Desktop Duplication (`IDXGIOutput5::DuplicateOutput1`). Windows wakes the capture thread only when the screen or the mouse changed, so a still desktop costs almost nothing. A changed frame is cut to the wanted area on the GPU and shrunk there through a mip chain (a true area average). Only the small result, a few hundred pixels wide, comes back to the CPU, where it is fitted to the wall. On an HDR monitor the frame arrives as linear FP16 light. It is divided by the SDR white level and encoded to sRGB.

**Mouse pointer.** Desktop Duplication never puts the pointer into the picture. It reports the pointer's position and shape separately (colour, monochrome and masked shapes, including the inverting text cursor). DeskCast paints the pointer in itself, smoothed, with its hot spot at the right place and its size in wall pixels. A move of the mouse alone repaints only the pointer.

**Sending.** Every panel has its own sender thread. It sleeps until there is a new picture, waits for the panel's acknowledgement of the previous frame (`WaitReady`), then sends its part of the wall. PixPlane sends only the parts that changed. A still picture is handed over again once a second, so PixPlane can send its key frame and a panel that missed something recovers.

**verpixeld.** The link only uses the web API: `GET /api/walls`, `GET /api/settings/network`, `GET /api/settings/image-correction`, `GET /api/settings/seam`, `GET /api/settings/outputs` and `PUT /api/settings/output/enabled`. With several walls the calls go to `/wall/<id>/…`. verpixeld runs with a self-signed certificate on the LAN, so DeskCast accepts any certificate for the address you enter.

## CPU load

Measured on a 16-thread CPU with a 5120 × 2160 HDR monitor, streaming at 30 fps to test receivers on the same PC:

| Situation | DeskCast CPU (one core = 100 %) |
|-----------|---------------------------------|
| Still desktop | ~5 % |
| Full-motion video, RGB receiver | ~10 % |
| Full-motion video, one 14-bit panel plus one RGB receiver | ~70 % |

Capture, scaling and the UI cost about a tenth of a core. The rest on panels is PixPlane's pacing: on Windows it waits between datagrams by spinning, because a Windows timer only wakes about every 0.5 ms and the datagrams are 0.1–0.3 ms apart. On Linux PixPlane sleeps instead. The spinning only happens while changed data goes out, so a still picture costs nothing.

## Limits

- Window mode captures the window's part of the screen. Whatever covers the window covers it on the wall too.
- DRM-protected video (some streaming apps) shows black, as in any screen capture.
- Rotated (portrait) monitors are not supported yet.
- The pointer is the one Windows draws in hardware. Games that draw their own cursor show theirs as part of the picture.

## Why the pointer used to be missing

DeskCast 1.x captured with GDI (`CopyFromScreen`, `PrintWindow`). Neither ever contains the mouse pointer, so it never appeared on the wall. Desktop Duplication does not contain it either, but it reports the pointer's position and shape, and DeskCast 2 draws it in from those. Version 2 also dropped the old TPM2.NET path into verpixeld's *Network Stream Player*. Streaming straight to the panels with verpixeld paused gives the full panel colour depth, the seam correction and acknowledged frames.

## Project layout

```
Program.cs, AppSettings.cs     start-up, settings
Capture/                       Desktop Duplication, GPU scaling, pointer, monitors, windows
Streaming/                     capture loop + one sender per panel, verpixeld link
UI/                            main window, owner-drawn dark controls, area picker and frame
tests/                         unit tests (placement, scaling, pointer)
```

```powershell
dotnet test tests/DeskCast.Tests.csproj
```

## License

MIT, see `LICENSE`. Uses [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows) (MIT) for Direct3D 11 / DXGI.
