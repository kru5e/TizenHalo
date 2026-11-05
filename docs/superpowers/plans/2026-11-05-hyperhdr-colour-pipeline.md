# HyperHDR Colour Pipeline, Position Blur and Modes — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A switchable `hyperhdr` pipeline: linear-light zone mean, per-channel gamma 1.5, backlight floor, position-based blur across LEDs, spring smoothing on its own output clock with anti-flicker, and modes film/standard/game/auto — controllable from the settings page and Home Assistant.

**Architecture:** New pure units (`HyperColor`, `LinearZones` + `ZoneLayout.ExtractLinear`, `PositionBlur`, `SpringState`, `ModeProfile`) are host-tested. A new output thread `SpringOutput` (modelled on `InterpolatedOutput`) runs the springs and sends DRGB. `Program.cs` branches at the smooth stage on `cfg.Pipeline`; `classic` keeps the v1.2.0 path byte-for-byte.

**Tech Stack:** C# (Tizen .NET `tizen90`; host tests `net8.0`), HTML/JS settings page, Home Assistant template helper.

**Spec:** `docs/superpowers/specs/2026-11-05-hyperhdr-colour-pipeline-design.md`

## Global Constraints

- Never commit personal data (LAN IPs, hostnames, DUIDs, certificates, `app/config.json`, `profiles.xml`, `*.p12`). Before every commit: `git diff --cached | grep -E '192\.168\.[0-9]+\.[0-9]+|100\.[0-9]+\.[0-9]+\.[0-9]+'` must print nothing.
- Zero new NuGet dependencies in `app/`. Namespace `TizenAmbilight`, block-scoped `namespace { }`.
- Every new `app/src/*.cs` used by tests is added as `<Compile Include="../app/src/<File>.cs"/>` to `tests/LayoutTests.csproj`; every new test class's `Run()` is called in `tests/Program.cs` `Main` after the last existing `Run()` call.
- Settings (exact): `pipeline` = `"hyperhdr"` (`"hyperhdr"`|`"classic"`); `mode` = `"auto"` (`"auto"`|`"film"`|`"standard"`|`"game"`); `hyperGamma` = `1.5` (0.5–3.0); `backlight` = `0.0039` (0–0.1).
- Removed settings: `settlingMs`, `settlingFastMs`, `antiFlickerStep`, `antiFlickerTimeoutMs` — must be dropped from saved settings on load without discarding the other saved values.
- Modes (exact): film = stiffness 60, damping 16, sigma 0.030, 50 Hz; standard = 150, 26, 0.015, 50 Hz; game = 400, 40, 0.005, 60 Hz; auto = film when the active source is `ppi`, else standard; unknown → standard.
- Spring step (exact, dt ms clamped 0.001–100): `acc = k*(target-cur) - d*vel; vel += acc*dt/1000; cur += vel*dt/1000`; outside `[backlight,1]` → `vel=0`, clamp; snap when all `|target-cur| < 0.000137` and `|vel| < 0.0005`. Anti-flicker: per LED, replace sent value when `max_channel |cur-sent|*255 > 0.49`.
- `pipeline=classic` must behave exactly as v1.2.0. Phase-1 release behaviour (hold `releaseAfterMs`, then silence) must be unchanged in both pipelines.
- Version: `app/tizen-manifest.xml` `version="1.3.0"`, `ServiceHeartbeat.Version = "tizenhalo-1.3.0-kru5e"`.
- Commits end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Branch `feature/hyperhdr-pipeline`. Do not push.
- Build/test: `export PATH="/opt/homebrew/opt/dotnet@8/bin:$PATH" DOTNET_ROOT="/opt/homebrew/opt/dotnet@8/libexec"; ./build.sh s84f-90` → exit 0, no `FAIL`. Focused: `dotnet build tests/LayoutTests.csproj -c Release --nologo && dotnet tests/bin/Release/net8.0/LayoutTests.dll`.

**Plan ruling vs spec §3 (HDR):** a per-pixel PQ linearisation was measured upstream at ~4× frame-rate loss (comment in `ZoneEngine.ExtractYuv`). For HDR (`cfg.Hdr == true`) the hyperhdr pipeline therefore uses the existing per-zone `ExtractYuv` result (already PQ-decoded and tone-mapped to SDR) and linearises it with `SrgbToLinear16`, exactly like the ppi path. Task 8 updates the spec text to say so.

## File Structure

| File | Responsibility |
|---|---|
| `app/src/HyperColor.cs` (new) | sRGB↔linear tables, gamma, backlight, linear calibration chain |
| `app/src/LinearZones.cs` (new) | float RGB per zone container |
| `app/src/ZoneEngine.cs` | new `ExtractLinear` next to `ExtractYuv` |
| `app/src/PositionBlur.cs` (new) | perimeter position per zone, Gaussian weights, apply |
| `app/src/SpringState.cs` (new) | spring + anti-flicker state per LED (pure) |
| `app/src/ModeProfile.cs` (new) | mode → parameters, auto resolution |
| `app/src/SpringOutput.cs` (new) | output thread: springs at mode Hz, LED mapping, DRGB send |
| `app/src/WledOutput.cs` | extract `ZoneIndexForLed` mapping helper |
| `app/src/InterpolatedOutput.cs` | `Stop()` also stops `SpringOutput` |
| `app/src/LocalSettings.cs`, `app/src/Config.cs` | new/removed keys |
| `app/src/Program.cs` | hyperhdr branch at capture and smooth stage |
| `app/src/Lifecycle.cs` | IdleStep self-hold condition includes SpringOutput |
| `app/src/Telemetry.cs`, `app/src/HaApi.cs`, `app/res/Settings.html`, docs | status, HA, UI, docs |

---

### Task 1: Settings — new keys, removed keys, Config

**Files:**
- Modify: `app/src/LocalSettings.cs` (`Defaults()`, `Ranges`, `Integers`, `MergeAndValidate`, `Initialize`)
- Modify: `app/src/Config.cs` (fields, `ReadConfig`)
- Modify: `tests/SettingsKeysTests.cs`

**Interfaces:**
- Produces: `Config.Pipeline` (string), `Config.Mode` (string), `Config.HyperGamma` (double), `Config.Backlight` (double); `LocalSettings.RemovedKeys` (`static readonly string[]`); `static void LocalSettings.StripRemoved(Dictionary<string,object> saved)`.
- Removes: `Config.SettlingMs`, `Config.SettlingFastMs`, `Config.AntiFlickerStep`, `Config.AntiFlickerTimeoutMs` and their settings keys.

- [ ] **Step 1: Replace the Phase-1 settling/anti-flicker assertions in `tests/SettingsKeysTests.cs`**

Delete every assertion and patch entry that mentions `settlingMs`, `settlingFastMs`, `antiFlickerStep` or `antiFlickerTimeoutMs`, and add at the end of `Run()` before the `Console.WriteLine`:

```csharp
        Check((string)d["pipeline"] == "hyperhdr" && (string)d["mode"] == "auto", "pipeline/mode defaults");
        Check(Math.Abs(Convert.ToDouble(d["hyperGamma"]) - 1.5) < 1e-9 && Math.Abs(Convert.ToDouble(d["backlight"]) - 0.0039) < 1e-9, "gamma/backlight defaults");
        var ok2 = LocalSettings.MergeAndValidate(d, new Dictionary<string, object> {
            {"pipeline","classic"},{"mode","game"},{"hyperGamma",2.0},{"backlight",0.0}});
        Check((string)ok2["pipeline"] == "classic" && (string)ok2["mode"] == "game", "valid pipeline/mode kept");
        Check(Rejects(new Dictionary<string, object> {{"pipeline","fancy"}}), "unknown pipeline rejected");
        Check(Rejects(new Dictionary<string, object> {{"mode","cinema"}}), "unknown mode rejected");
        Check(Rejects(new Dictionary<string, object> {{"hyperGamma",3.5}}), "hyperGamma above 3 rejected");
        Check(Rejects(new Dictionary<string, object> {{"backlight",0.2}}), "backlight above 0.1 rejected");
        Check(!d.ContainsKey("settlingMs") && !d.ContainsKey("antiFlickerStep"), "removed keys gone from defaults");
        var saved = new Dictionary<string, object> { {"settlingMs",150d},{"antiFlickerStep",3d},{"gain",1.5},{"settlingFastMs",0d},{"antiFlickerTimeoutMs",250d} };
        LocalSettings.StripRemoved(saved);
        var merged = LocalSettings.MergeAndValidate(d, saved);
        Check(Math.Abs(Convert.ToDouble(merged["gain"]) - 1.5) < 1e-9, "other saved values survive removed keys");
```

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet build tests/LayoutTests.csproj -c Release --nologo`
Expected: build error `'LocalSettings' does not contain a definition for 'StripRemoved'`.

- [ ] **Step 3: Implement in `LocalSettings.cs`**

In `Defaults()` replace the Phase-1 line `{"settlingMs",0},{"settlingFastMs",0},` and `{"antiFlickerStep",0},{"antiFlickerTimeoutMs",250}` with:

```csharp
                {"pipeline","hyperhdr"},{"mode","auto"},{"hyperGamma",1.5},{"backlight",0.0039}
```

(keep `{"idleBehavior","release"},{"releaseAfterMs",5000},` and fix the trailing comma so the initializer compiles).

In `Ranges` remove the four entries for the removed keys and add `{"hyperGamma",new[]{.5,3}},{"backlight",new[]{0d,.1}}`. In `Integers` remove `"settlingMs","settlingFastMs","antiFlickerStep","antiFlickerTimeoutMs"`.

In `MergeAndValidate`, next to the `idleBehavior` branch, add:

```csharp
                else if(kv.Key=="pipeline")
                {
                    string v=kv.Value as string;
                    if(v!="hyperhdr"&&v!="classic") throw new ArgumentException("pipeline: use hyperhdr or classic");
                    next[kv.Key]=v;
                }
                else if(kv.Key=="mode")
                {
                    string v=kv.Value as string;
                    if(v!="auto"&&v!="film"&&v!="standard"&&v!="game") throw new ArgumentException("mode: use auto, film, standard or game");
                    next[kv.Key]=v;
                }
