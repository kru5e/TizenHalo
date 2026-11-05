# WLED Release, HyperHDR-style Tuning and Home Assistant — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** TizenHalo hands the WLED strip back to WLED after 5 s without a usable picture, offers HyperHDR-style smoothing and anti-flicker, and exposes a small `/api/ha` endpoint that Home Assistant uses to show and control the ambilight.

**Architecture:** New pure helpers (`ReleasePolicy`, `Smoothing`, `AntiFlicker`, `HaApi`) hold all decisions and are unit-tested on the host. The render loop in `Program.cs`/`Lifecycle.cs` only calls them. Settings go through the existing `LocalSettings` schema and the generic `data-setting` form in `Settings.html`. Home Assistant talks to `/api/ha` via RESTful YAML plus one template helper.

**Tech Stack:** C# (Tizen .NET `tizen90`, host tests `net8.0`), plain HTML/JS settings page, Home Assistant RESTful integration.

**Spec:** `docs/superpowers/specs/2026-11-05-wled-release-hyperhdr-tuning-ha-design.md`

## Global Constraints

- Never commit or push personal data: no LAN IPs, hostnames, DUIDs, certificates, `app/config.json`, `profiles.xml`, `*.p12`. Run `git diff --cached | grep -E '192\.168|100\.[0-9]+\.[0-9]+\.[0-9]+|\.p12|DUID'` before every commit; it must print nothing.
- Zero new NuGet dependencies in `app/`.
- Keep the namespace `TizenAmbilight` and the block-scoped `namespace { }` style used in `app/src`.
- Every new `app/src/*.cs` file that tests use must be added as `<Compile Include=...>` to `tests/LayoutTests.csproj`.
- Version: `app/tizen-manifest.xml` `version="1.2.0"` and `ServiceHeartbeat.Version = "tizenhalo-1.2.0-kru5e"`.
- New settings and defaults (exact): `idleBehavior` = `"release"` (`"release"` | `"black"`), `releaseAfterMs` = `5000` (1000–60000, integer), `settlingMs` = `0` (0–2000, integer, 0 = legacy alpha), `settlingFastMs` = `0` (0–500, integer), `antiFlickerStep` = `0` (0–20, integer, 0 = off), `antiFlickerTimeoutMs` = `250` (0–2000, integer).
- Release is immediate (no 5 s wait) when `outputEnabled` is false.
- Build and test command: `./build.sh s84f-90` (runs Python checks, host tests and builds the package). A run is green when it ends without a non-zero exit and prints no `FAIL`.
- Work on branch `feature/wled-release-ha` in `~/Downloads/TizenHalo`.

## File Structure

| File | Responsibility |
|---|---|
| `app/src/ReleasePolicy.cs` (new) | Pure decision: send / wait / hold last / release / blackout |
| `app/src/Smoothing.cs` (new) | Pure: settling time in ms → per-frame EMA alpha |
| `app/src/AntiFlicker.cs` (new) | Pure: hold small per-channel changes on a DRGB payload |
| `app/src/HaApi.cs` (new) | Pure: build `/api/ha` status JSON, map POST body to a settings patch |
| `app/src/LocalSettings.cs` | Defaults, ranges, validation for the six new keys |
| `app/src/Config.cs` | Read the new keys into `Config` |
| `app/src/Lifecycle.cs` | Idle handling via `ReleasePolicy`, last-payload hold, shutdown without blackout in release mode |
| `app/src/Program.cs` | Call sites: standby, output disabled, settings change, smoothing, anti-flicker, remember payload |
| `app/src/Telemetry.cs` | `idle_state`, `idle_reason`, `source` in live status |
| `app/src/SettingsServer.cs` | `GET/POST /api/ha` |
| `app/res/Settings.html` | Form fields for the new settings, brightness hint |
| `tests/ReleasePolicyTests.cs`, `tests/SmoothingTests.cs`, `tests/AntiFlickerTests.cs`, `tests/HaApiTests.cs` (new) | Host tests |
| `tests/Program.cs`, `tests/LayoutTests.csproj` | Register the tests |
| `docs/CONFIGURATION.md`, `docs/DEVICES.md`, `CHANGELOG.md` | Documentation |

---

### Task 0: Toolchain

**Files:** none

- [ ] **Step 1: Install the .NET 8 SDK**

Run: `brew install dotnet@8 && echo 'export PATH="/opt/homebrew/opt/dotnet@8/bin:$PATH"' >> ~/.zprofile && export PATH="/opt/homebrew/opt/dotnet@8/bin:$PATH" && dotnet --version`
Expected: a version starting with `8.`

- [ ] **Step 2: Baseline build and tests**

Run: `cd ~/Downloads/TizenHalo && ./build.sh s84f-90`
Expected: finishes with exit code 0, no `FAIL` lines, a package in `dist/`.

---

### Task 1: Release policy (pure)

**Files:**
- Create: `app/src/ReleasePolicy.cs`
- Create: `tests/ReleasePolicyTests.cs`
- Modify: `tests/Program.cs` (call `ReleasePolicyTests.Run();` next to `TraceTests.Run();`)
- Modify: `tests/LayoutTests.csproj` (add `<Compile Include="../app/src/ReleasePolicy.cs"/>`)

**Interfaces:**
- Produces: `enum IdleAction { Wait, HoldLast, Release, Blackout }`; `static IdleAction ReleasePolicy.Decide(bool outputEnabled, double msSinceGoodFrame, string idleBehavior, int releaseAfterMs, int blankAfterMs)` where `msSinceGoodFrame < 0` means "no frame yet"; `static string ReleasePolicy.StateName(IdleAction a)` → `"waiting" | "holding" | "released" | "blanked"`.

- [ ] **Step 1: Write the failing test**

