# Phase 2: HyperHDR-Farbpipeline, Positions-Glättung und Modi

Datum: 2026-11-05 · Fork: `kru5e/TizenHalo`, Branch `feature/hyperhdr-pipeline` (baut auf
`feature/wled-release-ha`, Version 1.2.0, auf)

Quelle der Algorithmen: HyperHDR (`awawa-dev/HyperHDR`, MIT), Stand `main` b1451f2 vom 2026-11-01,
Dateien `ImageColorAveraging.cpp`, `InfiniteProcessing.cpp/.h`, `InfiniteHybridRgbInterpolator.cpp`,
`LedDevice.cpp`, `schema-smoothing.json`. Portierte Formeln stehen unten; die Copyright- und
Lizenzzeile von HyperHDR wird in `app/res/THIRD-PARTY.txt` ergänzt.

## Ziel

1. Die Farben sehen aus wie in HyperHDR (Mittelwert im linearen Licht, Gamma 1,5, Mindesthelligkeit).
2. Das Licht läuft flüssig, auch wenn wenige Messwerte pro Sekunde kommen (DRM): Feder-Glättung in
   einem festen Ausgabe-Takt, Anti-Flacker.
3. Keine einzelnen dunklen oder springenden LEDs: Mischung benachbarter LEDs nach **Position am
   Bildschirmrand**, auch bei eigenem Layout (HyperHDR-Import mit Lücke am Fuß).
4. Modi Film / Standard / Spiel und Auto, umschaltbar auf der Einstellungsseite und in Home Assistant.
5. Die bisherige Verarbeitung bleibt als „Klassisch“ wählbar.

Nicht-Ziele: 3D-Farb-LUT, HSV-Regler, Farbtemperatur, Effekte, Leistungsbegrenzer, neue
Aufnahme-Methoden, Änderung der Freigabe-Logik aus Phase 1.

## Ausgangslage im Code (v1.2.0)

- `ZoneEngine.ExtractYuv` mittelt Y/U/V-Codewerte pro Zone; Farbmatrix/HDR danach pro Zone.
- `Program.cs` „ADAPTIVE TEMPORAL SMOOTHING“: 8-Bit-EMA pro Aufnahme (`alpha`, `alphaFast`,
  `alphaCut`), dann `Colors.SpatialRing` auf einer Kopie — **nur ohne eigenes Layout**
  (`if (!RectLayout.Enabled)`), weil die LED-Reihenfolge bei eigenen Layouts nicht der Randreihenfolge
  entspricht.
- `WledOutput.BuildDrgbMapped`: gain, Luma-Gamma, Schwarzwert, Kalibrierung, Mapping → DRGB-Paket.
- `InterpolatedOutput` + `PacketInterpolator`: eigener Thread, blendet linear zwischen Paketen
  (30/60 Hz), stoppt 1100 ms nach dem letzten Paket.
- DRM-Ersatz (`PpiCapture`): 24 Messpunkte, linear um den Rand auf alle Zonen interpoliert.
- Phase-1-Freigabe (`ReleasePolicy`, `IdleStep`, `RememberPayload`, `HoldPossible`).

## 1. Neue Einstellungen

| Schlüssel | Werte | Standard | Bedeutung |
|---|---|---|---|
| `pipeline` | `hyperhdr` / `classic` | `hyperhdr` | Farb- und Glättungsverarbeitung |
| `mode` | `auto` / `film` / `standard` / `game` | `auto` | Modus (nur bei `pipeline=hyperhdr` wirksam) |
| `hyperGamma` | 0,5–3,0 | 1,5 | Gamma pro Kanal nach sRGB-Kodierung |
| `backlight` | 0–0,1 | 0,0039 | Mindesthelligkeit pro Kanal (0 = aus) |

Entfernt (waren in Phase 1 angelegt, aber ungenutzt): `settlingMs`, `settlingFastMs`,
`antiFlickerStep`, `antiFlickerTimeoutMs`. Gespeicherte Werte dieser Schlüssel werden beim Laden
ignoriert, nicht als Fehler gewertet.