```

Add after `Defaults()`:

```csharp
        /// <summary>Keys that existed in earlier fork versions. A saved file may still hold them; they are
        /// dropped before the merge, because MergeAndValidate rejects unknown keys and Initialize would then
        /// discard ALL saved settings (including the layout).</summary>
        public static readonly string[] RemovedKeys = { "settlingMs", "settlingFastMs", "antiFlickerStep", "antiFlickerTimeoutMs" };
        public static void StripRemoved(Dictionary<string,object> saved)
        {
            if (saved == null) return;
            foreach (string k in RemovedKeys) saved.Remove(k);
        }
```

In `Initialize`, directly after `CaptureProfile.Current.NormalizeSaved(saved);` add `StripRemoved(saved);`.

- [ ] **Step 4: Implement in `Config.cs`**

Remove the four fields `SettlingMs`, `SettlingFastMs`, `AntiFlickerStep`, `AntiFlickerTimeoutMs` and their four `c.… = …PrefInt(…)` lines in `ReadConfig`. Add fields next to `IdleBehavior`:

```csharp
            public string Pipeline;      // "hyperhdr" (fork default) or "classic"
            public string Mode;          // "auto" | "film" | "standard" | "game"
            public double HyperGamma;    // per-channel gamma after sRGB encode (hyperhdr)
            public double Backlight;     // per-channel floor 0..0.1 (hyperhdr)
```

and in `ReadConfig` next to `c.IdleBehavior = …`:

```csharp
            c.Pipeline = PrefString("pipeline", "hyperhdr") == "classic" ? "classic" : "hyperhdr";
            string m = PrefString("mode", "auto");
            c.Mode = (m == "film" || m == "standard" || m == "game") ? m : "auto";
            c.HyperGamma = Math.Max(0.5, Math.Min(3.0, PrefDouble("hyperGamma", 1.5)));
            c.Backlight = Math.Max(0.0, Math.Min(0.1, PrefDouble("backlight", 0.0039)));
```

- [ ] **Step 5: Run full build and tests**

Run: `./build.sh s84f-90`
Expected: exit 0, `PASS: new settings keys`, no `FAIL`. (If the compiler reports remaining references to the removed Config fields, delete those references — there should be none outside Config.cs.)

- [ ] **Step 6: Commit**

```bash
git add app/src/LocalSettings.cs app/src/Config.cs tests/SettingsKeysTests.cs
git commit -m "feat: pipeline/mode/hyperGamma/backlight settings; drop unused phase-1 keys safely"
```

---

### Task 2: HyperColor — colour maths

**Files:**
- Create: `app/src/HyperColor.cs`, `tests/HyperColorTests.cs`
- Modify: `tests/LayoutTests.csproj`, `tests/Program.cs`

**Interfaces:**
- Produces: `static class HyperColor` with `ushort[] SrgbToLinear16` (256), `float SrgbToLinear(byte v)`, `float LinearToSrgb(float lin)`, `float Gamma(float v, double gamma)`, `void Process(ref float r, ref float g, ref float b, double calRed, double calGreen, double calBlue, double calSat, int redTo, int greenTo, int blueTo, double gain, double gamma, double backlight)` — input linear 0..1, output sRGB-encoded 0..1 after gamma and backlight.

- [ ] **Step 1: Write the failing test `tests/HyperColorTests.cs`**

```csharp
using System;
using TizenAmbilight;

static class HyperColorTests
{
    static void Check(bool ok, string m) { if (!ok) throw new Exception(m); }
    static bool Near(double a, double b, double eps) { return Math.Abs(a - b) <= eps; }
    public static void Run()
    {
        Check(HyperColor.SrgbToLinear16[0] == 0 && HyperColor.SrgbToLinear16[255] == 65535, "table ends");
        Check(Near(HyperColor.SrgbToLinear(128), 0.2158605, 1e-4), "sRGB 128 -> linear");
        for (int i = 0; i < 256; i++)
            Check(Near(HyperColor.LinearToSrgb(HyperColor.SrgbToLinear((byte)i)) * 255.0, i, 1.0), "round trip " + i);
        Check(Near(HyperColor.LinearToSrgb(0.5f), 0.7353570, 2e-3), "linear 0.5 -> sRGB 0.735");
        Check(Near(HyperColor.Gamma(0.5f, 1.5), 0.3535534, 2e-3), "gamma 1.5 on 0.5");
        Check(HyperColor.Gamma(0.5f, 1.0) == 0.5f, "gamma 1 is identity");
        float r = 0, g = 0, b = 0;
        HyperColor.Process(ref r, ref g, ref b, 1, 1, 1, 1, 0xFF0000, 0x00FF00, 0x0000FF, 1.0, 1.0, 0.0039);
        Check(Near(r, 0.0039, 1e-6) && Near(g, 0.0039, 1e-6) && Near(b, 0.0039, 1e-6), "backlight floor");
        r = 0.2f; g = 0.4f; b = 0.6f;
        HyperColor.Process(ref r, ref g, ref b, 1, 1, 1, 1, 0xFF0000, 0x00FF00, 0x0000FF, 1.0, 1.0, 0.0);
        Check(Near(r, HyperColor.LinearToSrgb(0.2f), 1e-3) && Near(b, HyperColor.LinearToSrgb(0.6f), 1e-3), "identity calibration = plain encode");
        r = 1f; g = 0f; b = 0f;
        HyperColor.Process(ref r, ref g, ref b, 1, 1, 1, 1, 0xFF8000, 0x00FF00, 0x0000FF, 1.0, 1.0, 0.0);
        Check(r > 0.99f && g > 0.5f && b < 0.01f, "red -> orange matrix in linear light");
        r = 0.5f; g = 0.5f; b = 0.5f;
        HyperColor.Process(ref r, ref g, ref b, 1, 1, 1, 1, 0xFF0000, 0x00FF00, 0x0000FF, 2.0, 1.0, 0.0);
        Check(Near(r, 1.0, 1e-6), "gain 2 clamps to 1");
        Console.WriteLine("PASS: hyper colour");
    }
}
```

Register `HyperColorTests.Run();` in `tests/Program.cs` and `<Compile Include="../app/src/HyperColor.cs"/>` in `tests/LayoutTests.csproj`.

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet build tests/LayoutTests.csproj -c Release --nologo`
Expected: build error `The name 'HyperColor' does not exist`.

- [ ] **Step 3: Implement `app/src/HyperColor.cs`**

```csharp
using System;

namespace TizenAmbilight
{
    /// <summary>HyperHDR colour maths (InfiniteProcessing, MIT, awawa-dev/HyperHDR b1451f2).
    /// Linear-light calibration, then sRGB encode, then a plain per-channel power (gamma), then a
    /// coloured backlight floor. Inputs and outputs are 0..1 floats.</summary>
    public static class HyperColor
    {
        public static readonly ushort[] SrgbToLinear16 = BuildDecode();
        static readonly float[] Encode512 = BuildEncode();
        static float[] _gammaLut; static double _gammaFor = double.NaN;

        static ushort[] BuildDecode()
        {
            var t = new ushort[256];
            for (int i = 0; i < 256; i++)
            {
                double v = i / 255.0;
                double lin = v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
                t[i] = (ushort)(lin * 65535.0 + 0.5);
            }
            return t;
        }

        static float[] BuildEncode()
        {
            var t = new float[513];
            for (int i = 0; i <= 512; i++)
            {
                double v = i / 512.0;
                t[i] = (float)(v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055);
            }
            return t;
        }

        static float Lerp(float[] t, float x)
        {
            if (x <= 0f) return t[0];
            if (x >= 1f) return t[t.Length - 1];
            float p = x * (t.Length - 1); int i = (int)p; float f = p - i;
            return t[i] + (t[i + 1] - t[i]) * f;
        }

        public static float SrgbToLinear(byte v) { return SrgbToLinear16[v] / 65535f; }

        /// <summary>Linear 0..1 to sRGB 0..1. Exact formula below 0.02 (the table is too coarse near black).</summary>
        public static float LinearToSrgb(float lin)
        {
            if (lin <= 0f) return 0f;
            if (lin < 0.02f) return lin <= 0.0031308f ? lin * 12.92f : (float)(1.055 * Math.Pow(lin, 1 / 2.4) - 0.055);
            return Lerp(Encode512, lin);
        }

        public static float Gamma(float v, double gamma)
        {
            if (gamma == 1.0) return v;
            if (_gammaLut == null || _gammaFor != gamma)
            {
                var t = new float[513];
                for (int i = 0; i <= 512; i++) t[i] = (float)Math.Pow(i / 512.0, gamma);
                _gammaLut = t; _gammaFor = gamma;
            }
            return Lerp(_gammaLut, v);
        }

        static float Clamp01(double v) { return v <= 0 ? 0f : v >= 1 ? 1f : (float)v; }

        /// <summary>Linear in → encoded out. Order: target-colour matrix, channel strength, gain (all
        /// linear), sRGB encode, gamma, saturation (calSat, about the max channel), backlight floor.</summary>
        public static void Process(ref float r, ref float g, ref float b,
                                   double calRed, double calGreen, double calBlue, double calSat,
                                   int redTo, int greenTo, int blueTo,
                                   double gain, double gamma, double backlight)
        {
            double lr = r, lg = g, lb = b;
            if (redTo != 0xFF0000 || greenTo != 0x00FF00 || blueTo != 0x0000FF)
            {
                double rr = SrgbToLinear((byte)((redTo >> 16) & 255)), rg = SrgbToLinear((byte)((redTo >> 8) & 255)), rb = SrgbToLinear((byte)(redTo & 255));
                double gr = SrgbToLinear((byte)((greenTo >> 16) & 255)), gg = SrgbToLinear((byte)((greenTo >> 8) & 255)), gb = SrgbToLinear((byte)(greenTo & 255));
                double br = SrgbToLinear((byte)((blueTo >> 16) & 255)), bg = SrgbToLinear((byte)((blueTo >> 8) & 255)), bb = SrgbToLinear((byte)(blueTo & 255));
                double nr = lr * rr + lg * gr + lb * br;
                double ng = lr * rg + lg * gg + lb * bg;
                double nb = lr * rb + lg * gb + lb * bb;
                lr = nr; lg = ng; lb = nb;
            }
            lr *= calRed * gain; lg *= calGreen * gain; lb *= calBlue * gain;
            float er = Gamma(LinearToSrgb(Clamp01(lr)), gamma);
            float eg = Gamma(LinearToSrgb(Clamp01(lg)), gamma);
            float eb = Gamma(LinearToSrgb(Clamp01(lb)), gamma);
            if (calSat != 1.0)
            {
                float mx = Math.Max(er, Math.Max(eg, eb));
                er = Clamp01(mx + (er - mx) * calSat);
                eg = Clamp01(mx + (eg - mx) * calSat);
                eb = Clamp01(mx + (eb - mx) * calSat);
            }
            float floor = (float)backlight;
            r = Math.Max(er, floor); g = Math.Max(eg, floor); b = Math.Max(eb, floor);
        }
    }
}
```

