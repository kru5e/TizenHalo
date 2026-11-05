# Fork-Design: WLED-Freigabe, HyperHDR-artige Einstellungen, Home Assistant

Datum: 2026-11-05 · Fork: `kru5e/TizenHalo` (Basis `tenda96/TizenHalo` v1.1.3, MIT)

## Ziel

TizenHalo läuft auf einem Samsung S90D (Tizen 9) mit dem `s84f-90`-Profil bereits stabil
(Videobild 960×540, ~21 fps Aufnahme, 30 Hz Ausgabe, HyperHDR-Layout mit 240 LEDs importiert).
Der Fork macht daraus die einzige Ambilight-Lösung im Haushalt, ohne HyperHDR-Server:

1. Solange der TV ein Bild liefert, steuert TizenHalo den WLED-Streifen und überdeckt alles andere.
2. Liefert der TV kein brauchbares Bild, gibt TizenHalo den Streifen frei und WLED fällt von
   selbst auf seinen eigenen Zustand zurück (Preset, Effekt, Home-Assistant-Automationen).
3. Die Einstellungen, die man aus HyperHDR kennt (Bildbereiche, Glättung, Farbe, Balken),
   sind auf der Einstellungsseite des TV in diesen Begriffen bedienbar.
4. Home Assistant sieht, ob das Ambilight gerade sendet, und kann es schalten und dimmen.

Nicht-Ziele: HyperHDR auf einem Server, MQTT, eigene Lichteffekte, eine eigene HA-Integration
(Custom Component), neue Aufnahme-Methoden, Unterstützung weiterer TV-Modelle.

## Ausgangslage im Code

- `app/src/Program.cs`: Nach `BlankAfterNoFrameMs = 1100` ohne brauchbares Bild wird der Streifen
  geschwärzt und schwarz gehalten (`HoldBlackout`, Standby-Pfad ab Zeile ~424, „black is re-sent
  before the timeout expires“ laut `docs/TECHNICAL.md`). Genau das verhindert heute den Rückfall auf
  das WLED-Preset.
- Glättung: `alpha`, `alphaFast`, `alphaCut` (zeitskaliert), Interpolation `interpolation` /
  `outputFps` (30/60 Hz), `PacketInterpolator`.
- Farbe: `gain` (0,1–2), `gamma`, `black`, `saturation`, Kanal-Kalibrierung.
- Balken: `bars`, `barRows`, `barThresh`, `barTest`.
- Lokale API (`SettingsServer`, Port 8793): `GET /api/status`, `GET/POST /api/settings`,
  `GET/POST /api/layout`, `/api/preview`. Ohne Passwort, nur im LAN.
- Persistenz: `LocalSettings` (auf dem TV gespeichert, gewinnt über `config.json`).

## 1. Freigabe statt Schwarz halten (`idleBehavior`)

Neue Einstellung `idleBehavior`, Werte `release` (Standard im Fork) und `black` (bisheriges
Verhalten).

Bei `release`:

- Gründe für „kein brauchbares Bild“: Panel im Standby, kein Videobild (Home-Screen, Menü ohne
  Video), wiederholte Aufnahmefehler, Ausgabe per Einstellung oder HA abgeschaltet
  (`outputEnabled = false`).
- Neue Einstellung `releaseAfterMs` (Standard 5000, Bereich 1000–60000). Bis dahin hält der
  Dienst die letzten Farben (er sendet das letzte Bild weiter, damit WLED nicht schon nach dem
  1-s-Timeout zurückspringt). Kurze Aussetzer wie ein Szenenwechsel, ein App-Wechsel oder ein
  kurzes Menü lassen den Streifen also nicht auf das Preset flackern.
- Nach `releaseAfterMs` ohne brauchbares Bild sendet der Dienst **keine Pakete mehr**: kein
  Blackout-Paket, kein Nachsenden von Schwarz, die Interpolation stoppt. WLED verlässt den
  Echtzeitmodus nach dem Timeout-Byte (`wledTimeout`, 1 s) und stellt seinen vorherigen Zustand
  wieder her. Gesamt also etwa 6 s bis zum Preset.
- Ausnahme: Wird die Ausgabe abgeschaltet (`outputEnabled = false`, auch aus HA), gibt der Dienst
  sofort frei, ohne die 5 s zu warten.
- Beim Beenden des Dienstes (Terminate/Shutdown) gilt dasselbe: nichts mehr senden statt
  Blackout. Das Timeout-Byte sorgt dafür, dass der Streifen nie auf einer Farbe hängen bleibt.
- Sobald wieder ein brauchbares Bild kommt, sendet der Dienst sofort wieder und übernimmt WLED.
- Der Status (siehe Abschnitt 4) meldet `released` mit Grund.

