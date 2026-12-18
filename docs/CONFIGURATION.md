# Configuration

## Where settings come from

Each setting is resolved in this order, first match wins:

1. **Saved settings**: what you save on the settings page (`http://<tv-ip>:8793`). Stored on the TV, kept
   across restarts and reboots.
2. **`config.json`** inside the package: install-time values, for example filled in by the Apps2Samsung
   form or baked into your own build (copy `app/config.example.json` to `app/config.json`).
3. **Built-in defaults**, listed below.

`config.json` only provides the starting point: once a value is saved on the settings page, the saved
value is used. Invalid values in `config.json` are ignored one by one and the default is kept.

## Settings page

| Key | Default | Range | Meaning |
|---|---|---|---|
| `wledIp` | empty | IPv4 | WLED controller address. Nothing is sent until it is set. |
| `wledPort` | `21324` | 1–65535 | WLED UDP realtime port. |
| `ledCount` | `100` | 4–490 | LEDs on the strip. With an editor layout it follows the layout. |
| `outputEnabled` | `true` | | Lights on or off. Also toggled from the TV menu. |
| `layoutMode` | `standard` | `standard`, `custom` | Frame around the screen, or the layout uploaded from the editor. |
| `mapOffset` | `0` | 0 to LEDs − 1 | Position of the first LED, counted clockwise from the top-left corner. |
| `mapReverse` | `false` | | The strip runs counter-clockwise. |
| `manualSides` | `false` | | Set the LEDs per side instead of splitting them by aspect ratio. |
| `ledsTop`, `ledsRight`, `ledsBottom`, `ledsLeft` | `30`, `20`, `30`, `20` | 1–490 | Used with `manualSides`; must add up to `ledCount`. |
| `captureMethod` | `screen_video` | see below | Firmware capture path. |
| `targetFps` | `15` | 5–60 | Requested captures per second. The TV delivers about 15 new frames per second. |
| `interpolation` | `true` | | Blend between captured frames for smoother LEDs. |
| `outputFps` | `30` | 30 or 60 | LED update rate while interpolating. |
| `hdrMode` | `auto` | `auto`, `sdr`, `hdr`, `hlg` | Video format. `auto` asks the TV. |
| `alpha` | `0.5` | 0.05–1 | Responsiveness: lower is softer, higher is quicker. |
| `alphaFast` | `0.85` | 0.05–1 | Responsiveness on scene cuts (never below `alpha`). |
| `idleBehavior` | `release` | release / black | No picture: hand the strip back to WLED, or keep it black. |
| `releaseAfterMs` | `5000` | 1000–60000 | With `release`: keep the last colours this long first. Output off releases at once. |
| `saturation` | `1.25` | 0–3 | 1 is neutral. |
| `gain` | `1.0` | 0.1–2 | Brightness. |
| `gamma` | `1.15` | 1–3 | Higher values lift dark scenes. |
| `calRed`, `calGreen`, `calBlue` | `1.0` | 0–2 | **Colour calibration** per channel, applied at the output for every capture method. 1.0 = unchanged. Lower a channel to fix a tint (e.g. blue looking cyan → lower `calGreen`). |
| `calSat` | `1.0` | 0–3 | Saturation applied at the output, so the file/screenshot backend (RU7100) gets saturation too. 1.0 = unchanged. |
| `adaptiveGamma` | `false` | | Adapt the tone curve to each scene's brightness. |
| `black` | `18` | 0–60 | Below this level an LED is switched off. |
| `bars` | `true` | | Detect black bars at the sides and sample the picture inside them. |
| `barRows` | `true` | | Also detect black bars above and below. |
| `barThresh` | `18` | 17–40 | Luma level treated as a black bar. |
| `captureWidth`, `captureHeight` | `960`, `540` | even, up to 1280 × 720 | Size requested from the firmware. The normal paths return at most 720 × 576. |
| `precisePacing` | `true` | | Use a precise sleep between captures. |
| `punch` | `0` | 0–1 | Short brightness boost on hard cuts. |
| `pipeline` | `hyperhdr` | `hyperhdr`, `classic` | Colour processing. `hyperhdr`: linear-light mean, per-channel gamma, backlight floor and spring smoothing. `classic`: the v1.2.0 behaviour. |
| `mode` | `auto` | `auto`, `film`, `standard`, `game` | Spring profile for `hyperhdr`. `auto` uses `film` for DRM-protected apps (`ppi` source) and `standard` otherwise. |
| `hyperGamma` | `1.5` | 0.5–3 | Gamma of the `hyperhdr` pipeline. |
| `backlight` | `0.0039` | 0–0.1 | Minimum LED level (0–1) so the strip never goes fully dark. 0 = off. |