- [ ] **Step 4: Run tests**

Run: `dotnet build tests/LayoutTests.csproj -c Release --nologo && dotnet tests/bin/Release/net8.0/LayoutTests.dll`
Expected: `PASS: hyper colour`.

- [ ] **Step 5: Add the HyperHDR notice to `app/res/THIRD-PARTY.txt`**

Append:

```
HyperHDR — colour processing and smoothing algorithms ported to C#
(sRGB/linear conversion, gamma, backlight, spring interpolator, anti-flickering)
Copyright (c) 2020-2026 awawa-dev — MIT License — https://github.com/awawa-dev/HyperHDR
```

- [ ] **Step 6: Commit**

```bash
git add app/src/HyperColor.cs tests/HyperColorTests.cs tests/Program.cs tests/LayoutTests.csproj app/res/THIRD-PARTY.txt
git commit -m "feat: HyperHDR colour maths (linear calibration, encode, gamma, backlight)"
```

---

### Task 3: Linear-light zone mean

**Files:**
- Create: `app/src/LinearZones.cs`, `tests/ExtractLinearTests.cs`
- Modify: `app/src/ZoneEngine.cs` (add `ExtractLinear` directly after `ExtractYuv`)
- Modify: `tests/LayoutTests.csproj`, `tests/Program.cs`

**Interfaces:**
- Consumes: `HyperColor.SrgbToLinear16`.
- Produces: `sealed class LinearZones { public readonly int Count; public readonly float[] R, G, B; public LinearZones(int count); public void FromBytes(ZoneColors c); }` (`FromBytes` linearises 8-bit sRGB per zone via the table); `public LinearZones ZoneLayout.ExtractLinear(byte[] y, byte[] c, int width, int height, int yStride = 0, int cStride = 0, int sample = 1, int activeTop = 0, int activeBottom = -1, int activeLeft = 0, int activeRight = -1)`.

- [ ] **Step 1: Write the failing test `tests/ExtractLinearTests.cs`**

```csharp
using System;
using TizenAmbilight;

static class ExtractLinearTests
{
    static void Check(bool ok, string m) { if (!ok) throw new Exception(m); }
    public static void Run()
    {
        int w = 64, h = 36;
        var layout = new ZoneLayout(w, h, 12, 0.25, false);
        var y = new byte[w * h]; var c = new byte[w * h / 2];
        for (int i = 0; i < c.Length; i++) c[i] = 128;           // neutral chroma
        for (int i = 0; i < y.Length; i++) y[i] = 235;           // limited-range white
        var white = layout.ExtractLinear(y, c, w, h);
        Check(white.Count == 12, "one value per zone");
        for (int z = 0; z < 12; z++) Check(white.R[z] > 0.98f && white.G[z] > 0.98f && white.B[z] > 0.98f, "white zone " + z);
        // left half black, right half white: zones that straddle the middle average in LINEAR light
        for (int row = 0; row < h; row++) for (int x = 0; x < w; x++) y[row * w + x] = (byte)(x < 40 ? 16 : 235);   // zone 32..48 is half black, half white
        var mixed = layout.ExtractLinear(y, c, w, h);
        bool sawHalf = false;
        for (int z = 0; z < 12; z++)
        {
            float enc = HyperColor.LinearToSrgb(mixed.G[z]);
            if (mixed.G[z] > 0.3f && mixed.G[z] < 0.7f) { sawHalf = true; Check(enc > 0.6f, "linear mean encodes brighter than code mean: " + enc); }
        }
        Check(sawHalf, "a straddling zone exists");
        var zc = new ZoneColors(2); zc.R[0] = 255; zc.G[1] = 128;
        var lz = new LinearZones(2); lz.FromBytes(zc);
        Check(Math.Abs(lz.R[0] - 1f) < 1e-6 && Math.Abs(lz.G[1] - 0.2158605f) < 1e-3, "FromBytes linearises");
        Console.WriteLine("PASS: extract linear");
    }
}
```

Register it in `tests/Program.cs`; add `<Compile Include="../app/src/LinearZones.cs"/>` to `tests/LayoutTests.csproj` (`ZoneEngine.cs` is already included).

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet build tests/LayoutTests.csproj -c Release --nologo`
Expected: build error `'ZoneLayout' does not contain a definition for 'ExtractLinear'`.

- [ ] **Step 3: Implement `app/src/LinearZones.cs`**

```csharp
namespace TizenAmbilight
{
    /// <summary>Linear-light RGB per zone, 0..1.</summary>
    public sealed class LinearZones
    {
        public readonly int Count;
        public readonly float[] R, G, B;
        public LinearZones(int count) { Count = count; R = new float[count]; G = new float[count]; B = new float[count]; }

        /// <summary>Linearise 8-bit sRGB zone colours (ppi measurements, or HDR zones already tone-mapped to SDR).</summary>
        public void FromBytes(ZoneColors c)
        {
            for (int i = 0; i < Count && i < c.Count; i++)
            {
                R[i] = HyperColor.SrgbToLinear16[c.R[i]] / 65535f;
                G[i] = HyperColor.SrgbToLinear16[c.G[i]] / 65535f;
                B[i] = HyperColor.SrgbToLinear16[c.B[i]] / 65535f;
            }
        }
    }
}
```

- [ ] **Step 4: Implement `ExtractLinear` in `app/src/ZoneEngine.cs`**

Insert directly after the closing brace of `ExtractYuv`. The rectangle logic is copied verbatim from `ExtractYuv` (pillarbox/letterbox remap); only the inner accumulation differs.

```csharp
        static LinearZones _linScratch;

        /// <summary>HyperHDR "advanced" mean: per sampled pixel BT.709 limited-range YUV → R'G'B'
        /// (integer, inline — no per-pixel call), three table lookups to linear light, summed per zone.
        /// SDR only; HDR uses ExtractYuv + LinearZones.FromBytes (see plan ruling). Result is a shared
        /// scratch object, consumed within the same iteration.</summary>
        public LinearZones ExtractLinear(byte[] y, byte[] c, int width, int height,
                                         int yStride = 0, int cStride = 0, int sample = 1,
                                         int activeTop = 0, int activeBottom = -1,
                                         int activeLeft = 0, int activeRight = -1)
        {
            if (sample < 1) sample = 1;
            if (yStride <= 0) yStride = width;
            if (cStride <= 0) cStride = width;
            if (activeBottom < 0) activeBottom = height;
            if (activeRight < 0) activeRight = width;
            if (activeTop < 0) activeTop = 0;
            if (activeBottom > height) activeBottom = height;
            if (activeTop > activeBottom) activeTop = activeBottom;
            if (_linScratch == null || _linScratch.Count != Zones.Length) _linScratch = new LinearZones(Zones.Length);
            LinearZones outCols = _linScratch;
            ushort[] lut = HyperColor.SrgbToLinear16;

            for (int z = 0; z < Zones.Length; z++)
            {
                Zone zn = Zones[z];
                int x0 = Math.Max(0, Math.Min(zn.X0, width));
                int x1 = Math.Max(x0, Math.Min(zn.X1, width));
                int bandW = x1 - x0;
                if (zn.Edge == "left") { x0 = activeLeft; x1 = Math.Min(activeRight, activeLeft + bandW); }
                else if (zn.Edge == "right") { x1 = activeRight; x0 = Math.Max(activeLeft, activeRight - bandW); }
                else { if (x0 < activeLeft) x0 = activeLeft; if (x1 > activeRight) x1 = activeRight; }
                if (x1 <= x0) x0 = Math.Max(0, x1 - 1);
                int y0, y1, bandH = zn.Y1 - zn.Y0;
                if (zn.Edge == "top") { y0 = activeTop; y1 = Math.Min(activeBottom, activeTop + bandH); }
                else if (zn.Edge == "bottom") { y1 = activeBottom; y0 = Math.Max(activeTop, activeBottom - bandH); }
                else
                {
                    int activeH = activeBottom - activeTop; if (activeH <= 0) activeH = height;
                    y0 = activeTop + (int)Math.Round((double)zn.Y0 / height * activeH);
                    y1 = activeTop + (int)Math.Round((double)zn.Y1 / height * activeH);
                    if (y1 <= y0) y1 = y0 + 1;
                }
                y0 = Math.Max(0, Math.Min(y0, height));
                y1 = Math.Max(y0, Math.Min(y1, height));

                long sr = 0, sg = 0, sb = 0, n = 0;
                for (int row = y0; row < y1; row += sample)
                {
                    int yRow = row * yStride, cRow = (row >> 1) * cStride;
                    for (int x = x0; x < x1; x += sample)
                    {
                        int yi = yRow + x;
                        if (yi < 0) continue;
                        if (yi >= y.Length) break;
                        int ci = cRow + ((x >> 1) << 1);
                        if (ci + 1 >= c.Length) break;
                        // BT.709 limited range, fixed point x1024: 1.164, 1.793, 0.213, 0.533, 2.112
                        int Y = (y[yi] - 16) * 1192, U = c[ci] - 128, V = c[ci + 1] - 128;
                        int R = (Y + 1836 * V) >> 10, G = (Y - 218 * U - 546 * V) >> 10, B = (Y + 2163 * U) >> 10;
                        if (R < 0) R = 0; else if (R > 255) R = 255;
                        if (G < 0) G = 0; else if (G > 255) G = 255;
                        if (B < 0) B = 0; else if (B > 255) B = 255;
                        sr += lut[R]; sg += lut[G]; sb += lut[B]; n++;
                    }
                }
                if (n == 0) { outCols.R[z] = outCols.G[z] = outCols.B[z] = 0f; continue; }
                float inv = 1f / (n * 65535f);
                outCols.R[z] = sr * inv; outCols.G[z] = sg * inv; outCols.B[z] = sb * inv;
            }
            return outCols;
        }