```csharp
using System;
using TizenAmbilight;

static class ReleasePolicyTests
{
    static void Check(bool ok, string m) { if (!ok) throw new Exception(m); }
    public static void Run()
    {
        // release mode
        Check(ReleasePolicy.Decide(true, 100, "release", 5000, 1100) == IdleAction.HoldLast, "short gap holds last colours");
        Check(ReleasePolicy.Decide(true, 4999, "release", 5000, 1100) == IdleAction.HoldLast, "just before the limit still holds");
        Check(ReleasePolicy.Decide(true, 5000, "release", 5000, 1100) == IdleAction.Release, "at the limit the strip is released");
        Check(ReleasePolicy.Decide(true, -1, "release", 5000, 1100) == IdleAction.Release, "no frame yet: nothing to hold");
        Check(ReleasePolicy.Decide(false, 10, "release", 5000, 1100) == IdleAction.Release, "output off releases at once");
        // black mode (upstream behaviour)
        Check(ReleasePolicy.Decide(true, 1000, "black", 5000, 1100) == IdleAction.Wait, "black: wait before blanking");
        Check(ReleasePolicy.Decide(true, 1100, "black", 5000, 1100) == IdleAction.Blackout, "black: blank after blankAfterMs");
        Check(ReleasePolicy.Decide(true, -1, "black", 5000, 1100) == IdleAction.Wait, "black: never blank before a first frame");
        Check(ReleasePolicy.Decide(false, 10, "black", 5000, 1100) == IdleAction.Blackout, "black: output off blanks");
        Check(ReleasePolicy.StateName(IdleAction.Release) == "released", "state name");
        Console.WriteLine("PASS: release policy");
    }
}
```

- [ ] **Step 2: Register it and run to verify it fails**

Add `ReleasePolicyTests.Run();` after `TraceTests.Run();` in `tests/Program.cs` `Main`, and the `<Compile Include="../app/src/ReleasePolicy.cs"/>` line in `tests/LayoutTests.csproj`.
Run: `dotnet build tests/LayoutTests.csproj -c Release --nologo`
Expected: build error `The name 'ReleasePolicy' does not exist`.

- [ ] **Step 3: Implement**

```csharp
namespace TizenAmbilight
{
    public enum IdleAction { Wait, HoldLast, Release, Blackout }

    /// <summary>What to do while there is no usable picture. Pure, so it is tested on the host.
    /// "release" (fork default) hands the strip back to WLED: it keeps the last colours for
    /// releaseAfterMs so short gaps do not flash the WLED preset, then sends nothing, and WLED's
    /// realtime timeout restores its own state. "black" is upstream TizenHalo: blank and hold black.</summary>
    public static class ReleasePolicy
    {
        public static IdleAction Decide(bool outputEnabled, double msSinceGoodFrame, string idleBehavior,
                                        int releaseAfterMs, int blankAfterMs)
        {
            bool black = idleBehavior == "black";
            if (!outputEnabled) return black ? IdleAction.Blackout : IdleAction.Release;
            if (msSinceGoodFrame < 0) return black ? IdleAction.Wait : IdleAction.Release;
            if (black) return msSinceGoodFrame >= blankAfterMs ? IdleAction.Blackout : IdleAction.Wait;
            return msSinceGoodFrame >= releaseAfterMs ? IdleAction.Release : IdleAction.HoldLast;
        }

        public static string StateName(IdleAction a)
        {
            switch (a)
            {
                case IdleAction.HoldLast: return "holding";
                case IdleAction.Release: return "released";
                case IdleAction.Blackout: return "blanked";
                default: return "waiting";
            }
        }
    }
}
```

- [ ] **Step 4: Run tests**

Run: `dotnet build tests/LayoutTests.csproj -c Release --nologo && dotnet tests/bin/Release/net8.0/LayoutTests.dll`
Expected: output contains `PASS: release policy`, exit code 0.

- [ ] **Step 5: Commit**

```bash
git add app/src/ReleasePolicy.cs tests/ReleasePolicyTests.cs tests/Program.cs tests/LayoutTests.csproj
git commit -m "feat: add pure release policy for frame-less periods"
```

---

### Task 2: Settings schema and Config for the new keys

**Files:**
- Modify: `app/src/LocalSettings.cs` (`Defaults()`, `Ranges`, `Integers`, `MergeAndValidate`)
- Modify: `app/src/Config.cs` (fields + `ReadConfig`)
- Create: `tests/SettingsKeysTests.cs`; register in `tests/Program.cs` (no csproj change: `LocalSettings.cs` is already compiled)

**Interfaces:**
- Produces: `Config.IdleBehavior` (string), `Config.ReleaseAfterMs` (int), `Config.SettlingMs` (int), `Config.SettlingFastMs` (int), `Config.AntiFlickerStep` (int), `Config.AntiFlickerTimeoutMs` (int). Settings keys exactly as in Global Constraints.

- [ ] **Step 1: Write the failing test**

```csharp
using System;
using System.Collections.Generic;
using TizenAmbilight;

static class SettingsKeysTests
{
    static void Check(bool ok, string m) { if (!ok) throw new Exception(m); }
    static bool Rejects(Dictionary<string, object> patch)
    {
        try { LocalSettings.MergeAndValidate(LocalSettings.Defaults(), patch); return false; }
        catch (ArgumentException) { return true; }
    }
    public static void Run()
    {
        var d = LocalSettings.Defaults();
        Check((string)d["idleBehavior"] == "release", "idleBehavior defaults to release");
        Check(Convert.ToInt32(d["releaseAfterMs"]) == 5000, "releaseAfterMs defaults to 5000");
        Check(Convert.ToInt32(d["settlingMs"]) == 0 && Convert.ToInt32(d["settlingFastMs"]) == 0, "settling off by default");
        Check(Convert.ToInt32(d["antiFlickerStep"]) == 0 && Convert.ToInt32(d["antiFlickerTimeoutMs"]) == 250, "anti-flicker defaults");
        var ok = LocalSettings.MergeAndValidate(d, new Dictionary<string, object> {
            {"idleBehavior","black"},{"releaseAfterMs",8000d},{"settlingMs",150d},{"settlingFastMs",50d},
            {"antiFlickerStep",3d},{"antiFlickerTimeoutMs",500d}});
        Check((string)ok["idleBehavior"] == "black" && Convert.ToInt32(ok["settlingMs"]) == 150, "valid values are kept");
        Check(Rejects(new Dictionary<string, object> {{"idleBehavior","off"}}), "unknown idleBehavior rejected");
        Check(Rejects(new Dictionary<string, object> {{"releaseAfterMs",500d}}), "releaseAfterMs below 1000 rejected");
        Check(Rejects(new Dictionary<string, object> {{"settlingMs",2500d}}), "settlingMs above 2000 rejected");
        Check(Rejects(new Dictionary<string, object> {{"antiFlickerStep",1.5}}), "antiFlickerStep must be an integer");
        Console.WriteLine("PASS: new settings keys");
    }
}
```