### Modes

| Mode | Stiffness | Damping | Blur sigma | Output rate |
|---|---|---|---|---|
| `film` | 60 | 16 | 0.030 | 50 Hz |
| `standard` | 150 | 26 | 0.015 | 50 Hz |
| `game` | 400 | 40 | 0.005 | 60 Hz |

### Classic-only settings

These keys only act with `pipeline=classic`; `hyperhdr` uses `backlight`, `calSat`, `hyperGamma` and the mode instead:
`black`, `saturation`, `whiteR`, `whiteG`, `whiteB`, `gamma`, `adaptiveGamma`, `alpha`, `alphaFast`, `punch`, `floor`, `spatial`, `interpolation`, `outputFps`.

With `hyperhdr`, `gain` and the stale fade act in linear light, so a brightness of 150 % looks about +20 %.

### Shadow chroma fade

Near black the TV's video plane does not centre chroma on 128 (U and V sit 1–3 codes off even at luma 16). In dark scenes that bias is most of the signal and shows up as a green or teal glow. Both pipelines therefore fade chroma to neutral below luma 18 and leave it untouched from luma 40 up, with a smooth curve in between. It has no setting. Credit: TizenAmbilight v9.

### Supervision

The service is declared `auto-restart="true"`, so the TV starts it again after a crash. Only one service process runs at a time (a lock file in the app's data folder). If the service starts more than 5 times within 10 minutes, it stays running but makes no capture calls for 10 minutes, then starts normally; during that cooldown the strip follows `idleBehavior` (`release`: nothing is sent and WLED shows its own preset; `black`: held black), `/api/status` reports `idle_reason` "crash cooldown", and opening TizenHalo on the TV ends it early. `/api/status` `supervision` shows the lock and the recent start count. It has no setting. Credit: TizenAmbilight v10.

### Capture methods

| `captureMethod` | Label | Notes |
|---|---|---|
| `screen_video` | Screen · video only | Default. Best measured result. |
| `screen_full` | Screen · full composition | Includes TV menus and overlays; lightest per call. |
| `main` | Video plane | Reliable but heavier per call. |
| `main_no_flip` | Video plane · no flip | The picture may come out mirrored. |
| `legacy_main`, `legacy_screen_video`, `legacy_no_flip` | Legacy · … | Older firmware library; slower. |

Measurements are in [TECHNICAL.md](TECHNICAL.md#capture-rate).

## Home Assistant API

`GET http://<tv-ip>:<port>/api/ha` returns a small JSON status for Home Assistant (REST sensor):

| Field | Meaning |
|---|---|
| `state` | `sending`, `holding` (last colours kept during a short gap), `released` (strip handed back to WLED), `blanked` (strip held black), `waiting` (no picture yet), `paused`. |
| `reason` | Why the service is in this state. |
| `source` | Active capture source. |
| `capture_fps` | Current captures per second. |
| `output_enabled` | `true` while ambilight output is on. |
| `brightness` | 10–200, equal to `gain` × 100. |
| `pipeline` | `hyperhdr` or `classic`. |
| `mode` | Selected mode: `auto`, `film`, `standard` or `game`. |
| `active_mode` | Mode in use right now (empty with `classic`). |
| `room_lux` | Smoothed room light from the TV's ambient sensor in lux, `-1` when unknown. |
| `wled_reachable` | `true` when the controller answered `GET /json/info` within the last polls, `false` after two failed polls in a row, `null` while unknown (no controller set, panel in standby, output off, first seconds). |
| `wled_live` | `true` while WLED itself reports realtime data (`"live": true`). |

`state` describes the capture side only: DRGB is UDP, so the service cannot see whether a packet arrived.
`sending` together with `wled_reachable: false` means the strip is not there (controller without power,
off the network, or on another address). An automation can use that to switch the controller's socket
on, or to raise a notification. The controller is polled every 10 s (every 4 s after a failure) on its
own thread; nothing is polled in standby, so a socket switched off on purpose with the TV is not an alarm.

`POST /api/ha` with a JSON body sets `output_enabled` (boolean), `brightness` (10–200), `mode` (`auto`, `film`, `standard`, `game`) and/or `pipeline` (`hyperhdr`, `classic`). All fields are optional.

- POST needs `Content-Type: application/json`.
- The request `Host` must be one of the TV's IPv4 addresses or `localhost`; hostnames are refused, and
  so is a reverse proxy or NAT that rewrites neither. The check follows the TV's current addresses, so a
  DHCP change or a service that started before the network was up needs no restart.
- A request has 5 s in total; at most 16 connections are served at once, further ones are closed.
- The API has no authentication: every device on the same network can read and change the settings.
  Keep the TV on a network you trust.
- `reason` is free text; do not match on it.
- The POST response reflects the saved settings; `state` updates on the next loop iteration.

## Using a HyperHDR layout

Open LED Studio, import the HyperHDR LED list (a JSON array of `{hmin,hmax,vmin,vmax}`), then Apply to TV.
Gaps such as a TV stand are kept.

## LED mapping

Look at the TV from the front. Count LEDs clockwise starting from the top-left corner: the LED where the
data cable enters the strip is LED 0 of the strip, and `mapOffset` is its position in that count. If
the strip continues counter-clockwise from there, enable `mapReverse`.

If the colors come out mirrored, toggle `mapReverse`; if they are shifted along the frame, adjust
`mapOffset`. For anything irregular, the layout editor is easier.

## Layout editor (LED Studio)

Open `http://<tv-ip>:8793/layout`. Draw the strip point by point with the pen as it is mounted: each
stretch between two points is a segment, either LEDs (with a count) or a connection that only carries the
cable, for example down to a TV stand. Choose which end is LED 0 and the direction. On the right, each LED
segment is a block docked to the TV edge it takes its color from: drag it along the edge or outwards to
another row, widen it, set its depth, several at once. **Overlaps** shows the pixels each segment samples.

**Live on strip** shows the drawing on the real strip while you edit (selected segment bright, LED 0
white) instead of the picture; it is off when you open the page and ends a few seconds after you switch it
off or leave. Nothing is saved until **Apply to TV**, which switches `layoutMode` to `custom`.

The editor also works offline: open `app/res/Layout.html` in a browser, then import the downloaded file
on the TV later.

### Layout file format

```json
{
  "schema": 1,
  "name": "My layout",
  "leds": [
    { "hmin": 0.00, "hmax": 0.05, "vmin": 0.92, "vmax": 1.00, "x": 0.02, "y": 1.30 }
  ]
}
```

- The array index is the physical LED address (LED 0 first).
- `hmin`, `hmax`, `vmin`, `vmax`: the picture rectangle the LED takes its color from, as fractions of
  the width and height (0 to 1).
- `x`, `y` (optional): where the LED is mounted, for the editor's preview only. `y` greater than 1 is
  below the screen.
- 4 to 490 LEDs. A plain HyperHDR LED array (without `schema` and `name`) is accepted on import.
- `studio` (optional): the LED Studio drawing, so the editor reopens the layout exactly. The TV keeps it but
  never reads it; it is dropped when it no longer describes the `leds` list, which always wins. Files
  without it are rebuilt into segments on import.

## Install-time keys (`config.json`)

Any key from the table above can go in `config.json`. These are only read from there:

| Key | Default | Meaning |
|---|---|---|
| `zoneCount` | `ledCount` | Fewer zones than LEDs leaves the extra LEDs black (for example LEDs hidden behind a stand). |
| `bandFrac` | `0.08` | Depth of the border band sampled for each zone, as a fraction of the picture. |
| `alphaCut` | `18` | Frame change above which `alphaFast` is used. |
| `spatial` | `0.5` | Blend between neighbouring zones (standard layout only). |
| `floor` | `0` | Minimum LED level, so the room never goes fully dark. |
| `staleMs`, `staleLevel` | `6000`, `0.35` | Dim to this level when the picture has not changed for this long. |
| `whiteR`, `whiteG`, `whiteB` | `1.0` | White balance per channel. |
| `wledTimeout` | `1` | Seconds after which WLED leaves realtime mode if packets stop. |
| `captureBackend` | `video_plane` | `ppi` forces the RGB point sampler independently of video capture; `file` uses the slower screenshot-to-PNG path. New TV/family combinations are experimental. |
| `probeEndpoint`, `statsIntervalSec` | empty, `5` | Optional diagnostics collector; see [TECHNICAL.md](TECHNICAL.md#diagnostics). |
| `controlUrl`, `enableLegacyControl` | empty, `false` | Optional development control channel. Off unless both are set. |

`ppiZones` controls the number of positions measured by the built-in RGB sampler, if available.
It is also kept compatible with TizenAmbilight's install form. With two hardware slots and a
20 ms settle time, 24 positions need at least 240 ms for a complete set, before other overhead.
Interpolated LED sends can run faster; they do not add measurements.

For an opt-in RGB test, the `rgb-55` [test profile](BUILD-PROFILES.md) forces the
sampler without a full-frame ABI. It has the same application DLL as the Q74T-5.5
profile; runtime compatibility on other TVs still needs an owner test.

Alternatively, in the Q74T profile, copy `app/config.example.json` to the ignored
`app/config.json`, retain your actual WLED/layout values and add `"captureBackend": "ppi"`.
Build and install that package. The choice is currently an install-time/developer setting,
not a persistent selector in the browser UI. It must be explicit on unknown full-frame ABIs;
the default `video_plane` still uses the Q74T native contract.
Package profiles constrain these settings: RGB-only cannot switch to video/file;
S84F exposes only the `main` full-frame method and requests up to 960×540. Native
ABI selection is package metadata, not an editable browser setting. When replacing
a profile, incompatible saved capture methods/requests are normalized while WLED
and layout values are retained. The sampler selects the first complete `ppi_ve`,
`ve`, or `cs_ve` triplet, in that order.
`/api/status` reports `capture_backend`, `rgb_api_family`, `rgb_api_symbols` and
`rgb_init_error`; the larger telemetry report retains the sampler condition and counters.
Availability of symbols is not proof of working measurements. See [native contracts](CAPTURE-CONTRACTS.md).

A few more developer-only keys are read in `app/src/Config.cs`.

## White limit (`whiteLimit`, `whiteLimitAirplay`)

HyperHDR pipeline only. A white or grey screen drives every LED channel to full, and on an RGBW strip
with WLED auto-white also the white LED. The limiter scales only the white part of each colour,
whiteness min/max, after gamma and saturation: the colour is multiplied by 1 - (1 - limit) * min/max, so
white ends at the limit, a fully saturated colour is unchanged, and a pastel gets darker while keeping its
hue and saturation. `whiteLimit` (0.2-1, default 0.7, 1 = off) applies normally;
`whiteLimitAirplay` (default 0.45) replaces it while an AirPlay cover is carried by the ppi sampler.
Saturation in this pipeline is `calSat` (the `saturation` key only affects the classic pipeline).
Home Assistant: `{"white_limit": 70, "white_limit_airplay": 45, "saturation": 130}` on `POST /api/ha`
(percent; 20-100, 20-100, 0-300).

## Vibrance (`vibrance`)

HyperHDR pipeline only, applied before the white limiter. Saturation about the max channel by
k = 1 + vibrance * (1 - s)^2 * max, with s = (max - min) / max. Pale, bright colours gain the most, colours
that are already saturated barely change (a pure colour not at all), dark tones stay calm and greys stay
neutral. Default 1.0, 0 = off, up to 3. Use it instead of a high `calSat`, which pushes every colour,
saturated ones included. Home Assistant: `{"vibrance": 100}` (percent, 0-300).

## Room light (`ambientMin`, `luxDark`, `luxBright`)

HyperHDR pipeline only. The service reads the TV's ambient colour sensor once a second through
`libavoc` (`avoc_get_color_sensor_info`: red/green/blue/white/IR ADC, lux, CCT; signature taken from the
firmware's `Tizen.TV.System.dll`) and smooths the lux value in log space (about 8 s). The strip's
brightness is multiplied by `ambientMin` (0.1-1, default 0.5, 1 = off) at or below `luxDark` (default
5 lx), by 1 at or above `luxBright` (default 150 lx), and by a smoothstep in log10(lux) between. Nothing on
the TV is changed. If the sensor is missing the factor stays 1. Status: `room_lux`, `room_lux_smoothed`,
`room_cct`, `tv_backlight` (picture backlight setting), `ambient_factor`, `tv_light_error`.
Home Assistant: `{"ambient_min": 50}` on `POST /api/ha`.

## AirPlay fallback (`ppiOnNotReady`)

During AirPlay the video plane can stay "not ready" (rc=-1) for the whole session, so the strip would
stay dark although a cover is on screen. With `ppiOnNotReady=airplay` (default) the service reads the
TV's AirPlay receiver (`http://127.0.0.1:7000/info`, binary plist, `statusFlags` bit `0x800` = session
active) every 2 s, and after 3 s of "not ready" during a session it hands the strip to the ppi_ve
hardware sampler. It returns to the video plane on the first real frame or when the session ends.
`off` disables this; `on` also applies it outside AirPlay (menus, home screen). Home Assistant can set
it with `{"ppi_on_not_ready": "off" | "airplay" | "on"}` (or `true`/`false`) on `POST /api/ha`.

Some senders do not set the session bit: Music Assistant streaming AirPlay 2 to the TV leaves
`statusFlags` at idle while the TV shows the cover. Home Assistant knows when that happens and can say so
with `{"airplay_hint": true}` on `POST /api/ha`, sent when the stream starts and refreshed at least every
3 minutes (a minute-ly time pattern is fine); `{"airplay_hint": false}` ends it at once. The hint is not
saved, expires on its own after 3 minutes, and is shown as `airplay_hint` in both status endpoints.