```

- [ ] **Step 5: Run tests**

Run: `dotnet build tests/LayoutTests.csproj -c Release --nologo && dotnet tests/bin/Release/net8.0/LayoutTests.dll`
Expected: `PASS: extract linear`.

- [ ] **Step 6: Commit**

```bash
git add app/src/LinearZones.cs app/src/ZoneEngine.cs tests/ExtractLinearTests.cs tests/Program.cs tests/LayoutTests.csproj
git commit -m "feat: linear-light zone mean (HyperHDR advanced mapping)"
```

---

### Task 4: PositionBlur

**Files:**
- Create: `app/src/PositionBlur.cs`, `tests/PositionBlurTests.cs`
- Modify: `tests/LayoutTests.csproj`, `tests/Program.cs`

**Interfaces:**
- Produces: `sealed class PositionBlur` with `static double[] Positions(double[,] rects)` (rects `[n,4]` = hmin,hmax,vmin,vmax fractions → perimeter position 0..1), `static double[,] RectsFromZones(Zone[] zones, int width, int height)`, ctor `PositionBlur(double[,] rects, double sigma)`, `void Apply(float[] r, float[] g, float[] b)` (in place), `double Sigma { get; }`, `int Count { get; }`.

- [ ] **Step 1: Write the failing test `tests/PositionBlurTests.cs`**

```csharp
using System;
using TizenAmbilight;

static class PositionBlurTests
{
    static void Check(bool ok, string m) { if (!ok) throw new Exception(m); }
    public static void Run()
    {
        // 4 rects: top-left area, top-right area, bottom-left of stand gap, bottom-right of stand gap
        var rects = new double[,] {
            {0.00,0.10,0.00,0.08}, {0.90,1.00,0.00,0.08}, {0.35,0.44,0.92,1.00}, {0.51,0.60,0.92,1.00} };
        var pos = PositionBlur.Positions(rects);
        Check(pos[0] < 0.05 || pos[0] > 0.95, "top-left near 0/1");
        Check(pos[1] > 0.2 && pos[1] < 0.35, "top-right on top edge end");
        Check(pos[2] > pos[3], "bottom runs right-to-left (clockwise)");
        // identity at sigma 0
        var id = new PositionBlur(rects, 0.0);
        float[] r = { 1, 0, 0, 0 }, g = { 0, 0, 0, 0 }, b = { 0, 0, 0, 0 };
        id.Apply(r, g, b);
        Check(r[0] == 1 && r[1] == 0, "sigma 0 is identity");
        // stand gap: the two bottom LEDs are neighbours by POSITION although far apart in index order elsewhere
        var blur = new PositionBlur(rects, 0.05);
        float[] r2 = { 0, 0, 1, 0 }, g2 = new float[4], b2 = new float[4];
        blur.Apply(r2, g2, b2);
        Check(r2[3] > 0.1f, "bottom neighbour across the stand gap gets light");
        Check(r2[0] < 0.01f && r2[1] < 0.01f, "far LEDs untouched");
        float sum = 0; float[] one = { 1, 1, 1, 1 }, z1 = new float[4], z2 = new float[4];
        blur.Apply(one, z1, z2); foreach (float v in one) sum += v;
        Check(Math.Abs(sum - 4f) < 1e-4, "weights normalised (flat field stays flat)");
        // identical rects share a position
        var dup = PositionBlur.Positions(new double[,] { {0.3,0.4,0.9,1.0}, {0.3,0.4,0.9,1.0} });
        Check(dup[0] == dup[1], "identical rectangles, identical position");
        // wrap: positions 0.01 and 0.99 are 0.02 apart
        var wrap = new PositionBlur(new double[,] { {0.005,0.03,0.0,0.02}, {0.0,0.02,0.03,0.06} }, 0.02);   // top edge near the corner vs left edge near the corner
        float[] wr = { 1, 0 }, wg = new float[2], wb = new float[2];
        wrap.Apply(wr, wg, wb);
        Check(wr[1] > 0.1f, "blur wraps round the top-left corner");
        Console.WriteLine("PASS: position blur");
    }
}
```

Register it in `tests/Program.cs`; add `<Compile Include="../app/src/PositionBlur.cs"/>` to `tests/LayoutTests.csproj`.

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet build tests/LayoutTests.csproj -c Release --nologo`
Expected: build error `The type or namespace name 'PositionBlur' could not be found`.

- [ ] **Step 3: Implement `app/src/PositionBlur.cs`**

```csharp
using System;
using System.Collections.Generic;

namespace TizenAmbilight
{
    /// <summary>Blur across LEDs by their position on the screen edge, not by index, so custom layouts
    /// (index = physical LED, jumps at a TV stand) blend correctly. Positions run clockwise from the
    /// top-left corner over a 16:9 perimeter, normalised to 0..1.</summary>
    public sealed class PositionBlur
    {
        const double W = 16.0, H = 9.0, P = 2 * W + 2 * H;
        readonly int[][] _idx; readonly float[][] _w;
        float[] _tr, _tg, _tb;
        public double Sigma { get; private set; }
        public int Count { get { return _idx.Length; } }

        public static double[] Positions(double[,] rects)
        {
            int n = rects.GetLength(0); var s = new double[n];
            for (int i = 0; i < n; i++)
            {
                double cx = (rects[i, 0] + rects[i, 1]) / 2, cy = (rects[i, 2] + rects[i, 3]) / 2;
                double dTop = cy, dBottom = 1 - cy, dLeft = cx, dRight = 1 - cx;
                double m = Math.Min(Math.Min(dTop, dBottom), Math.Min(dLeft, dRight));
                double p;
                if (m == dTop) p = cx * W;
                else if (m == dRight) p = W + cy * H;
                else if (m == dBottom) p = W + H + (1 - cx) * W;
                else p = 2 * W + H + (1 - cy) * H;
                s[i] = (p / P) % 1.0;
            }
            return s;
        }

        public static double[,] RectsFromZones(Zone[] zones, int width, int height)
        {
            var r = new double[zones.Length, 4];
            for (int i = 0; i < zones.Length; i++)
            {
                r[i, 0] = (double)zones[i].X0 / width; r[i, 1] = (double)zones[i].X1 / width;
                r[i, 2] = (double)zones[i].Y0 / height; r[i, 3] = (double)zones[i].Y1 / height;
            }
            return r;
        }

        public PositionBlur(double[,] rects, double sigma)
        {
            Sigma = sigma;
            var s = Positions(rects); int n = s.Length;
            _idx = new int[n][]; _w = new float[n][];
            for (int i = 0; i < n; i++)
            {
                var li = new List<int>(); var lw = new List<float>(); double sum = 0;
                for (int j = 0; j < n; j++)
                {
                    double d = Math.Abs(s[i] - s[j]); if (d > 0.5) d = 1 - d;
                    double wgt;
                    if (sigma <= 0) wgt = (i == j) ? 1 : 0;
                    else { if (d > 3 * sigma) continue; wgt = Math.Exp(-d * d / (2 * sigma * sigma)); }
                    if (wgt <= 0) continue;
                    li.Add(j); lw.Add((float)wgt); sum += wgt;
                }
                for (int k = 0; k < lw.Count; k++) lw[k] = (float)(lw[k] / sum);
                _idx[i] = li.ToArray(); _w[i] = lw.ToArray();
            }
        }

        public void Apply(float[] r, float[] g, float[] b)
        {
            int n = _idx.Length;
            if (_tr == null || _tr.Length != n) { _tr = new float[n]; _tg = new float[n]; _tb = new float[n]; }
            for (int i = 0; i < n; i++)
            {
                float ar = 0, ag = 0, ab = 0; int[] ix = _idx[i]; float[] wx = _w[i];
                for (int k = 0; k < ix.Length; k++) { int j = ix[k]; float wv = wx[k]; ar += r[j] * wv; ag += g[j] * wv; ab += b[j] * wv; }
                _tr[i] = ar; _tg[i] = ag; _tb[i] = ab;
            }
            Array.Copy(_tr, r, n); Array.Copy(_tg, g, n); Array.Copy(_tb, b, n);
        }
    }
}
```