Bei `black` bleibt alles wie in v1.1.3.

Abgrenzung DRM: Liefert der TV wegen Kopierschutz kein Videobild (`rc=-4`), greift wie bisher
der Ersatz über die Messpunkte (`ppi`). Das gilt als brauchbares Bild, es wird also nicht
freigegeben. Nur wenn auch der Ersatz nichts liefert, wird freigegeben.

## 2. HyperHDR-artige Einstellungen

### Bildbereiche

Bereits vorhanden: LED Studio mit Import von HyperHDR-LED-Listen. Keine Code-Änderung; die
Doku bekommt einen Abschnitt „HyperHDR-Layout übernehmen“.

### Glättung

Neue Felder auf der Einstellungsseite, Abschnitt „Glättung (wie HyperHDR)“:

| Feld | Schlüssel | Bereich | Wirkung |
|---|---|---|---|
| Einschwingzeit | `settlingMs` | 20–2000 ms | Zeitkonstante der Glättung für normale Bildänderungen |
| Einschwingzeit bei Szenenwechsel | `settlingFastMs` | 0–500 ms | dasselbe für harte Schnitte (Schwelle bleibt `alphaCut`) |
| Ausgabefrequenz | `outputFps` | 30 / 60 Hz | vorhanden, nur umbenannt angezeigt |

Umrechnung: Glättungsfaktor pro Bild `alpha = 1 − exp(−dt / τ)` mit `τ = settlingMs / 3`, so
dass nach `settlingMs` rund 95 % des Ziels erreicht sind (wie HyperHDRs „Settling time“). `dt` ist
der gemessene Abstand zwischen zwei Aufnahmen. Sind `settlingMs`/`settlingFastMs` gesetzt, ersetzen
sie `alpha`/`alphaFast`; sonst gilt das bisherige Verhalten. Die Umrechnung ist eine reine Funktion
und wird im Host-Test geprüft.

Code-Standard ist `settlingMs = 0` (= bisheriges `alpha`-Verhalten), damit Upstream-Verhalten
unverändert bleibt. Auf dem TV des Nutzers werden nach der Installation die Werte aus seiner
HyperHDR-Konfiguration (`smoothing`) gesetzt, sobald sie auslesbar ist; sonst 150 ms / 50 ms
(HyperHDR-Standard ist 150 ms).

### Anti-Flacker (aus HyperHDR übernommen)

HyperHDR unterdrückt kleine Schwankungen um wenige Stufen, die in dunklen Szenen als Flackern
sichtbar sind („Anti-flickering“). Übernommen als Filter auf den fertigen 8-Bit-LED-Werten:

| Feld | Schlüssel | Bereich | Wirkung |
|---|---|---|---|
| Anti-Flacker-Stufe | `antiFlickerStep` | 0–20 (0 = aus) | Änderungen eines Kanals um höchstens so viele Stufen werden zurückgehalten |
| Anti-Flacker-Zeit | `antiFlickerTimeoutMs` | 0–2000 ms | nach dieser Zeit wird auch eine kleine Änderung übernommen, damit langsame Verläufe nicht hängen |

Standard `antiFlickerStep = 0` (aus). Reine Funktion, im Host-Test geprüft.

### Farbe und Helligkeit

- `gain` heißt auf der Seite „Helligkeit Ambilight“ und ist der Regler für die absolute
  Ambilight-Helligkeit (auch aus HA, siehe Abschnitt 3).
- `gamma`, `black`, `saturation` und die Kanal-Kalibrierung bleiben; Startwerte aus der
  HyperHDR-Konfiguration (`color`), sobald auslesbar.
- Hinweis auf der Seite und in der Doku: WLEDs Master-Helligkeit skaliert Echtzeit-Daten, solange
  in WLED „Force max brightness“ (Config → Sync Interfaces → Realtime) aus ist. Empfohlen: an,
  dann regelt nur `gain` das Ambilight und Presets behalten ihre eigene Helligkeit. Das ist eine
  WLED-Einstellung, der Fork ändert sie nicht selbst.

### Schwarze Balken

Vorhanden (`bars`, `barRows`, `barThresh`). Es wird mit echtem Material getestet (2,39:1-Film,
4:3-Inhalt). Weitere Modi nach HyperHDR-Vorbild nur, wenn der Test Fehler zeigt — dann als eigene
Spezifikation.

## 3. Home Assistant

Die TV-API wird um einen kleinen, stabilen Endpunkt für HA ergänzt:

- `GET /api/ha` liefert:
  `{"state": "sending" | "released" | "paused", "reason": "...", "source": "video_plane" | "ppi" | "none",
  "capture_fps": n, "output_enabled": bool, "brightness": 10–200}`
  (`brightness` = `gain` × 100, also 10–200 %, 100 % = neutral).