- [ ] **Step 2: Register and run to verify it fails**

Add `SettingsKeysTests.Run();` after `ReleasePolicyTests.Run();` in `tests/Program.cs`.
Run: `dotnet build tests/LayoutTests.csproj -c Release --nologo && dotnet tests/bin/Release/net8.0/LayoutTests.dll`
Expected: FAIL with `KeyNotFoundException` for `idleBehavior`.

- [ ] **Step 3: Implement in `LocalSettings.cs`**

In `Defaults()`, change the last line `{"punch",0},{"enableLegacyControl",false}` to:

```csharp
                {"punch",0},{"enableLegacyControl",false},
                {"idleBehavior","release"},{"releaseAfterMs",5000},
                {"settlingMs",0},{"settlingFastMs",0},
                {"antiFlickerStep",0},{"antiFlickerTimeoutMs",250}
```

In `Ranges`, append after `{"punch",new[]{0d,1}}`:

```csharp
            ,{"releaseAfterMs",new[]{1000d,60000}},{"settlingMs",new[]{0d,2000}},{"settlingFastMs",new[]{0d,500}},
            {"antiFlickerStep",new[]{0d,20}},{"antiFlickerTimeoutMs",new[]{0d,2000}}
```

In `Integers`, add `"releaseAfterMs","settlingMs","settlingFastMs","antiFlickerStep","antiFlickerTimeoutMs"`.

In `MergeAndValidate`, add a branch before `else if(kv.Key=="captureMethod")`:

```csharp
                else if(kv.Key=="idleBehavior")
                {
                    string mode=kv.Value as string;
                    if(mode!="release"&&mode!="black") throw new ArgumentException("idleBehavior: use release or black");
                    next[kv.Key]=mode;
                }
```

- [ ] **Step 4: Implement in `Config.cs`**

Add fields to `sealed class Config` next to `public int WledTimeout;`:

```csharp
            public string IdleBehavior;      // "release" (fork default) or "black"
            public int ReleaseAfterMs;       // hold last colours this long before releasing to WLED
            public int SettlingMs;           // HyperHDR-style settling time; 0 = legacy alpha
            public int SettlingFastMs;       // settling time on scene cuts (frameDelta > AlphaCut)
            public int AntiFlickerStep;      // 0 = off
            public int AntiFlickerTimeoutMs;
```

In `ReadConfig`, next to `c.AlphaFast = PrefDouble("alphaFast", 0.75);` add:

```csharp
            c.IdleBehavior = PrefString("idleBehavior", "release") == "black" ? "black" : "release";
            c.ReleaseAfterMs = Math.Max(1000, Math.Min(60000, PrefInt("releaseAfterMs", 5000)));
            c.SettlingMs = Math.Max(0, Math.Min(2000, PrefInt("settlingMs", 0)));
            c.SettlingFastMs = Math.Max(0, Math.Min(500, PrefInt("settlingFastMs", 0)));
            c.AntiFlickerStep = Math.Max(0, Math.Min(20, PrefInt("antiFlickerStep", 0)));
            c.AntiFlickerTimeoutMs = Math.Max(0, Math.Min(2000, PrefInt("antiFlickerTimeoutMs", 250)));
```

- [ ] **Step 5: Run full build and tests**

Run: `./build.sh s84f-90`
Expected: `PASS: new settings keys`, exit code 0.

- [ ] **Step 6: Commit**

```bash
git add app/src/LocalSettings.cs app/src/Config.cs tests/SettingsKeysTests.cs tests/Program.cs
git commit -m "feat: settings for idle release, settling time and anti-flicker"
```

---

### Task 3: Wire the release policy into the render loop

**Files:**
- Modify: `app/src/Lifecycle.cs` (`OnShutdown`, `MaybeBlackout`, new `IdleStep`, `RememberPayload`, state fields)
- Modify: `app/src/Program.cs` (standby path ~line 424–430, output-disabled path ~line 384–393, settings-change path ~line 366–370, payload send ~line 1097–1103)

**Interfaces:**
- Consumes: `ReleasePolicy.Decide`, `ReleasePolicy.StateName`, `Config.IdleBehavior`, `Config.ReleaseAfterMs`.
- Produces: `static string Ambilight.IdleState` (`"sending" | "holding" | "released" | "blanked" | "waiting"`), `static string Ambilight.IdleReason`; `static void Ambilight.IdleStep(Config cfg, string reason)`; `static void Ambilight.RememberPayload(Config cfg, byte[] payload)`.

- [ ] **Step 1: Add state, `RememberPayload` and `IdleStep` to `Lifecycle.cs`**

Insert after the `BlackoutHoldMs` constant:

```csharp
        /// <summary>Fork: idle state for /api/status and /api/ha.</summary>
        public static volatile string IdleState = "waiting";
        public static volatile string IdleReason = "starting";
        static byte[] _lastPayload;
        static DateTime _lastHoldUtc = DateTime.MinValue;
        static bool _releasedLogged;
        /// <summary>Resend interval while holding the last colours: well under the 1 s DRGB timeout.</summary>
        const int HoldResendMs = 500;

        /// <summary>Remember the last frame sent, so it can be held through short gaps.</summary>
        static void RememberPayload(Config cfg, byte[] payload)
        {
            _lastPayload = payload;
            IdleState = "sending"; IdleReason = "picture"; _releasedLogged = false;
        }

        /// <summary>One frame-less iteration: decide via ReleasePolicy and act. Never throws.</summary>
        static void IdleStep(Config cfg, string reason)
        {
            if (!CanSend(cfg) && cfg.OutputEnabled) return;
            double age = _lastGoodFrameUtc == DateTime.MinValue ? -1 : (DateTime.UtcNow - _lastGoodFrameUtc).TotalMilliseconds;
            IdleAction a = ReleasePolicy.Decide(cfg.OutputEnabled, age, cfg.IdleBehavior, cfg.ReleaseAfterMs, BlankAfterNoFrameMs);
            IdleState = ReleasePolicy.StateName(a); IdleReason = reason;
            switch (a)
            {
                case IdleAction.Blackout:
                    HoldBlackout(cfg, reason + ": strip blanked, holding black (" + cfg.LedCount + " LEDs)");
                    break;
                case IdleAction.HoldLast:
                    if (_lastPayload == null) break;
                    if ((DateTime.UtcNow - _lastHoldUtc).TotalMilliseconds < HoldResendMs) break;
                    InterpolatedOutput.Stop();
                    _lastHoldUtc = DateTime.UtcNow;
                    WledOutput.Send(cfg.WledIp, cfg.WledPort, _lastPayload);
                    break;
                case IdleAction.Release:
                    InterpolatedOutput.Stop();
                    if (!_releasedLogged) { L("released strip to WLED: " + reason); _releasedLogged = true; }
                    break;
            }
        }
```

- [ ] **Step 2: Route `MaybeBlackout` through `IdleStep`**

Replace the body of `MaybeBlackout(Config cfg, Stats st)` with:

```csharp
        static void MaybeBlackout(Config cfg, Stats st)
        {
            IdleStep(cfg, "no usable frame");
        }
```

(Its seven call sites in `Program.cs` stay as they are.)

- [ ] **Step 3: Shutdown without blackout in release mode**

In `OnShutdown()`, after `if (c == null || !CanSend(c)) return;` insert:

```csharp
            if (c.IdleBehavior != "black")
            {
                L("shutdown: release mode, no blackout; WLED restores its own state after its timeout");
                try { VideoPlaneCapture.Shutdown(); } catch { }
                return;
            }
```

- [ ] **Step 4: Standby path in `Program.cs`**

Replace

```csharp
                        HoldBlackout(cfg, "panel on->standby: strip blanked, holding black (" +
                                          cfg.LedCount + " LEDs)");
```

with (black mode keeps the exact upstream behaviour, which blanks even before a first frame)

```csharp
                        if (cfg.IdleBehavior == "black")
                            HoldBlackout(cfg, "panel on->standby: strip blanked, holding black (" +
                                              cfg.LedCount + " LEDs)");
                        else IdleStep(cfg, "panel standby");
```

- [ ] **Step 5: Output-disabled path in `Program.cs`**

Replace

```csharp
                        if(cfg.HasWled&&(DateTime.UtcNow-_lastBlackoutUtc).TotalMilliseconds>=1000) {
                            WledOutput.SendBlackout(cfg.WledIp,cfg.WledPort,cfg.LedCount);
                            _lastBlackoutUtc=DateTime.UtcNow;
                        }
```

with

```csharp
                        if(cfg.IdleBehavior=="black"&&cfg.HasWled&&(DateTime.UtcNow-_lastBlackoutUtc).TotalMilliseconds>=1000) {
                            WledOutput.SendBlackout(cfg.WledIp,cfg.WledPort,cfg.LedCount);
                            _lastBlackoutUtc=DateTime.UtcNow;
                        }
                        IdleState="released"; IdleReason="output disabled";
```

- [ ] **Step 6: Settings-change path in `Program.cs`**

Replace

```csharp
                        if(previous.HasWled&&(previous.WledIp!=next.WledIp||previous.WledPort!=next.WledPort||
                                             previous.LedCount!=next.LedCount||!next.OutputEnabled))
                            WledOutput.SendBlackout(previous.WledIp,previous.WledPort,previous.LedCount);
```

with

```csharp
                        if(previous.IdleBehavior=="black"&&previous.HasWled&&(previous.WledIp!=next.WledIp||previous.WledPort!=next.WledPort||
                                             previous.LedCount!=next.LedCount||!next.OutputEnabled))
                            WledOutput.SendBlackout(previous.WledIp,previous.WledPort,previous.LedCount);
```

- [ ] **Step 7: Remember each sent payload**

Directly after `byte[] payload = WledOutput.BuildDrgbMapped(...);` (the statement ending `cfg.CalRedTo, cfg.CalGreenTo, cfg.CalBlueTo);`) insert:

```csharp
                        RememberPayload(cfg, payload);
```

- [ ] **Step 8: Build and test**

Run: `./build.sh s84f-90`
Expected: exit code 0, all `PASS` lines, no `FAIL`.

- [ ] **Step 9: Commit**

```bash
git add app/src/Lifecycle.cs app/src/Program.cs
git commit -m "feat: release the strip to WLED after releaseAfterMs without a picture"
```

---

### Task 4: HyperHDR-style settling time

**Files:**
- Create: `app/src/Smoothing.cs`
- Create: `tests/SmoothingTests.cs`; register in `tests/Program.cs`; add `<Compile Include="../app/src/Smoothing.cs"/>` to `tests/LayoutTests.csproj`
- Modify: `app/src/Program.cs` (smoothing block, the line `if (smoothDtSec > 0) useAlpha = 1.0 - Math.Pow(1.0 - useAlpha, smoothDtSec * 25.0);`)

**Interfaces:**
- Produces: `static double Smoothing.AlphaFor(double dtSec, int settlingMs)`: returns 1 for `settlingMs <= 0` or `dtSec <= 0`; otherwise `1 - exp(-dtSec / (settlingMs / 3000.0))`.

- [ ] **Step 1: Write the failing test**