- [ ] **Step 4: Run tests**

Run: `dotnet build tests/LayoutTests.csproj -c Release --nologo && dotnet tests/bin/Release/net8.0/LayoutTests.dll`
Expected: `PASS: position blur`.

- [ ] **Step 5: Commit**

```bash
git add app/src/PositionBlur.cs tests/PositionBlurTests.cs tests/Program.cs tests/LayoutTests.csproj
git commit -m "feat: position-based blur across LEDs (works with custom layouts)"
```

---

### Task 5: SpringState and ModeProfile

**Files:**
- Create: `app/src/SpringState.cs`, `app/src/ModeProfile.cs`, `tests/SpringModeTests.cs`
- Modify: `tests/LayoutTests.csproj`, `tests/Program.cs`

**Interfaces:**
- Produces: `sealed class ModeProfile { public readonly string Name; public readonly double Stiffness, Damping, Sigma; public readonly int Hz; public static ModeProfile Resolve(string mode, string activeSource); }`.
- Produces: `sealed class SpringState { public SpringState(int count); public int Count { get; } public void SetTarget(float[] r, float[] g, float[] b); public bool Step(double dtMs, double k, double d, float backlight); public void Render(byte[] r8, byte[] g8, byte[] b8); public void Reset(); }` — `Step` returns true while still moving; `Render` applies the 0.49/255 per-LED anti-flicker and writes bytes.

- [ ] **Step 1: Write the failing test `tests/SpringModeTests.cs`**

```csharp
using System;
using TizenAmbilight;

static class SpringModeTests
{
    static void Check(bool ok, string m) { if (!ok) throw new Exception(m); }
    public static void Run()
    {
        var std = ModeProfile.Resolve("standard", "video_plane");
        Check(std.Name == "standard" && std.Stiffness == 150 && std.Damping == 26 && std.Sigma == 0.015 && std.Hz == 50, "standard");
        var film = ModeProfile.Resolve("film", "video_plane");
        Check(film.Stiffness == 60 && film.Damping == 16 && film.Sigma == 0.030 && film.Hz == 50, "film");
        var game = ModeProfile.Resolve("game", "ppi");
        Check(game.Stiffness == 400 && game.Damping == 40 && game.Sigma == 0.005 && game.Hz == 60, "game");
        Check(ModeProfile.Resolve("auto", "ppi").Name == "film", "auto + DRM = film");
        Check(ModeProfile.Resolve("auto", "video_plane").Name == "standard", "auto + plane = standard");
        Check(ModeProfile.Resolve("bogus", "ppi").Name == "standard", "unknown = standard");

        // step response at 150/26, 50 Hz: no overshoot > 1 %, 95 % within 0.35 s, snaps
        var s = new SpringState(1);
        s.SetTarget(new float[] { 0f }, new float[] { 0f }, new float[] { 0f }); s.Step(20, 150, 26, 0f);
        s.SetTarget(new float[] { 1f }, new float[] { 1f }, new float[] { 1f });
        double t = 0, t95 = -1; float max = 0; var r8 = new byte[1]; var g8 = new byte[1]; var b8 = new byte[1];
        bool moving = true;
        for (int i = 0; i < 200 && moving; i++)
        {
            moving = s.Step(20, 150, 26, 0f); t += 20; s.Render(r8, g8, b8);
            float v = r8[0] / 255f; if (v > max) max = v;
            if (t95 < 0 && v >= 0.95f) t95 = t;
        }
        Check(max <= 1.0f, "no overshoot");
        Check(t95 > 0 && t95 <= 350, "95 % within 350 ms, was " + t95);
        Check(!moving, "spring snaps and stops");
        Check(r8[0] == 255, "ends at target");
        // backlight clamp
        var c = new SpringState(1);
        c.SetTarget(new float[] { 0f }, new float[] { 0f }, new float[] { 0f });
        for (int i = 0; i < 50; i++) c.Step(20, 150, 26, 0.1f);
        c.Render(r8, g8, b8); Check(r8[0] == 26, "clamped at backlight 0.1 -> 26");
        // anti-flicker: a change of 0.3/255 is not sent, a change of 1/255 is
        var a = new SpringState(1);
        a.SetTarget(new float[] { 0.5f }, new float[] { 0.5f }, new float[] { 0.5f });
        for (int i = 0; i < 100; i++) a.Step(20, 150, 26, 0f);
        a.Render(r8, g8, b8); byte before = r8[0];
        a.SetTarget(new float[] { 0.5f + 0.3f / 255f }, new float[] { 0.5f }, new float[] { 0.5f });
        for (int i = 0; i < 100; i++) a.Step(20, 150, 26, 0f);
        a.Render(r8, g8, b8); Check(r8[0] == before, "sub-half-step change held");
        a.SetTarget(new float[] { 0.5f + 2f / 255f }, new float[] { 0.5f }, new float[] { 0.5f });
        for (int i = 0; i < 100; i++) a.Step(20, 150, 26, 0f);
        a.Render(r8, g8, b8); Check(r8[0] != before, "two-step change sent");
        Console.WriteLine("PASS: spring and modes");
    }
}
```

Register it; add `<Compile Include="../app/src/SpringState.cs"/>` and `<Compile Include="../app/src/ModeProfile.cs"/>` to `tests/LayoutTests.csproj`.

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet build tests/LayoutTests.csproj -c Release --nologo`
Expected: build error `The type or namespace name 'ModeProfile' could not be found`.

- [ ] **Step 3: Implement `app/src/ModeProfile.cs`**

```csharp
namespace TizenAmbilight
{
    /// <summary>Smoothing parameters per mode. Start values; tuned on the TV and kept only here.</summary>
    public sealed class ModeProfile
    {
        public readonly string Name; public readonly double Stiffness, Damping, Sigma; public readonly int Hz;
        ModeProfile(string n, double k, double d, double s, int hz) { Name = n; Stiffness = k; Damping = d; Sigma = s; Hz = hz; }
        static readonly ModeProfile Film = new ModeProfile("film", 60, 16, 0.030, 50);
        static readonly ModeProfile Standard = new ModeProfile("standard", 150, 26, 0.015, 50);
        static readonly ModeProfile Game = new ModeProfile("game", 400, 40, 0.005, 60);

        public static ModeProfile Resolve(string mode, string activeSource)
        {
            switch (mode)
            {
                case "film": return Film;
                case "standard": return Standard;
                case "game": return Game;
                case "auto": return activeSource == "ppi" ? Film : Standard;
                default: return Standard;
            }
        }
    }
}
```

- [ ] **Step 4: Implement `app/src/SpringState.cs`**

```csharp
using System;

namespace TizenAmbilight
{
    /// <summary>HyperHDR HybridRgbInterpolator (spring per channel) plus the LedDevice anti-flickering
    /// output hysteresis (MIT, awawa-dev/HyperHDR b1451f2). Values are encoded 0..1 floats.</summary>
    public sealed class SpringState
    {
        float[] _tr, _tg, _tb, _cr, _cg, _cb, _vr, _vg, _vb, _sr, _sg, _sb;
        bool _init;
        public int Count { get; private set; }
        public SpringState(int count) { Resize(count); }

        void Resize(int n)
        {
            Count = n;
            _tr = new float[n]; _tg = new float[n]; _tb = new float[n];
            _cr = new float[n]; _cg = new float[n]; _cb = new float[n];
            _vr = new float[n]; _vg = new float[n]; _vb = new float[n];
            _sr = new float[n]; _sg = new float[n]; _sb = new float[n];
            _init = false;
        }

        public void Reset() { _init = false; }

        public void SetTarget(float[] r, float[] g, float[] b)
        {
            if (r.Length != Count) Resize(r.Length);
            Array.Copy(r, _tr, Count); Array.Copy(g, _tg, Count); Array.Copy(b, _tb, Count);
            if (!_init)
            {
                Array.Copy(r, _cr, Count); Array.Copy(g, _cg, Count); Array.Copy(b, _cb, Count);
                Array.Copy(r, _sr, Count); Array.Copy(g, _sg, Count); Array.Copy(b, _sb, Count);
                Array.Clear(_vr, 0, Count); Array.Clear(_vg, 0, Count); Array.Clear(_vb, 0, Count);
                _init = true;
            }
        }

        static bool StepOne(ref float cur, ref float vel, float target, double k, double d, double dt, float lo)
        {
            double acc = k * (target - cur) - d * vel;
            vel = (float)(vel + acc * dt);
            cur = (float)(cur + vel * dt);
            if (cur < lo || cur > 1f) { vel = 0f; cur = cur < lo ? lo : 1f; }
            return Math.Abs(target - cur) >= 0.000137f || Math.Abs(vel) >= 0.0005f;
        }

        /// <summary>One clock tick. Returns true while any LED is still moving.</summary>
        public bool Step(double dtMs, double k, double d, float backlight)
        {
            if (!_init) return false;
            if (dtMs < 0.001) dtMs = 0.001; else if (dtMs > 100) dtMs = 100;
            double dt = dtMs / 1000.0; bool moving = false;
            for (int i = 0; i < Count; i++)
            {
                bool m = StepOne(ref _cr[i], ref _vr[i], Math.Max(_tr[i], backlight), k, d, dt, backlight);
                m |= StepOne(ref _cg[i], ref _vg[i], Math.Max(_tg[i], backlight), k, d, dt, backlight);
                m |= StepOne(ref _cb[i], ref _vb[i], Math.Max(_tb[i], backlight), k, d, dt, backlight);
                if (!m) { _cr[i] = Math.Max(_tr[i], backlight); _cg[i] = Math.Max(_tg[i], backlight); _cb[i] = Math.Max(_tb[i], backlight); _vr[i] = _vg[i] = _vb[i] = 0f; }
                moving |= m;
            }
            return moving;
        }