Unverändert gültig auch bei `hyperhdr`: `gain` (Helligkeit), `calRed/Green/Blue`, `calSat`,
`calRedTo/GreenTo/BlueTo`, Balken-Erkennung, `outputEnabled`, Freigabe-Einstellungen.
Nur klassisch (bei `hyperhdr` nicht wirksam): `black`, `saturation`, `whiteR/G/B`, `gamma`,
`adaptiveGamma`, `alpha`, `alphaFast`, `punch`, `floor`, `spatial`, `interpolation`, `outputFps`.
`hyperhdr` nutzt stattdessen `backlight`, `calSat`, `hyperGamma` und den Modus (der bestimmt Glättung und Takt).

## 2. Modi

| Modus | Feder Steifigkeit / Dämpfung | Mischbreite σ (Anteil Randumfang) | Ausgabe-Takt |
|---|---|---|---|
| `film` | 60 / 16 | 0,030 | 50 Hz |
| `standard` | 150 / 26 (HyperHDR-Standard) | 0,015 | 50 Hz |
| `game` | 400 / 40 | 0,005 | 60 Hz |

`auto`: aktive Quelle `ppi` (DRM-Ersatz) → `film`, sonst `standard`. Der Wechsel wird beim nächsten
Ausgabe-Takt wirksam, ohne die Glättung zurückzusetzen.

Die Zahlen sind Startwerte; sie werden auf dem TV abgestimmt und nur in `ModeProfile.cs` gepflegt.

## 3. Komponenten (neue Dateien, alle rein/unit-testbar außer der Verdrahtung)

### `HyperColor.cs` — Farbmathematik

- `SrgbToLinear16`: 256 Einträge, `v=i/255; lin = v<=0.04045 ? v/12.92 : ((v+0.055)/1.055)^2.4`,
  gespeichert als `ushort(lin*65535+0.5)`.
- `LinearToSrgb(float)`: `v<=0.0031308 ? v*12.92 : 1.055*v^(1/2.4)-0.055`, über 512er-Tabelle mit
  linearer Interpolation.
- `ApplyGamma(float v, float gamma)`: `v^gamma` (512er-Tabelle, bei gamma=1 übersprungen).
- `ApplyBacklight(ref float r, g, b, float threshold)`: farbig, `c = max(c, threshold)`; 0 = aus.
- Lineare Kalibrierung: `calRed/Green/Blue` als Multiplikatoren, `calRedTo/GreenTo/BlueTo` als 3×3-Matrix
  (Spalten = Zielfarben/255, linearisiert), `gain` als Multiplikator, jeweils mit Clamp auf 0..1, alles
  vor der sRGB-Kodierung (Reihenfolge: Matrix → Kanalstärke → gain → encode → gamma → backlight).
- `calSat` wird nach dem Gamma als Sättigungsfaktor um die Helligkeit (max-Kanal) angewendet; 1 = aus.
- HDR: the hyperhdr pipeline uses the existing per-zone PQ/HLG decode and tone map (`ExtractYuv`) and linearises the resulting SDR zone colours with `SrgbToLinear16`, like the ppi path. A per-pixel PQ linearisation cost ~4× frame rate upstream and is out of scope.

### `ZoneEngine.ExtractLinear` — Mittelwert im linearen Licht

Neue Methode neben `ExtractYuv`, gleiche Signatur und gleiche Zonen-/Balken-Logik. Pro abgetastetem
Pixel (vorhandene Schrittweite `zoneSample`): YUV → R'G'B' (BT.709 limited range (HD/UHD-Quellen); der klassische Pfad nutzt weiter BT.601 wie upstream), drei
Tabellenzugriffe, Summen in `long`. Ergebnis: `float` linear 0..1 pro Zone und Kanal
(`LinearZones`: `float[] R,G,B`). Nur für `captureBackend = video_plane`.

Beim DRM-Ersatz (`ppi`) gibt es keinen Pixel-Mittelwert: Die Messwerte werden mit `SrgbToLinear16`
linearisiert und laufen ab der Kalibrierung durch dieselbe Kette.

### `PositionBlur.cs` — Mischung nach Bildschirmposition

