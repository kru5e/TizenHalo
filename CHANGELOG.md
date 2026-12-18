# Changelog

## 1.3.7-kru5e (fork)

- AirPlay hint from Home Assistant: `POST /api/ha {"airplay_hint": true}` marks an AirPlay stream the
  TV's `/info` does not flag (Music Assistant's AirPlay 2 sender leaves `statusFlags` at idle). It counts
  as an active AirPlay session for the fallback and the AirPlay white limit, expires after 3 minutes
  unless refreshed, and `false` clears it. Not persisted. Status: `airplay_hint`.

## 1.3.6-kru5e (fork)

- Crash-storm guard ignores reinstalls: when the installed build changes (assembly write time), the start
  history is cleared, so several installs in a row no longer trigger the 10-minute cooldown.

## 1.3.5-kru5e (fork)

- White limiter keeps hue and saturation: the whole colour is scaled by 1 - (1 - limit) * min/max instead
  of cutting the white part, so a muted red stays muted instead of turning into a pure red.
- Vibrance (`vibrance`, default 1.0, 0 = off): saturation about the max channel by
  1 + vibrance * (1 - s)^2 * max. Pale, bright colours gain the most, saturated colours barely move, dark
  tones and greys stay calm. HA: `vibrance` in percent.

## 1.3.4-kru5e (fork)

- Room-light dimming (HyperHDR pipeline): reads the TV's own ambient colour sensor (lux and colour
  temperature, `avoc_get_color_sensor_info`, the sensor the TV's adaptive brightness uses), smooths it over
  a few seconds and scales the strip from `ambientMin` (default 0.5) at or below `luxDark` (5 lx) to full
  at or above `luxBright` (150 lx), log-linear between. Read-only; without a sensor nothing changes.
  `/api/status` shows `room_lux`, `room_lux_smoothed`, `room_cct`, `tv_backlight`, `ambient_factor`;
  `POST /api/ha` accepts `ambient_min` (percent) and reports `room_lux` and `ambient_factor`.

## 1.3.3-kru5e (fork)

- White limiter (HyperHDR pipeline): only the white part of each colour, min(R,G,B), is scaled, so white
  and grey screens get dimmer while saturated colours keep full brightness and pastels turn richer.
  `whiteLimit` (default 0.7) applies normally, `whiteLimitAirplay` (default 0.45) while an AirPlay cover
  is carried by the hardware sampler. `POST /api/ha` accepts `white_limit`, `white_limit_airplay` and
  `saturation` (calSat) in percent; `/api/status` shows the `white_limit` in effect.

## 1.3.2-kru5e (fork)

- AirPlay fallback: when the video plane keeps answering "not ready" (rc=-1) for 3 s while an AirPlay
  session is active on the TV, the ppi_ve hardware sampler carries the strip (as for DRM). The session is
  read from the TV's own AirPlay receiver (127.0.0.1:7000/info, statusFlags bit 0x800); menus and the home
  screen are not affected. Setting `ppiOnNotReady`: `airplay` (default), `off`, `on`; also settable via
  `POST /api/ha` as `ppi_on_not_ready`. Status shows `airplay_active`, `airplay_flags`, `ppi_reason`.

## 1.3.1-kru5e (fork)
- Shadow chroma fade from TizenAmbilight v9 (removes the green/teal cast in dark scenes).
- Self-heal from TizenAmbilight v10: the TV restarts the service after a crash; single instance; crash-storm cooldown (release or black per idleBehavior).
- A control-channel `pause` expires after 120 s without a reply from the control URL; `shutdown=1` is ignored in the first control body a process sees.
- `/api/status` adds `supervision`.

## 1.3.0-kru5e (fork)
- HyperHDR pipeline: linear-light mean, per-channel gamma, backlight floor, spring smoothing on a 50/60 Hz clock, anti-flicker.
- Position-based blur that works with custom layouts.
- Modes film, standard, game and auto.
- `/api/ha` controls `mode` and `pipeline` and reports `active_mode`.
- `pipeline=classic` keeps the v1.2.0 behaviour.
- Removed unused phase-1 keys (`settlingMs`, `settlingFastMs`, `antiFlickerStep`, `antiFlickerTimeoutMs`).

## 1.2.0-kru5e (fork)
- Hand the strip back to WLED after 5 s without a picture (`idleBehavior`, `releaseAfterMs`).
- Default changed: existing installs switch to `release`; set `idleBehavior` to `black` to keep the v1.1.3 behaviour.
- In release mode, shutdown and settings changes no longer blank the strip.
- `/api/ha` for Home Assistant.
- `/api/status` adds `idle_state`, `idle_reason`, `source`.
- S90D confirmed working with the 1.1.3 `s84f-90` package; 1.2.0 pending on-device test.

## 1.0.0 — 2026-10-26

First public release. Differences from [TizenAmbilight](https://github.com/RitwickVerma/TizenAmbilight):

**Platform**
- Targets 2020 Samsung TVs on Tizen 5.5 (32-bit ARM), with the native capture interface of this firmware
  family. Tested on a QE55Q74T, firmware T-NKMDEUC-2743.0.
- Seven selectable capture methods across the two capture libraries of this firmware, switchable at
  runtime. Default: `screen_video`, the best in measurements.

**Apps and settings**
- A menu app on the TV, next to the background service: status, QR code to the settings page and a
  lights on/off button.
- A settings page served by the TV on port 8793, saved on the TV and kept across reboots.
- An LED layout editor: generate a frame, draw extra segments (for example under a stand), move color
  zones, import HyperHDR layouts, work offline.
- `config.json` values (for example from an install form) become the first-run settings.

**Picture and output**
- Pacing on a monotonic clock with a fractional period, so the service never asks the firmware for bursts
  of captures it cannot serve.
- Smoothing scaled by the real time between frames on every capture path.
- Optional interpolated output at 30 or 60 Hz, on by default.
- The strip holds its last colors through short capture gaps (up to 1.1 s) before blanking.

**Known limitations**
- About 15 new frames per second, set by the firmware.
- Protected content is not captured, and the TV's color sampler fallback is not available on this firmware.