        /// <summary>Anti-flicker per LED: the sent value changes only when some channel moved by more
        /// than 0.49 of an 8-bit step.</summary>
        public void Render(byte[] r8, byte[] g8, byte[] b8)
        {
            for (int i = 0; i < Count; i++)
            {
                float dmax = Math.Max(Math.Abs(_cr[i] - _sr[i]), Math.Max(Math.Abs(_cg[i] - _sg[i]), Math.Abs(_cb[i] - _sb[i])));
                if (dmax * 255f > 0.49f) { _sr[i] = _cr[i]; _sg[i] = _cg[i]; _sb[i] = _cb[i]; }
                r8[i] = (byte)(_sr[i] * 255f + 0.5f); g8[i] = (byte)(_sg[i] * 255f + 0.5f); b8[i] = (byte)(_sb[i] * 255f + 0.5f);
            }
        }
    }
}
```

- [ ] **Step 5: Run tests**

Run: `dotnet build tests/LayoutTests.csproj -c Release --nologo && dotnet tests/bin/Release/net8.0/LayoutTests.dll`
Expected: `PASS: spring and modes`. If `t95` misses 350 ms by a small margin, do NOT change the constants; report the measured value as a concern (they are spec values).

- [ ] **Step 6: Commit**

```bash
git add app/src/SpringState.cs app/src/ModeProfile.cs tests/SpringModeTests.cs tests/Program.cs tests/LayoutTests.csproj
git commit -m "feat: HyperHDR spring smoothing with anti-flicker, and mode profiles"
```

---

### Task 6: SpringOutput thread and LED mapping helper

**Files:**
- Create: `app/src/SpringOutput.cs`, `tests/SpringOutputTests.cs`
- Modify: `app/src/WledOutput.cs` (extract `ZoneIndexForLed`, use it in `BuildDrgbMapped`)
- Modify: `app/src/InterpolatedOutput.cs` (`Stop()` also calls `SpringOutput.Stop()`)
- Modify: `tests/LayoutTests.csproj`, `tests/Program.cs`

**Interfaces:**
- Consumes: `SpringState`, `ModeProfile`.
- Produces: `public static int WledOutput.ZoneIndexForLed(int led, int zones, int mapOffset, bool mapReverse)`; `public static class SpringOutput` with `void Submit(string ip, int port, float[] r, float[] g, float[] b, int ledCount, int mapOffset, bool mapReverse, byte timeoutSeconds, ModeProfile mode, float backlight)`, `void Stop()`, `bool Active`, `double ActualFps`, `long Sent`, `byte[] LastPacket` (clone of the last sent DRGB packet, or null), `string ActiveMode`.

- [ ] **Step 1: Write the failing test `tests/SpringOutputTests.cs`**

```csharp
using System;
using TizenAmbilight;

static class SpringOutputTests
{
    static void Check(bool ok, string m) { if (!ok) throw new Exception(m); }
    public static void Run()
    {
        bool wasCustom = RectLayout.Enabled; RectLayout.Enabled = false;   // other tests may have loaded a custom layout
        Check(WledOutput.ZoneIndexForLed(0, 10, 3, false) == 3 && WledOutput.ZoneIndexForLed(9, 10, 3, false) == 2, "offset wraps");
        Check(WledOutput.ZoneIndexForLed(1, 10, 0, true) == 9, "reverse");
        using (var rx = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)))
        {
            rx.Client.ReceiveTimeout = 800;
            int port = ((System.Net.IPEndPoint)rx.Client.LocalEndPoint).Port;
            var ep = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
            var mode = ModeProfile.Resolve("standard", "video_plane");
            SpringOutput.Submit("127.0.0.1", port, new float[] { 1f, 0f }, new float[] { 0f, 0f }, new float[] { 0f, 1f }, 2, 0, false, 1, mode, 0f);
            var p = rx.Receive(ref ep);
            Check(p[0] == 2 && p[1] == 1 && p.Length >= 8, "DRGB header and length (WledOutput pads to the high-water mark)");
            Check(p[2] == 255 && p[7] == 255, "first packet starts at the target (no fade-in from black)");
            SpringOutput.Submit("127.0.0.1", port, new float[] { 0f, 0f }, new float[] { 0f, 0f }, new float[] { 0f, 1f }, 2, 0, false, 1, mode, 0f);
            bool sawMiddle = false; var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 400) { var q = rx.Receive(ref ep); if (q[2] > 10 && q[2] < 245) sawMiddle = true; }
            Check(sawMiddle, "spring glides between targets");
            Check(SpringOutput.LastPacket != null && SpringOutput.LastPacket.Length == 8, "last packet remembered (unpadded)");
            InterpolatedOutput.Stop();
            System.Threading.Thread.Sleep(120); while (rx.Available > 0) rx.Receive(ref ep);
            System.Threading.Thread.Sleep(150);
            Check(rx.Available == 0 && !SpringOutput.Active, "InterpolatedOutput.Stop also stops SpringOutput");
        }
        RectLayout.Enabled = wasCustom;
        Console.WriteLine("PASS: spring output");
    }
}
```

Register it; add `<Compile Include="../app/src/SpringOutput.cs"/>` to `tests/LayoutTests.csproj`.

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet build tests/LayoutTests.csproj -c Release --nologo`
Expected: build error `'WledOutput' does not contain a definition for 'ZoneIndexForLed'`.

- [ ] **Step 3: Extract the mapping helper in `WledOutput.cs`**

Add:

```csharp
        /// <summary>Physical LED → zone index. Custom layouts (RectLayout.Enabled) are already in LED order.</summary>
        public static int ZoneIndexForLed(int led, int zones, int mapOffset, bool mapReverse)
        {
            int i = RectLayout.Enabled ? led : (mapReverse ? (-led) : led) + mapOffset;
            i %= zones;
            if (i < 0) i += zones;
            return i;
        }
```

and in `BuildDrgbMapped` replace

```csharp
                int i = RectLayout.Enabled ? led : (mapReverse ? (-led) : led) + mapOffset;
                i %= zones;
                if (i < 0) i += zones;
```

with `int i = ZoneIndexForLed(led, zones, mapOffset, mapReverse);`.

- [ ] **Step 4: Implement `app/src/SpringOutput.cs`**

```csharp
using System;
using System.Diagnostics;
using System.Threading;

namespace TizenAmbilight
{
    /// <summary>Output clock for pipeline=hyperhdr: springs every tick at the mode's rate, anti-flicker,
    /// zone → LED mapping, DRGB send. Stops itself 1100 ms after the last Submit (same contract as
    /// InterpolatedOutput, so the phase-1 hold/release logic is unchanged).</summary>
    public static class SpringOutput
    {
        static readonly object Gate = new object();
        static readonly AutoResetEvent Wake = new AutoResetEvent(false);
        static readonly Stopwatch Clock = Stopwatch.StartNew();
        static readonly SpringState State = new SpringState(1);
        static Thread worker; static bool active; static string ip; static int port, ledCount, mapOffset; static bool mapReverse;
        static byte timeout; static ModeProfile profile; static float floor;
        static double updated, lastTick, meterStart; static long meterCount, sent;
        static byte[] r8 = new byte[1], g8 = new byte[1], b8 = new byte[1];
        static volatile byte[] _last;
        public static bool Active { get { lock (Gate) return active; } }
        public static double ActualFps { get; private set; }
        public static long Sent { get { return Interlocked.Read(ref sent); } }
        public static byte[] LastPacket { get { var p = _last; return p == null ? null : (byte[])p.Clone(); } }
        public static string ActiveMode { get { var p = profile; return p == null ? "" : p.Name; } }

        public static void Submit(string host, int udpPort, float[] r, float[] g, float[] b, int leds, int offset, bool reverse,
                                  byte timeoutSeconds, ModeProfile mode, float backlight)
        {
            lock (Gate)
            {
                bool reset = !active || ip != host || port != udpPort || State.Count != r.Length;
                if (reset) { State.Reset(); meterStart = Clock.Elapsed.TotalMilliseconds; meterCount = 0; ActualFps = 0; lastTick = Clock.Elapsed.TotalMilliseconds; }
                ip = host; port = udpPort; ledCount = leds < 1 ? r.Length : leds; mapOffset = offset; mapReverse = reverse;
                timeout = timeoutSeconds; profile = mode; floor = backlight;
                State.SetTarget(r, g, b);
                updated = Clock.Elapsed.TotalMilliseconds; active = true;
                if (worker == null) { worker = new Thread(Run) { IsBackground = true }; worker.Start(); }
                if (reset) Wake.Set();
            }
        }

        public static void Stop() { lock (Gate) { active = false; ActualFps = 0; State.Reset(); } Wake.Set(); }

        static void Run()
        {
            while (true)
            {
                int wait = 1000;
                lock (Gate)
                {
                    double now = Clock.Elapsed.TotalMilliseconds;
                    if (active && now - updated > 1100) { active = false; ActualFps = 0; State.Reset(); }
                    if (active)
                    {
                        double dt = now - lastTick; lastTick = now;
                        State.Step(dt, profile.Stiffness, profile.Damping, floor);
                        int zones = State.Count;
                        if (r8.Length != zones) { r8 = new byte[zones]; g8 = new byte[zones]; b8 = new byte[zones]; }
                        State.Render(r8, g8, b8);
                        var p = new byte[2 + ledCount * 3]; p[0] = 2; p[1] = timeout;
                        for (int led = 0; led < ledCount; led++)
                        {
                            int o = 2 + led * 3;
                            if (led >= zones) continue;     // past the zone count: black (array is zeroed)
                            int i = WledOutput.ZoneIndexForLed(led, zones, mapOffset, mapReverse);
                            p[o] = r8[i]; p[o + 1] = g8[i]; p[o + 2] = b8[i];
                        }
                        if (WledOutput.Send(ip, port, p) == null) { Interlocked.Increment(ref sent); meterCount++; _last = p; }
                        double elapsed = now - meterStart; if (elapsed >= 1000) { ActualFps = meterCount * 1000 / elapsed; meterCount = 0; meterStart = now; }
                        wait = Math.Max(1, (int)Math.Round(1000.0 / Math.Max(1, profile.Hz)));
                    }
                }
                Wake.WaitOne(wait);
            }
        }
    }
}
```