```csharp
using System;
using TizenAmbilight;

static class SmoothingTests
{
    static void Check(bool ok, string m) { if (!ok) throw new Exception(m); }
    public static void Run()
    {
        Check(Smoothing.AlphaFor(0.04, 0) == 1.0, "0 ms settles instantly");
        Check(Smoothing.AlphaFor(0, 150) == 1.0, "no dt: no smoothing state to keep");
        // after exactly settlingMs, about 95 % of the step is reached
        double a = Smoothing.AlphaFor(0.150, 150);
        Check(Math.Abs(a - (1 - Math.Exp(-3))) < 1e-9, "150 ms in one step reaches 95 %");
        // same time constant at different frame rates: 6 steps of 25 ms == 1 step of 150 ms
        double rest = Math.Pow(1 - Smoothing.AlphaFor(0.025, 150), 6);
        Check(Math.Abs((1 - rest) - a) < 1e-9, "frame-rate independent");
        Check(Smoothing.AlphaFor(0.04, 2000) > 0 && Smoothing.AlphaFor(0.04, 2000) < 0.1, "long settling is gentle");
        Console.WriteLine("PASS: settling time");
    }
}
```

- [ ] **Step 2: Register and run to verify it fails**

Run: `dotnet build tests/LayoutTests.csproj -c Release --nologo`
Expected: build error `The name 'Smoothing' does not exist`.

- [ ] **Step 3: Implement `app/src/Smoothing.cs`**

```csharp
using System;

namespace TizenAmbilight
{
    /// <summary>HyperHDR-style "settling time": after settlingMs about 95 % of a colour step is
    /// reached (time constant = settlingMs / 3), independent of the capture frame rate.</summary>
    public static class Smoothing
    {
        public static double AlphaFor(double dtSec, int settlingMs)
        {
            if (settlingMs <= 0 || dtSec <= 0) return 1.0;
            double tauSec = settlingMs / 3000.0;
            return 1.0 - Math.Exp(-dtSec / tauSec);
        }
    }
}
```

- [ ] **Step 4: Use it in the render loop**

In `Program.cs`, replace

```csharp
                    if (smoothDtSec > 0) useAlpha = 1.0 - Math.Pow(1.0 - useAlpha, smoothDtSec * 25.0);
```

with

```csharp
                    if (cfg.SettlingMs > 0)
                        useAlpha = Smoothing.AlphaFor(smoothDtSec > 0 ? smoothDtSec : 0.04,
                                                      frameDelta > cfg.AlphaCut ? cfg.SettlingFastMs : cfg.SettlingMs);
                    else if (smoothDtSec > 0) useAlpha = 1.0 - Math.Pow(1.0 - useAlpha, smoothDtSec * 25.0);
```

- [ ] **Step 5: Build and test**

Run: `./build.sh s84f-90`
Expected: `PASS: settling time`, exit code 0.

- [ ] **Step 6: Commit**

```bash
git add app/src/Smoothing.cs tests/SmoothingTests.cs tests/Program.cs tests/LayoutTests.csproj app/src/Program.cs
git commit -m "feat: HyperHDR-style settling time for smoothing"
```

---

### Task 5: Anti-flicker filter

**Files:**
- Create: `app/src/AntiFlicker.cs`
- Create: `tests/AntiFlickerTests.cs`; register in `tests/Program.cs`; add `<Compile Include="../app/src/AntiFlicker.cs"/>` to `tests/LayoutTests.csproj`
- Modify: `app/src/Program.cs` (between `BuildDrgbMapped` and `RememberPayload`)

**Interfaces:**
- Produces: `sealed class AntiFlicker` with `byte[] Apply(byte[] payload, long nowMs, int step, int timeoutMs)`. Payload layout: byte 0 = protocol (2), byte 1 = timeout, then RGB triples. Returns a new array; `step <= 0` returns `payload` unchanged. Length changes reset the state.

- [ ] **Step 1: Write the failing test**

```csharp
using System;
using TizenAmbilight;

static class AntiFlickerTests
{
    static void Check(bool ok, string m) { if (!ok) throw new Exception(m); }
    public static void Run()
    {
        var f = new AntiFlicker();
        byte[] a = { 2, 1, 10, 10, 10 };
        Check(f.Apply(a, 0, 0, 250) == a, "step 0 is off");
        var first = f.Apply(a, 0, 2, 250);
        Check(first[2] == 10, "first frame passes");
        var jitter = f.Apply(new byte[] { 2, 1, 12, 9, 10 }, 40, 2, 250);
        Check(jitter[2] == 10 && jitter[3] == 10, "changes within step are held");
        var big = f.Apply(new byte[] { 2, 1, 40, 10, 10 }, 80, 2, 250);
        Check(big[2] == 40, "a real change passes at once");
        var slow1 = f.Apply(new byte[] { 2, 1, 41, 10, 10 }, 100, 2, 250);
        Check(slow1[2] == 40, "small drift held before timeout");
        var slow2 = f.Apply(new byte[] { 2, 1, 41, 10, 10 }, 400, 2, 250);
        Check(slow2[2] == 41, "small drift passes after timeout");
        Check(slow2[0] == 2 && slow2[1] == 1, "header bytes untouched");
        Console.WriteLine("PASS: anti-flicker");
    }
}
```

- [ ] **Step 2: Register and run to verify it fails**

Run: `dotnet build tests/LayoutTests.csproj -c Release --nologo`
Expected: build error `The type or namespace name 'AntiFlicker' could not be found`.

- [ ] **Step 3: Implement `app/src/AntiFlicker.cs`**

```csharp
using System;

namespace TizenAmbilight
{
    /// <summary>HyperHDR-style anti-flickering on the final 8-bit DRGB payload: a channel that moves
    /// by at most `step` levels keeps its previous value until `timeoutMs` has passed since it last
    /// changed. Kills ±1–2 level shimmer in dark scenes without slowing real changes.</summary>
    public sealed class AntiFlicker
    {
        byte[] _out;
        long[] _changedMs;

        public byte[] Apply(byte[] payload, long nowMs, int step, int timeoutMs)
        {
            if (step <= 0 || payload == null || payload.Length < 3) return payload;
            if (_out == null || _out.Length != payload.Length)
            {
                _out = (byte[])payload.Clone();
                _changedMs = new long[payload.Length];
                for (int i = 0; i < _changedMs.Length; i++) _changedMs[i] = nowMs;
                return (byte[])_out.Clone();
            }
            _out[0] = payload[0]; _out[1] = payload[1];
            for (int i = 2; i < payload.Length; i++)
            {
                int diff = Math.Abs(payload[i] - _out[i]);
                if (diff == 0) continue;
                if (diff > step || nowMs - _changedMs[i] >= timeoutMs)
                {
                    _out[i] = payload[i];
                    _changedMs[i] = nowMs;
                }
            }
            return (byte[])_out.Clone();
        }
    }
}
```