- Eingabe: die Zonenrechtecke (Standardrahmen oder eigenes Layout, `hmin/hmax/vmin/vmax`).
- Pro Zone Mittelpunkt `(cx, cy)`; Projektion auf den Randumlauf `s ∈ [0,1)` im Uhrzeigersinn ab
  oben links, mit Seitenlängen im Verhältnis 16:9 (oben: `s = cx·w`, rechts: `w + cy·h`, unten:
  `w + h + (1-cx)·w`, links: `2w + h + (1-cy)·h`, normiert auf `2w+2h`; die Seite ist die, deren Rand
  dem Mittelpunkt am nächsten liegt).
- Gewichte `w_ij = exp(-d²/(2σ²))` mit `d` = kürzester Abstand auf dem Umlauf, nur für `d ≤ 3σ`,
  pro Zone normiert. Einmal pro Layout-/σ-Änderung berechnet, als dünne Liste gespeichert.
- Angewendet auf die **Zielfarben** (vor der Feder), im sRGB-kodierten Bereich nach Gamma.
- Zonen, deren Bildbereiche gleich sind (z. B. doppelte Zonen unter dem Fuß), bekommen dieselbe Position
  und mischen sich daher richtig. Die Lücke am Fuß ist ein Sprung in `s`, aber kein Sprung im Index.

### `SpringOutput.cs` — Feder-Glättung und Ausgabe-Takt (ersetzt den Interpolator bei `hyperhdr`)

- Eigener Thread wie `InterpolatedOutput`, Takt aus dem Modus. Zustand pro LED und Kanal:
  `cur`, `vel` (float). `SetTarget(float[] r,g,b, ...)` vom Render-Thread unter Lock.
- Pro Takt, `dt` in ms auf 0,001–100 begrenzt:
  `acc = k·(target−cur) − d·vel; vel += acc·dt/1000; cur += vel·dt/1000`;
  außerhalb `[backlight, 1]` → `vel = 0`, Clamp; Einrasten, wenn `|target−cur| < 0.000137` in allen
  Kanälen und `|vel| < 0.0005`.
- Anti-Flacker pro LED: gesendet wird `sent`, ersetzt durch `cur`, wenn `max_kanal |cur−sent|·255 > 0.49`;
  Byte = `round(sent·255)`.
- Danach Mapping auf die physischen LEDs (vorhandene Abbildung `mapOffset`/`mapReverse`/eigenes Layout)
  und DRGB-Paket mit dem Timeout-Byte aus `wledTimeout`.
- Selbst-Stopp 1100 ms nach dem letzten `SetTarget` (wie bisher), damit die Phase-1-Freigabe
  (Halten, dann Stille) unverändert funktioniert. `Stop()` leert den Zustand.
- Das zuletzt gesendete Paket wird als geklonte Referenz über die bestehende
  `RememberPayload`-Schnittstelle gemeldet (Referenzzuweisung, `IdleState` ist `volatile`), damit das
  Halten das richtige Bild wiederholt.
- `IdleStep` behandelt `SpringOutput` wie heute den Interpolator: kein Eingriff, solange er sich selbst
  hält (Alter < 1000 ms), danach `Stop()` und Halten bzw. Freigabe wie in Phase 1. Die Bedingung
  „Interpolation an“ wird dafür zu „Interpolator oder SpringOutput aktiv“.

### `ModeProfile.cs`

`ModeProfile Resolve(string mode, string activeSource)` → `{ Name, Stiffness, Damping, Sigma, Hz }`;
`auto` nach Abschnitt 2. Reine Funktion.

## 4. Datenfluss bei `pipeline=hyperhdr`

```
video_plane: ExtractLinear (Abtastbereiche nach Balken-Erkennung wie bisher) ─┐
ppi: Messwerte → linear (Balken-Verschiebung der Messpunkte wie bisher) ──────┴→
  Kalibrierung (linear) → sRGB-Kodierung → Gamma → Backlight → PositionBlur → SpringOutput.SetTarget
SpringOutput-Thread (50/60 Hz): Feder → Anti-Flacker → Mapping → DRGB → WLED
```

Bei `pipeline=classic` bleibt der Code-Pfad von v1.2.0 unverändert.

## 5. Schnittstellen