- [ ] **Step 5: Make `InterpolatedOutput.Stop()` also stop the spring output**

In `app/src/InterpolatedOutput.cs` change

```csharp
  public static void Stop(){lock(Gate){active=false;ActualFps=0;Blend.Clear();}Wake.Set();}
```

to

```csharp
  // Every existing stop path (blackout, release, hold, settings change, shutdown) also stops the
  // hyperhdr spring output, so no caller has to know which pipeline is active.
  public static void Stop(){lock(Gate){active=false;ActualFps=0;Blend.Clear();}Wake.Set();SpringOutput.Stop();}
```

- [ ] **Step 6: Run full build and tests**

Run: `./build.sh s84f-90`
Expected: exit 0, `PASS: spring output`, the existing interpolation loopback test still `PASS`, no `FAIL`.

- [ ] **Step 7: Commit**

```bash
git add app/src/SpringOutput.cs app/src/WledOutput.cs app/src/InterpolatedOutput.cs tests/SpringOutputTests.cs tests/Program.cs tests/LayoutTests.csproj
git commit -m "feat: spring output clock for the hyperhdr pipeline"
```

---

### Task 7: Wire the hyperhdr pipeline into the render loop

**Files:**
- Modify: `app/src/Program.cs` (static fields; video-plane capture call site ~line 866; smooth stage ~983–1115)
- Modify: `app/src/Lifecycle.cs` (`IdleStep` self-hold condition)

**Interfaces:**
- Consumes: `LinearZones`, `ZoneLayout.ExtractLinear`, `HyperColor.Process`, `PositionBlur`, `ModeProfile.Resolve`, `SpringOutput.Submit/LastPacket/Active`, `Config.Pipeline/Mode/HyperGamma/Backlight`, `RememberPayload`.
- Produces: `static string Ambilight.ActiveSource` (`"video_plane"`|`"ppi"`), `static string Ambilight.ActiveModeName`, `static int Ambilight.LinearStride` — read by Task 8.

- [ ] **Step 1: Add statics to `Program.cs`** (inside `static partial class Ambilight`, next to `_antiFlicker`/`_uiStartRequested` statics)

```csharp
        // ---- hyperhdr pipeline state (render thread only, except the volatile status strings) ----
        static LinearZones _lin;                 // this frame's linear zone colours
        static float[] _hr, _hg, _hb;            // processed targets (encoded 0..1)
        static PositionBlur _blur; static object _blurKey;
        static double _linMsSum; static int _linMsCount;
        public static volatile string ActiveSource = "video_plane";
        public static volatile string ActiveModeName = "";
        public static int LinearStride = 0;
```

- [ ] **Step 2: Capture site — compute the linear mean when hyperhdr + SDR**

At the video-plane call site (the statement `raw = layout.ExtractYuv(vr.Y, vr.C, vr.W, vr.H, …);` inside the `zswv` stopwatch), replace that statement with:

```csharp
                        if (cfg.Pipeline == "hyperhdr" && !cfg.Hdr)
                        {
                            if (LinearStride < cfg.ZoneSample) LinearStride = cfg.ZoneSample;
                            _lin = layout.ExtractLinear(vr.Y, vr.C, vr.W, vr.H,
                                                        vr.YStride, vr.CStride, LinearStride,
                                                        barTop, barBottom < 0 ? vr.H : barBottom,
                                                        barLeft, barRight < 0 ? vr.W : barRight);
                            raw = null;
                        }
                        else
                        {
                            _lin = null;
                            raw = layout.ExtractYuv(vr.Y, vr.C, vr.W, vr.H,
                                                    cfg.Saturation, cfg.WhiteR, cfg.WhiteG, cfg.WhiteB, cfg.Hdr, cfg.Gamut,
                                                    vr.YStride, vr.CStride, cfg.ZoneSample,
                                                    barTop, barBottom < 0 ? vr.H : barBottom,
                                                    barLeft, barRight < 0 ? vr.W : barRight);
                        }
```

Directly after `zMs = zswv.Elapsed.TotalMilliseconds;` add the adaptive stride (spec §6):

```csharp
                        if (_lin != null)
                        {
                            _linMsSum += zMs; _linMsCount++;
                            if (_linMsCount >= 30)
                            {
                                if (_linMsSum / _linMsCount > 12.0 && LinearStride < 6) { LinearStride++; L("hyperhdr: linear mean slow, sample stride -> " + LinearStride); }
                                _linMsSum = 0; _linMsCount = 0;
                            }
                        }
```

Any code between this call site and `goto smoothStage;` on the video-plane path that reads `raw` (e.g. `NoteContent`, median/luma for adaptive gamma, `MaybePost`) must be guarded with `if (raw != null)`; check each use of `raw` between the call site and the `goto smoothStage;` and add the guard where `raw` is dereferenced. The ppi path is unchanged (it always sets `raw = _ppiRaw`).

- [ ] **Step 3: Smooth stage — hyperhdr branch**

Directly after the `smoothStage:` label and its `// ---- 4. temporal smoothing ----` comment, insert:

```csharp
                    if (cfg.Pipeline == "hyperhdr" && !cfg.TestPattern && cfg.BarTest == 0)
                    {
                        ActiveSource = st.BackendActive != null && st.BackendActive.StartsWith("ppi", StringComparison.Ordinal) ? "ppi" : "video_plane";
                        ModeProfile prof = ModeProfile.Resolve(cfg.Mode, ActiveSource);
                        ActiveModeName = prof.Name;
                        LinearZones lin = _lin;
                        if (lin == null) { if (raw == null) goto afterOutput; lin = new LinearZones(raw.Count); lin.FromBytes(raw); }
                        int nz = lin.Count;
                        if (_hr == null || _hr.Length != nz) { _hr = new float[nz]; _hg = new float[nz]; _hb = new float[nz]; }
                        // stale fade (frozen picture) stays: it scales the linear gain
                        double dimT = 1.0;
                        if (cfg.StaleMs > 0 && st.LastContentChangeUtc != DateTime.MinValue &&
                            (DateTime.UtcNow - st.LastContentChangeUtc).TotalMilliseconds > cfg.StaleMs) dimT = cfg.StaleLevel;
                        staleDim += (dimT - staleDim) * ((dimT > staleDim) ? 0.35 : 0.06);
                        for (int zi = 0; zi < nz; zi++)
                        {
                            float r = lin.R[zi], g = lin.G[zi], b = lin.B[zi];
                            HyperColor.Process(ref r, ref g, ref b, cfg.CalRed, cfg.CalGreen, cfg.CalBlue, cfg.CalSat,
                                               cfg.CalRedTo, cfg.CalGreenTo, cfg.CalBlueTo, cfg.Gain * staleDim, cfg.HyperGamma, cfg.Backlight);
                            _hr[zi] = r; _hg[zi] = g; _hb[zi] = b;
                        }
                        object key = Tuple.Create(layout, prof.Sigma);
                        if (_blur == null || !Equals(_blurKey, key) || _blur.Count != nz)
                        {
                            double[,] rects = RectLayout.Enabled ? RectLayout.ActiveRectangles
                                : PositionBlur.RectsFromZones(layout.Zones, VideoPlaneCapture.PlaneW, VideoPlaneCapture.PlaneH);
                            _blur = new PositionBlur(rects, prof.Sigma); _blurKey = key;
                        }
                        _blur.Apply(_hr, _hg, _hb);
                        if (CanSend(cfg) && !_stopping)
                        {
                            SpringOutput.Submit(cfg.WledIp, cfg.WledPort, _hr, _hg, _hb, cfg.LedCount, cfg.MapOffset, cfg.MapReverse,
                                                (byte)cfg.WledTimeout, prof, (float)cfg.Backlight);
                            byte[] last = SpringOutput.LastPacket;
                            if (last != null) RememberPayload(cfg, last);
                        }
                        goto afterOutput;
                    }
```

Then, directly after the closing brace of the classic send block (the `if (CanSend(cfg)&&!_stopping) { … }` that ends with the `InterpolatedOutput.Submit` else-branch), insert the label:

```csharp
                afterOutput:
```

followed by whatever statement previously followed that block (the label must precede an existing statement; if the next line is `fsw.Stop();`, the label goes directly before it). Classic code between the label and the hyperhdr branch is unchanged.

Note on `goto afterOutput`: C# allows the forward jump, but locals declared between the hyperhdr branch and the label (e.g. `sMs`, `punchGain`) that are read after the label must be definitely assigned. If the compiler reports such a local, move its declaration above the hyperhdr branch with a neutral initial value (e.g. `double sMs = 0;`) and keep the original assignment in place.

Note on stale detection: `NoteContent(byte[] buf, Stats st)` must keep receiving the captured plane bytes on the hyperhdr path (it hashes the frame buffer, not zone colours). If its call on the video-plane path passes `raw`-derived data, pass `vr.Y` instead when `raw == null`, otherwise the stale fade would dim the strip after `staleMs`.

Note on `layout` dimensions: `RectsFromZones` uses `VideoPlaneCapture.PlaneW/PlaneH`, the dimensions both backends build their `ZoneLayout` with (Program.cs ppi branch and plane branch). If the plane branch builds `layout` with `vr.W/vr.H` instead, use `layout`'s own width/height source at that site: pass the same width/height the current `layout` was constructed with (store them in two statics `_layoutW/_layoutH` where `layout = new ZoneLayout(...)` is assigned, and use those here).