- [ ] **Step 4: Use it in the render loop**

In `Program.cs`, inside `static partial class Ambilight` near the other statics (after `_uiStartRequested`), add:

```csharp
        static readonly AntiFlicker _antiFlicker = new AntiFlicker();
```

Directly after the `byte[] payload = WledOutput.BuildDrgbMapped(...);` statement and before `RememberPayload(cfg, payload);` insert:

```csharp
                        payload = _antiFlicker.Apply(payload, (long)paceClock.Elapsed.TotalMilliseconds,
                                                     cfg.AntiFlickerStep, cfg.AntiFlickerTimeoutMs);
```

- [ ] **Step 5: Build and test**

Run: `./build.sh s84f-90`
Expected: `PASS: anti-flicker`, exit code 0.

- [ ] **Step 6: Commit**

```bash
git add app/src/AntiFlicker.cs tests/AntiFlickerTests.cs tests/Program.cs tests/LayoutTests.csproj app/src/Program.cs
git commit -m "feat: HyperHDR-style anti-flicker filter"
```

---

### Task 6: `/api/ha` endpoint and live status

**Files:**
- Create: `app/src/HaApi.cs`
- Create: `tests/HaApiTests.cs`; register in `tests/Program.cs`; add `<Compile Include="../app/src/HaApi.cs"/>` to `tests/LayoutTests.csproj`
- Modify: `app/src/Telemetry.cs` (LiveStatus dictionary)
- Modify: `app/src/SettingsServer.cs` (routes)

**Interfaces:**
- Consumes: `Ambilight.IdleState`, `Ambilight.IdleReason` (Task 3), `LocalSettings.Snapshot()`, `LocalSettings.LiveStatus`, `LocalSettings.Save`.
- Produces: `static Dictionary<string,object> HaApi.Status(Dictionary<string,object> live, Dictionary<string,object> settings)`; `static Dictionary<string,object> HaApi.ToPatch(Dictionary<string,object> body)` (throws `ArgumentException` on bad input). Live status keys `idle_state`, `idle_reason`, `source`.

- [ ] **Step 1: Write the failing test**

```csharp
using System;
using System.Collections.Generic;
using TizenAmbilight;

static class HaApiTests
{
    static void Check(bool ok, string m) { if (!ok) throw new Exception(m); }
    public static void Run()
    {
        var live = new Dictionary<string, object> { {"idle_state","sending"},{"idle_reason","picture"},{"source","video_plane"},{"fps",21.4} };
        var settings = new Dictionary<string, object> { {"outputEnabled",true},{"gain",0.8} };
        var s = HaApi.Status(live, settings);
        Check((string)s["state"] == "sending" && (string)s["source"] == "video_plane", "state and source");
        Check(Convert.ToInt32(s["brightness"]) == 80 && (bool)s["output_enabled"], "brightness from gain");
        Check(Math.Abs(Convert.ToDouble(s["capture_fps"]) - 21.4) < 1e-9, "fps");
        var empty = HaApi.Status(new Dictionary<string, object>(), settings);
        Check((string)empty["state"] == "waiting" && (string)empty["source"] == "none", "defaults before the loop reports");
        var p = HaApi.ToPatch(new Dictionary<string, object> { {"output_enabled",false},{"brightness",150d} });
        Check((bool)p["outputEnabled"] == false && Math.Abs((double)p["gain"] - 1.5) < 1e-9, "patch mapping");
        bool threw = false; try { HaApi.ToPatch(new Dictionary<string, object> { {"brightness",5d} }); } catch (ArgumentException) { threw = true; }
        Check(threw, "brightness below 10 rejected");
        threw = false; try { HaApi.ToPatch(new Dictionary<string, object> { {"colour","red"} }); } catch (ArgumentException) { threw = true; }
        Check(threw, "unknown keys rejected");
        Console.WriteLine("PASS: ha api");
    }
}
```

- [ ] **Step 2: Register and run to verify it fails**

Run: `dotnet build tests/LayoutTests.csproj -c Release --nologo`
Expected: build error `The name 'HaApi' does not exist`.

- [ ] **Step 3: Implement `app/src/HaApi.cs`**

```csharp
using System;
using System.Collections.Generic;
using System.Globalization;

namespace TizenAmbilight
{
    /// <summary>Stable, small contract for Home Assistant. Kept apart from /api/status so diagnostic
    /// changes never break the HA configuration.</summary>
    public static class HaApi
    {
        static object Get(Dictionary<string, object> d, string k, object dflt)
        { object v; return d != null && d.TryGetValue(k, out v) && v != null ? v : dflt; }

        public static Dictionary<string, object> Status(Dictionary<string, object> live, Dictionary<string, object> settings)
        {
            double gain = Convert.ToDouble(Get(settings, "gain", 1.0), CultureInfo.InvariantCulture);
            return new Dictionary<string, object> {
                {"state", Convert.ToString(Get(live, "idle_state", "waiting"), CultureInfo.InvariantCulture)},
                {"reason", Convert.ToString(Get(live, "idle_reason", ""), CultureInfo.InvariantCulture)},
                {"source", Convert.ToString(Get(live, "source", "none"), CultureInfo.InvariantCulture)},
                {"capture_fps", Math.Round(Convert.ToDouble(Get(live, "fps", 0.0), CultureInfo.InvariantCulture), 1)},
                {"output_enabled", Convert.ToBoolean(Get(settings, "outputEnabled", true), CultureInfo.InvariantCulture)},
                {"brightness", (int)Math.Round(gain * 100)}
            };
        }

        public static Dictionary<string, object> ToPatch(Dictionary<string, object> body)
        {
            if (body == null || body.Count == 0) throw new ArgumentException("Send output_enabled and/or brightness");
            var patch = new Dictionary<string, object>();
            foreach (var kv in body)
            {
                if (kv.Key == "output_enabled")
                {
                    if (!(kv.Value is bool)) throw new ArgumentException("output_enabled: true or false");
                    patch["outputEnabled"] = kv.Value;
                }
                else if (kv.Key == "brightness")
                {
                    if (kv.Value is string || kv.Value is bool || kv.Value == null) throw new ArgumentException("brightness: number required");
                    double b = Convert.ToDouble(kv.Value, CultureInfo.InvariantCulture);
                    if (double.IsNaN(b) || b < 10 || b > 200) throw new ArgumentException("brightness: 10 to 200");
                    patch["gain"] = b / 100.0;
                }
                else throw new ArgumentException("Unknown field: " + kv.Key);
            }
            return patch;
        }
    }
}
```