- `/api/status` und `/api/ha` bekommen `pipeline`, `mode` (eingestellt) und `active_mode`
  (aufgelöst, z. B. `film` bei `auto` + DRM).
- `POST /api/ha` akzeptiert zusätzlich `mode` (`auto|film|standard|game`) und `pipeline`
  (`hyperhdr|classic`); andere Werte → 400.
- Einstellungsseite: Abschnitt „Verarbeitung“ mit `pipeline`, `mode`, `hyperGamma`, `backlight`;
  der Hinweis „HyperHDR processing only“ kennzeichnet die Modus-Felder; die klassischen Felder bleiben sichtbar.
- Home Assistant: `select.ambilight_modus` als Template-Helfer (Optionen auto/film/standard/game,
  Zustand aus Attribut `mode`, Aktion `rest_command.ambilight_set` mit `body: {"mode": ...}`); das
  Sensor-Attribut `active_mode` kommt in die `json_attributes`-Liste. Die YAML-Änderung trägt der
  Nutzer ein; die Helfer legt der Controller nach Freigabe an.

## 6. Leistung

Pixel-Mittelwert: bei 960×540 und Schrittweite 3 rund 58 000 Pixel pro Bild (mit Balken weniger), je
Pixel YUV→RGB in Ganzzahlen und drei Tabellenzugriffe. Ziel: Aufnahmerate auf dem S90D bleibt
≥ 18 fps (heute ~21). Wird das verfehlt, erhöht `ExtractLinear` die Schrittweite automatisch auf 4,
und `/api/status` meldet die benutzte Schrittweite. Feder, Mischung und Anti-Flacker sind O(LEDs) pro
Takt (240 LEDs, vernachlässigbar).

## 7. Tests

Host-Tests (`tests/`):

- `HyperColor`: Tabellen an Stützstellen (0, 0,5, 1), Hin-und-Rück sRGB ↔ linear innerhalb ±1/255,
  Gamma 1,5 auf 0,5 = 0,3536, Backlight-Clamp, Kalibrier-Identität ändert nichts.
- `ExtractLinear`: einfarbige Flächen ergeben die Farbe; eine Zone halb schwarz/halb weiß ergibt
  linear 0,5 → sRGB ≈ 0,735 (statt 0,5 beim Codewert-Mittel).
- `PositionBlur`: Gewichte summieren zu 1; σ = 0 ist Identität; Umlauf oben links schließt; eine
  Layout-Lücke wird über Positionen, nicht Indizes, überbrückt; gleiche Rechtecke → gleiche Position.
- `SpringOutput`-Kern (als reine Klasse `SpringState`): Sprungantwort ohne Überschwingen > 1 %,
  95 % nach ≤ 0,5 s bei 150/26 (HyperHDR-Standard, gemessen ~0,46 s), Einrasten, Clamp an Backlight, Anti-Flacker hält Änderungen ≤ 0,49/255.
- `ModeProfile`: alle Modi, `auto` mit `ppi` → film, mit `video_plane` → standard, unbekannter Modus
  → standard.
- Einstellungen: neue Schlüssel validiert, entfernte Schlüssel in gespeicherten Dateien werden
  ignoriert.

Auf dem TV:

1. A/B: `pipeline` zwischen `hyperhdr` und `classic` umschalten, gleiche Szene.
2. DRM (Prime): flüssig, keine springenden oder dunklen LEDs; `active_mode = film`.
3. Aufnahmerate bei normalem Video ≥ 18 fps.
4. Phase-1-Verhalten unverändert: Home-Taste → 5 s halten → Preset.
5. HA: `select.ambilight_modus` schaltet den Modus, `active_mode` folgt.

## 8. Ausrollen

- Version 1.3.0 (`tizen-manifest.xml`), `ServiceHeartbeat.Version = "tizenhalo-1.3.0-kru5e"`.
- Signieren mit dem Profil des Nutzers, Installation über Tizen-CLI; Einstellungen und Layout bleiben.
- Startwerte: Gamma/Glättung aus der HyperHDR-Konfiguration des Nutzers übernehmen, sobald lesbar;
  sonst die Werte aus Abschnitt 1 und 2.
- Keine IPs, Zertifikate oder persönlichen Daten im Repo.