- [ ] **Step 4: IdleStep self-hold covers the spring output (`Lifecycle.cs`)**

In `IdleStep` replace `cfg.Interpolation && age >= 0 && age < 1000` with `(cfg.Interpolation || cfg.Pipeline == "hyperhdr") && age >= 0 && age < 1000`.

- [ ] **Step 5: Build and test**

Run: `./build.sh s84f-90`
Expected: exit 0, all `PASS`, no `FAIL`. Then read your diff and confirm: with `cfg.Pipeline == "classic"` no new code runs (only the guarded `raw != null` checks, which are true on that path).

- [ ] **Step 6: Commit**

```bash
git add app/src/Program.cs app/src/Lifecycle.cs
git commit -m "feat: hyperhdr pipeline in the render loop (linear mean, colour, position blur, springs)"
```

---

### Task 8: Status, Home Assistant API, settings page, docs, version

**Files:**
- Modify: `app/src/Telemetry.cs` (LiveStatus), `app/src/HaApi.cs`, `tests/HaApiTests.cs`
- Modify: `app/res/Settings.html`
- Modify: `docs/CONFIGURATION.md`, `CHANGELOG.md`, `docs/superpowers/specs/2026-11-05-hyperhdr-colour-pipeline-design.md` (HDR ruling)
- Modify: `app/tizen-manifest.xml`, `app/src/ServiceHeartbeat.cs`

**Interfaces:**
- Consumes: `Ambilight.ActiveSource`, `Ambilight.ActiveModeName`, `Ambilight.LinearStride`, `SpringOutput.ActualFps`.
- Produces: live status keys `pipeline`, `mode`, `active_mode`, `linear_stride`, `spring_fps`; `/api/ha` fields `pipeline`, `mode`, `active_mode`; POST accepts `mode`, `pipeline`.

- [ ] **Step 1: Extend `tests/HaApiTests.cs`** (append before the final `Console.WriteLine`)

```csharp
        var live2 = new Dictionary<string, object> { {"idle_state","sending"},{"active_mode","film"} };
        var set2 = new Dictionary<string, object> { {"outputEnabled",true},{"gain",1.0},{"pipeline","hyperhdr"},{"mode","auto"} };
        var s2 = HaApi.Status(live2, set2);
        Check((string)s2["pipeline"] == "hyperhdr" && (string)s2["mode"] == "auto" && (string)s2["active_mode"] == "film", "mode fields");
        var p2 = HaApi.ToPatch(new Dictionary<string, object> { {"mode","game"},{"pipeline","classic"} });
        Check((string)p2["mode"] == "game" && (string)p2["pipeline"] == "classic", "mode/pipeline patch");
        threw = false; try { HaApi.ToPatch(new Dictionary<string, object> { {"mode","cinema"} }); } catch (ArgumentException) { threw = true; }
        Check(threw, "unknown mode rejected");
        threw = false; try { HaApi.ToPatch(new Dictionary<string, object> { {"pipeline",1d} }); } catch (ArgumentException) { threw = true; }
        Check(threw, "non-string pipeline rejected");
```

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet build tests/LayoutTests.csproj -c Release --nologo && dotnet tests/bin/Release/net8.0/LayoutTests.dll`
Expected: FAIL with `KeyNotFoundException` for `pipeline`.

- [ ] **Step 3: Implement in `HaApi.cs`**

In `Status`, add to the returned dictionary:

```csharp
                {"pipeline", Convert.ToString(Get(settings, "pipeline", "hyperhdr"), CultureInfo.InvariantCulture)},
                {"mode", Convert.ToString(Get(settings, "mode", "auto"), CultureInfo.InvariantCulture)},
                {"active_mode", Convert.ToString(Get(live, "active_mode", ""), CultureInfo.InvariantCulture)},
```

In `ToPatch`, before the final `else throw`, add:

```csharp
                else if (kv.Key == "mode")
                {
                    string v = kv.Value as string;
                    if (v != "auto" && v != "film" && v != "standard" && v != "game") throw new ArgumentException("mode: auto, film, standard or game");
                    patch["mode"] = v;
                }
                else if (kv.Key == "pipeline")
                {
                    string v = kv.Value as string;
                    if (v != "hyperhdr" && v != "classic") throw new ArgumentException("pipeline: hyperhdr or classic");
                    patch["pipeline"] = v;
                }
```

- [ ] **Step 4: Live status in `Telemetry.cs`**

In the `LocalSettings.LiveStatus=new Dictionary<string,object> {` initializer, after the `idle_state`/`idle_reason`/`source` entries, add:

```csharp
                ,{"pipeline",cfg.Pipeline},{"mode",cfg.Mode},{"active_mode",cfg.Pipeline=="hyperhdr"?ActiveModeName:""},
                {"linear_stride",LinearStride},{"spring_fps",SpringOutput.ActualFps}
```

- [ ] **Step 5: Settings page**

In `app/res/Settings.html`, directly after the opening `<section><h2>Color and motion</h2><div class="grid">`, insert:

```html
<label>Processing<select data-setting="pipeline"><option value="hyperhdr">HyperHDR (linear mean, gamma, springs)</option><option value="classic">Classic TizenHalo</option></select></label><label>Mode<select data-setting="mode"><option value="auto">Auto · film for streaming apps</option><option value="film">Film · soft</option><option value="standard">Standard · HyperHDR default</option><option value="game">Game · fast</option></select><small>HyperHDR processing only.</small></label><label>HyperHDR gamma <output></output><input data-setting="hyperGamma" type="range" min="0.5" max="3" step="0.05"></label><label>Backlight floor<input data-setting="backlight" type="number" min="0" max="0.1" step="0.001"><small>Keeps LEDs from going fully dark. 0 = off.</small></label>
```

In the status-line JS (the code that appends `' · '+j.idle_state`), also append `' · '+j.active_mode` when `j.active_mode` is non-empty.

- [ ] **Step 6: Docs, spec ruling, version**

- `docs/CONFIGURATION.md`: add rows for `pipeline`, `mode`, `hyperGamma`, `backlight` (defaults and ranges from Global Constraints) and a short "Modes" table (values from Global Constraints); remove any rows for the four removed keys; in the Home Assistant API section add `pipeline`, `mode`, `active_mode` to GET and `mode`, `pipeline` to POST.
- `CHANGELOG.md`: add `## 1.3.0-kru5e (fork)` with: HyperHDR pipeline (linear-light mean, per-channel gamma, backlight, spring smoothing on a 50/60 Hz clock, anti-flicker), position-based blur that works with custom layouts, modes film/standard/game/auto, `/api/ha` mode control, `pipeline=classic` keeps v1.2.0 behaviour, removed unused phase-1 keys.
- Spec §5 (Einstellungsseite): replace "bei `hyperhdr` werden die unwirksamen Felder ausgegraut" with "der Hinweis „HyperHDR processing only“ kennzeichnet die Modus-Felder; die klassischen Felder bleiben sichtbar" (plan ruling: no field-disabling JS, YAGNI).
- Spec §3 (HyperColor, HDR bullet): replace the HDR paragraph with: "HDR: the hyperhdr pipeline uses the existing per-zone PQ/HLG decode and tone map (`ExtractYuv`) and linearises the resulting SDR zone colours with `SrgbToLinear16`, like the ppi path. A per-pixel PQ linearisation cost ~4× frame rate upstream and is out of scope."
- `app/tizen-manifest.xml` `version="1.3.0"`; `ServiceHeartbeat.Version = "tizenhalo-1.3.0-kru5e"`.

- [ ] **Step 7: Build, test, privacy, commit**

Run: `./build.sh s84f-90` → exit 0, `PASS: ha api`, no `FAIL`. Privacy check from Global Constraints prints nothing.

```bash
git add app/src/Telemetry.cs app/src/HaApi.cs tests/HaApiTests.cs app/res/Settings.html docs/CONFIGURATION.md CHANGELOG.md docs/superpowers/specs/2026-11-05-hyperhdr-colour-pipeline-design.md app/tizen-manifest.xml app/src/ServiceHeartbeat.cs
git commit -m "feat: mode/pipeline in status, HA API and settings page; docs; version 1.3.0"
```

---

### Task 9: TV rollout and Home Assistant (controller, with the user)

**Files:** none in the repo.

- [ ] **Step 1:** Sign `dist/TizenHalo-1.3.0-s84f-90.tpk` with the user's profile, install, run the service; `GET /api/status` shows `tizenhalo-1.3.0-kru5e`, the layout is still the imported one, `pipeline=hyperhdr`, `active_mode=standard` on a normal video, `fps` ≥ 18, `linear_stride` reported.
- [ ] **Step 2:** A/B with the user: switch `pipeline` classic ↔ hyperhdr via `POST /api/ha`, same scene.
- [ ] **Step 3:** DRM (Prime): `active_mode=film`, smooth, no dark/jumping LEDs (user's judgement).
- [ ] **Step 4:** Home button → hold ~5 s → WLED preset (log WLED `live` at 0.5 s).
- [ ] **Step 5:** Home Assistant: ask the user to add `active_mode, pipeline, mode` to `json_attributes` of the `rest` sensor and reload `rest`; then (after OK) create template select helper `Ambilight Modus` (options auto/film/standard/game, state `{{ state_attr('sensor.ambilight_status','mode') }}`, select_option → `rest_command.ambilight_set` with `body: {"mode": "{{ option }}"}`) and verify switching.
- [ ] **Step 6:** Push `feature/hyperhdr-pipeline` after a whole-branch privacy check (`git diff main...HEAD | grep -E '192\.168\.[0-9]+\.[0-9]+|100\.[0-9]+\.[0-9]+\.[0-9]+'` prints nothing).