- [ ] **Step 4: Add live status fields in `Telemetry.cs`**

In the `LocalSettings.LiveStatus=new Dictionary<string,object> {` initializer, after `{"capture_method_error",VideoPlaneCapture.SelectionError}` add:

```csharp
                ,{"idle_state",IdleState},{"idle_reason",IdleReason},
                {"source",IdleState=="sending"?(cfg.CaptureBackend==PpiCapture.BackendName||_ppiAuto?"ppi":"video_plane"):"none"}
```

- [ ] **Step 5: Add routes in `SettingsServer.cs`**

After the `GET /api/status` block insert:

```csharp
                    if(request[0]=="GET"&&path=="/api/ha")
                    { Reply(stream,200,Json.ToJson(HaApi.Status(LocalSettings.LiveStatus,LocalSettings.Snapshot()))); return; }
```

Extend the POST condition to `path=="/api/settings"||path=="/api/layout"||path=="/api/preview"||path=="/api/ha"`, and inside it, before `if(path=="/api/layout") {`, insert:

```csharp
                        if(path=="/api/ha") {
                            LocalSettings.Save(HaApi.ToPatch(ConfigFile.ParseDocument(json) as Dictionary<string,object>));
                            Reply(stream,200,Json.ToJson(HaApi.Status(LocalSettings.LiveStatus,LocalSettings.Snapshot())));return;
                        }
```

- [ ] **Step 6: Build and test**

Run: `./build.sh s84f-90`
Expected: `PASS: ha api`, exit code 0.

- [ ] **Step 7: Commit**

```bash
git add app/src/HaApi.cs tests/HaApiTests.cs tests/Program.cs tests/LayoutTests.csproj app/src/Telemetry.cs app/src/SettingsServer.cs
git commit -m "feat: /api/ha endpoint and idle state in live status"
```

---

### Task 7: Settings page fields, docs, version

**Files:**
- Modify: `app/res/Settings.html`
- Modify: `docs/CONFIGURATION.md`, `docs/DEVICES.md`, `CHANGELOG.md`
- Modify: `app/tizen-manifest.xml` (`version="1.2.0"`), `app/src/ServiceHeartbeat.cs` (`Version = "tizenhalo-1.2.0-kru5e"`)

- [ ] **Step 1: Settings fields**

In `app/res/Settings.html`, directly after the `</label>` that closes the `data-setting="alpha"` label, insert:

```html
<label>When there is no picture<select data-setting="idleBehavior"><option value="release">Hand the strip back to WLED</option><option value="black">Keep the strip black</option></select><small>Hand back: WLED shows its own preset again after the delay below.</small></label><label>Hand back after (ms)<input data-setting="releaseAfterMs" type="number" min="1000" max="60000" step="500"><small>The last colours stay this long, so short gaps do not flash the preset.</small></label><label>Settling time (ms)<input data-setting="settlingMs" type="number" min="0" max="2000" step="10"><small>Like HyperHDR: time to reach a new colour. 0 uses Responsiveness instead.</small></label><label>Settling time on scene cuts (ms)<input data-setting="settlingFastMs" type="number" min="0" max="500" step="10"></label><label>Anti-flicker step<input data-setting="antiFlickerStep" type="number" min="0" max="20" step="1"><small>Like HyperHDR: ignores changes of up to this many levels. 0 = off.</small></label><label>Anti-flicker timeout (ms)<input data-setting="antiFlickerTimeoutMs" type="number" min="0" max="2000" step="50"></label>
```

Change `<label>Brightness <output></output><input data-setting="gain" type="range" min="0.1" max="2" step="0.05"></label>` to:

```html
<label>Brightness <output></output><input data-setting="gain" type="range" min="0.1" max="2" step="0.05"><small>Ambilight brightness. In WLED turn on Sync Interfaces → Realtime → "Force max brightness", otherwise WLED's own brightness also scales it.</small></label>
```

- [ ] **Step 2: Docs**

Add six rows to the settings table in `docs/CONFIGURATION.md` (same format as the existing `alpha` row):

```markdown
| `idleBehavior` | `release` | release / black | No picture: hand the strip back to WLED, or keep it black. |
| `releaseAfterMs` | `5000` | 1000–60000 | With `release`: keep the last colours this long first. Output off releases at once. |
| `settlingMs` | `0` | 0–2000 | HyperHDR-style settling time. 0 = use `alpha`. |
| `settlingFastMs` | `0` | 0–500 | Settling time on scene cuts (used when `settlingMs` > 0). |
| `antiFlickerStep` | `0` | 0–20 | Hold channel changes up to this many levels. 0 = off. |
| `antiFlickerTimeoutMs` | `250` | 0–2000 | After this long a small change is applied anyway. |
```

Add a section `## Home Assistant API` to `docs/CONFIGURATION.md` describing `GET /api/ha` (fields `state`, `reason`, `source`, `capture_fps`, `output_enabled`, `brightness` 10–200) and `POST /api/ha` (`output_enabled`, `brightness`).

Add to `docs/DEVICES.md` a row: `Samsung S90D (2024 OLED), Tizen 9.0 | s84f-90 | Working: video plane 960x540, ~21 fps capture, 30 Hz output, 0 failures (2026-11-05)`.

Add to `CHANGELOG.md` at the top:

```markdown
## 1.2.0-kru5e (fork)
- Hand the strip back to WLED after 5 s without a picture (`idleBehavior`, `releaseAfterMs`).
- HyperHDR-style settling time and anti-flicker.
- `/api/ha` for Home Assistant.
- S90D confirmed working with the `s84f-90` package.
```

- [ ] **Step 3: Version**

Set `version="1.2.0"` in `app/tizen-manifest.xml` and `public const string Version = "tizenhalo-1.2.0-kru5e";` in `app/src/ServiceHeartbeat.cs`.

- [ ] **Step 4: Build, test, privacy check**

Run: `./build.sh s84f-90 && git add -A && git diff --cached | grep -E '192\.168|100\.[0-9]+\.[0-9]+\.[0-9]+|\.p12|DUID' ; echo "privacy-check-exit=$?"`
Expected: build exit 0, and `privacy-check-exit=1` (grep found nothing).

- [ ] **Step 5: Commit**

```bash
git commit -m "feat: settings page fields, docs and version 1.2.0 for the fork"
```

---

### Task 8: Install on the TV and verify

**Files:** none in the repo (device notes go into `docs/DEVICES.md` in Step 6 only if results differ from Task 7)

- [ ] **Step 1: Sign and install**

Run:
```bash
cp dist/TizenHalo-*-s84f-90.tpk /tmp/halo.tpk 2>/dev/null || cp dist/*.tpk /tmp/halo.tpk
~/tizen-studio/tools/ide/bin/tizen package -t tpk -s <your-signing-profile> -- /tmp/halo.tpk
~/tizen-studio/tools/sdb connect <TV-IP>:26101
~/tizen-studio/tools/ide/bin/tizen install -n /tmp/halo.tpk -s <TV-IP>:26101
~/tizen-studio/tools/ide/bin/tizen run -p io.github.tenda96.TizenHalo.Service -s <TV-IP>:26101
```
(`<TV-IP>` from the local memory note; never write it into the repo.)
Expected: `Tizen application is successfully installed.`; `GET http://<TV-IP>:8793/api/status` shows `"version":"tizenhalo-1.2.0-kru5e"` and the layout is still `the imported HyperHDR layout` with 240 LEDs.

- [ ] **Step 2: Video playing**

With a video playing: `curl -s http://<TV-IP>:8793/api/ha` → `"state":"sending","source":"video_plane"`; WLED `/json/info` → `"live":true`.

- [ ] **Step 3: Home screen**

Go to the home screen. Poll `/api/ha` and WLED `/json/info` every second for 10 s.
Expected: `"holding"` for about 5 s, then `"released"`; WLED `"live":false` within about 7 s and showing its preset.

- [ ] **Step 4: Output off from HA contract**

`curl -s -X POST -H 'Content-Type: application/json' -d '{"output_enabled":false}' http://<TV-IP>:8793/api/ha` → `"state":"released"` within 1 s, WLED `"live":false` within about 2 s. Then send `{"output_enabled":true}` and check `"sending"` again.

- [ ] **Step 5: Netflix and letterbox (with the user)**

Ask the user to play Netflix: expect `"source":"ppi"`. Ask for a 2.39:1 film: top/bottom LEDs follow the picture.

- [ ] **Step 6: Uninstall the old apps (after the user's OK)**

```bash
~/tizen-studio/tools/ide/bin/tizen uninstall -p dev.ritwickverma.TizenAmbilight -s <TV-IP>:26101
~/tizen-studio/tools/ide/bin/tizen uninstall -p io.gh.duckieonquacks.TizenGlow -s <TV-IP>:26101
```

---

### Task 9: Home Assistant entities (with the user's approval at each save)

**Files:** none in the repo.

- [ ] **Step 1: Read the HA references**

Call `ha_get_skill_guide(file='references/yaml-only-integrations.md')` and `ha_get_skill_guide(file='references/helper-selection.md')` and follow them for how to write YAML on this instance.

- [ ] **Step 2: Show the user this YAML and wait for OK**

```yaml
rest:
  - resource: http://<TV-IP>:8793/api/ha
    scan_interval: 5
    timeout: 3
    sensor:
      - name: Ambilight Status
        unique_id: tizenhalo_ambilight_status
        value_template: "{{ value_json.state }}"
        json_attributes: [reason, source, capture_fps, output_enabled, brightness]
switch:
  - platform: rest
    name: Ambilight
    unique_id: tizenhalo_ambilight_switch
    resource: http://<TV-IP>:8793/api/ha
    body_on: '{"output_enabled": true}'
    body_off: '{"output_enabled": false}'
    is_on_template: "{{ value_json.output_enabled }}"
    headers:
      Content-Type: application/json
rest_command:
  ambilight_set:
    url: http://<TV-IP>:8793/api/ha
    method: POST
    content_type: application/json
    payload: '{"brightness": {{ brightness | int }}}'
```

(The `rest:` block supports only sensors; the switch is the separate RESTful Switch platform, which reads its state with a GET on the same resource.) Run `check_config` before reloading.

- [ ] **Step 3: Apply via managed YAML editing, check config, reload**

As described in the reference from Step 1. Expected: `sensor.ambilight_status` and `switch.ambilight` exist and show the live state.

- [ ] **Step 4: Brightness helper (UI template helper, after OK)**

Template helper of type Number: name `Ambilight Helligkeit`, min 10, max 200, step 5, state `{{ state_attr('sensor.ambilight_status','brightness') | int(100) }}`, set value action `rest_command.ambilight_set` with `brightness: "{{ value }}"`. Expected: moving it changes the strip brightness within a few seconds.

- [ ] **Step 5: Report to the user**

Summarise which entities exist and whether the existing automations need changes (decide together; do not edit them without OK).

---

### Task 10: Push the branch

- [ ] **Step 1: Privacy check over the whole branch**

Run: `git diff main...HEAD | grep -E '192\.168|100\.[0-9]+\.[0-9]+\.[0-9]+|\.p12|DUID'; echo "exit=$?"`. Also grep for your own personal identifiers from a local, git-excluded list.
Expected: `exit=1`.

- [ ] **Step 2: Push**

Run: `git push -u origin feature/wled-release-ha`
Expected: branch visible on `kru5e/TizenHalo`.