- `POST /api/ha` mit `{"output_enabled": bool}` und/oder `{"brightness": 10–200}`.

Bewusst ein eigener Endpunkt statt `/api/status`, damit Änderungen an der Diagnose-Ausgabe HA nicht
brechen.

In HA (RESTful-Integration, YAML-only; Einrichtung über verwaltetes YAML mit Sicherung und
Konfigurationsprüfung, jede Änderung vorher mit dem Nutzer abgestimmt):

- `switch.ambilight` (RESTful Switch auf `output_enabled`)
- `sensor.ambilight_status` (`state`, Attribute `reason`, `source`, `capture_fps`)
- `rest_command.ambilight_set` (YAML-only, POST auf `/api/ha`)
- `number.ambilight_helligkeit` als Template-Helfer (Config Flow, Typ „Number“, 10–200 %): Zustand
  aus dem Attribut `brightness` von `sensor.ambilight_status`, `set_value` ruft
  `rest_command.ambilight_set` auf
- Ist der TV aus, sind die Entitäten `unavailable`; das ist gewollt und heißt „Ambilight aus“.

Bestehende Automationen („WLED & TV: Master Steuerung“, Lichtschwert) bleiben funktional; ob sie
Anpassungen brauchen, wird nach dem Test entschieden und mit dem Nutzer abgestimmt.

## 4. Profil und Status

- Kein neues Bauprofil: Das Profil `s84f-90` läuft auf dem S90D unverändert (Profile werden an
  mehreren Stellen fest geprüft; ein Duplikat brächte nur Risiko). Der S90D wird mit Messergebnis
  in `docs/DEVICES.md` als getestet für `s84f-90` eingetragen.
- `/api/status` und die Einstellungsseite zeigen `state`/`reason` aus Abschnitt 1.

## 4a. Spätere Kandidaten aus HyperHDR (Phase 2, erst nach dem TV-Test entscheiden)

- Balken-Modus „OSD“ (eingeblendete Menüs nicht als Bildinhalt werten), falls der Letterbox-Test
  Fehler zeigt.
- Mindesthelligkeit in dunklen Szenen („Backlight threshold“), falls schwarze Szenen zu dunkel
  wirken.
- Helligkeitsausgleich pro Farbe („Brightness compensation“).

## 5. Sicherheit

Unverändert: keine Authentifizierung, nur LAN. Neu nur `/api/ha` mit denselben Regeln. Im Repo
stehen keine IPs, Hostnamen oder Zertifikate (`.gitignore` deckt `*.p12`, `profiles.xml`,
`app/config.json` ab).

## 6. Tests

Host-Tests (`tests/LayoutTests.csproj`, `build.sh`):

- Freigabe-Logik als reine Zustandsfunktion: Eingaben (Zeit seit letztem Bild, Standby,
  `outputEnabled`, `idleBehavior`, `releaseAfterMs`) → Aktion (`send`, `hold`, `release`,
  `blackout`). Fälle für beide Modi, inklusive der Grenze bei genau `releaseAfterMs` und der
  sofortigen Freigabe bei `outputEnabled = false`.
- `settlingMs` → `alpha` für mehrere `dt`, inklusive Grenzen.
- Anti-Flacker: kleine Änderungen werden gehalten, große sofort übernommen, nach der Zeit auch kleine.
- `/api/ha`-Parser: gültige und ungültige Körper.

Auf dem TV (manuell, Ergebnis in `docs/DEVICES.md`):

1. Video läuft → WLED `live: true`, Quelle TV.
2. Home-Screen / Standby → während der ersten 5 s bleiben die letzten Farben, nach ≤ 7 s
   `live: false`, WLED zeigt sein Preset.
3. Netflix → Ersatz über Messpunkte, `source: ppi`.
4. Film mit Balken → obere/untere LEDs folgen dem Bild, nicht den Balken.
5. HA: Schalter aus → Freigabe; Helligkeit ändert sich sichtbar.

## 7. Bauen und Ausrollen

- .NET-8-SDK, `./build.sh s84f-90`; signieren mit dem Tizen-Profil des Nutzers, Installation per
  Tizen-CLI oder Apps2Samsung.
- Version `1.2.0` in `tizen-manifest.xml` (Tizen verlangt rein numerische Versionen; die
  Fork-Kennung steht im Changelog und in `/api/status`), App-ID bleibt `io.github.tenda96.TizenHalo`,
  damit Einstellungen und Layout beim Update erhalten bleiben.
- Nach erfolgreichem TV-Test: TizenAmbilight und TizenGlow auf dem TV deinstallieren.
