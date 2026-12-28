# Leistung: Messgrundlage und Ergebnisse (1. November 2026)

Gehört zu [RefactoringAudit.md](RefactoringAudit.md) und [RefactoringSummary.md](RefactoringSummary.md). Alle Zahlen sind gemessen; wo etwas nicht gemessen werden konnte, steht es unter „Grenzen“.

## Bedingungen

| | |
|---|---|
| Rechner | AMD Ryzen 7 3700X (8 Kerne, 16 Threads), 32 GB RAM, NVIDIA GeForce RTX 5060 Ti 16 GB, Direct3D 12, Windows 11 Pro |
| Player | Release-Build (`WindowsPlayerBuild.Build`, kein Entwicklungs-Build), Unity 6000.6.6f1, URP 17.6.0, Scripting-Backend Mono, Fenster 1.600 × 900, VSync für die Messung aus |
| Vergleich | **1.0**: Code von `main` (`6c9acdd`) plus nur dem Messlauf; **neu**: Zweig `refactor/post-1.0-stabilization`. Beide Player je zweimal abwechselnd nach einem Aufwärmlauf, damit der Dateicache von Windows gefüllt ist |
| Karten | Grundorf (19 Kacheln, 1.095 Objekte, 60 Splines) und Berlin-Spandau (369 Kacheln, 29.450 Objekte, 2.486 Splines, 9.747 Objekte in Reihen, 1.447 angehängte Objekte, `[worldcoordinates]`) aus der OMSI-2-Installation; nicht weitergebbar, daher nur lokal |
| Ohne Unity | .NET Framework 4.8 mit `Editor.OMSI.dll` aus dem schnellen csc-Läufer, Mittelwert aus drei Läufen, wo nicht anders genannt |

## Szenarien und Verfahren

1. **Logik ohne Unity** (Messprogramm im Scratchpad, `Bench.cs`): Karte lesen, 2D-Caches der Splines, Reihen-Layout, lineare Objektsuche, Verweis-Index, Objekt verschieben/platzieren/löschen mit Undo/Redo und Größe des Undo-Schritts, Pinselstrich (Beginn, 30 Tupfer r = 25 m, Ende mit Anpassen an Straßen), Export. Läuft auf einem Wegwerf-Projekt im Scratchpad.
2. **Player** (`-benchmark bericht.txt`, im Repo, siehe DevelopmentSetup „Leistung messen“): Startzeit bis zur offenen Karte, Öffnen, Nachladen von Boden, Objekten und Umrissen; je 120 Bilder still und beim Verschieben von oben bei 0,1/0,4/2/8 m/px um die Kachel aus `-view`; je 120 Bilder Kreisen in 3D aus 300 und 1.500 m; 3D-Picking über 25 Strahlen; mit Projekt zehnmal das Auffrischen nach einer Objektbearbeitung (`RefreshAfterChange`, ohne Dateiänderung) samt zweitem Bild danach und dreimal der Verweis-Index.
3. **Aufschlüsselung** (nur in der Projektkopie, nicht im Repo): eine Klasse `Probe` misst einzelne Methoden (Renderer-`Update`/`LateUpdate`, `UpdatePlacements` in vier Teilen, die Schritte von `RefreshAfterChange`) und schreibt Mittelwerte ins Player-Log.
4. **Darstellung**: sechs Screenshots je Player (Grundorf von oben mit/ohne Texturen und in 3D, Spandau von oben, weit draußen bei 6 m/px, in 3D), pixelweise verglichen.

Aufruf (Spandau mit Wegwerf-Projekt, `Bench.omproj` mit `globalConfigPath` auf die Karte):

```bash
./Builds/Windows/OMSIMapWorks.exe -screen-width 1600 -screen-height 900 -screen-fullscreen 0 \
  -openProject "C:/temp/bench/Bench.omproj" -view 2402 11279 200 200 0.4 -benchmark "C:/temp/spandau.txt" -quit -logFile "C:/temp/spandau.log"
```

## Ergebnisse ohne Unity

| Wert | Grundorf 1.0 | Grundorf neu | Spandau 1.0 | Spandau neu |
|---|---|---|---|---|
| Karte lesen (warm) | 18 ms | 18 ms | 570 ms | 537 ms |
| Zusammenfassung im Speicher | 0,4 MB | 0,4 MB | 9,8 MB | 9,8 MB |
| 2D-Caches der Splines | 0,1 ms | 0,1 ms | 4,3 ms | 4,5 ms |
| Reihen-Layout (alle Reihen) | 0,1 ms | 0,1 ms | 6,4 ms | 7,1 ms |
| Verweis-Index (Median aus 3, erster Aufbau kalt) | 18 ms | 4 ms | 634 ms | 81 ms |
| Objekt verschieben (Bestätigen) | 13 ms | 14 ms | 18 ms | 19 ms |
| Objekt platzieren (erstes Mal, liest alle IDs) | 35 ms | 37 ms | 525 ms | 521 ms |
| Objekt platzieren (zweites Mal) | – | 6 ms | 10 ms | 13 ms |
| Undo-Schritt einer Platzierung | 180 KB | 180 KB | 519 KB | 519 KB |
| Undo / Redo Platzierung | 22 / 13 ms | 14 / 15 ms | 25 / 15 ms | 23 / 14 ms |
| Objekt löschen (mit Verweis-Index) | 36 ms | 27 ms | 594 ms | 117 ms |
| Pinsel-Tupfer r = 25 m (Median / p95) | 1,7 / 3,2 ms | 1,7 / 2,2 ms | 1,6 / 2,4 ms | 1,6 / 2,2 ms |
| Strichschluss (erstes Mal, lädt Kataloge) | 35 ms | 35 ms | 477 ms | 454 ms |
| Strichschluss (zweites Mal) | – | 21 ms | 23 ms | 21 ms |
| Export | 1,0 s | 0,2 s | 9,7 s | 2,0 s |

Der Export-Code ist unverändert; seine Zeit hängt am Dateicache (kalt beim ersten, warm beim zweiten Lauf) und ist keine Verbesserung.

## Ergebnisse im Player (A/B, je zwei Läufe)

Bildzeit Mittel / p95 in ms; Neuzeichnen von oben Mittel in ms; GC = Garbage-Collections in 120 Bildern.

### Berlin-Spandau mit Projekt

| Wert | 1.0 Lauf 1 | 1.0 Lauf 2 | neu Lauf 1 | neu Lauf 2 |
|---|---|---|---|---|
| Öffnen | 1,28 s | 1,26 s | 1,27 s | 1,27 s |
| Boden / Objekte / Umrisse geladen nach | 4,1 / 8,4 / 4,5 s | 4,1 / 8,0 / 4,5 s | 4,1 / 8,1 / 4,5 s | 4,0 / 7,9 / 4,4 s |
| **Auffrischen nach Bearbeitung, Mittel / erstes Mal** | 186 / 1.193 ms | 159 / 1.074 ms | 101 / 658 ms | 86 / 543 ms |
| **Zweites Bild danach, Mittel / max** | 173 / 210 ms | 141 / 158 ms | 78 / 109 ms | 77 / 102 ms |
| **Verweis-Index, Mittel aus 3 / erster (kalt)** | 763 / 849 ms | 692 / 702 ms | 340 / 822 ms | 339 / 810 ms |
| 3D-Picking je Strahl, Mittel | 4,1 ms | 3,4 ms | 3,9 ms | 3,4 ms |
| still, 0,4 m/px | 9,5 / 12,5 | 8,8 / 10,7 | 8,8 / 10,5 | 8,3 / 10,4 |
| verschieben, 0,1 m/px | 9,2 / 11,7 | 9,1 / 11,3 | 9,7 / 12,6 | 8,9 / 11,0 |
| verschieben, 0,4 m/px | 9,4 / 10,8 | 9,7 / 11,0 | 9,6 / 11,5 | 9,5 / 11,0 |
| verschieben, 2 m/px | 14,7 / 20,3 | 13,7 / 17,0 | 16,0 / 18,9 | 12,6 / 14,6 |
| verschieben, 8 m/px (Neuzeichnen, GC) | 16,8 / 19,9 (5,5 ms, 4) | 15,9 / 19,9 (5,6 ms, 5) | 15,7 / 17,6 (5,4 ms, 1) | 15,6 / 18,4 (5,4 ms, 1) |
| 3D, 300 m | 14,2 / 18,5 | 13,4 / 16,0 | 12,9 / 14,8 | 12,8 / 15,1 |
| 3D, 1.500 m | 13,7 / 17,3 | 11,8 / 14,0 | 11,7 / 13,3 | 11,8 / 14,6 |
| Speicher zuletzt: verwaltet / Heap / Unity | 134 / 567 / 807 MB | 129 / 599 / 797 MB | 146 / 565 / 800 MB | 138 / 583 / 799 MB |

Der erste Index-Aufbau einer Sitzung liest weiter alles (~0,8 s); die beiden folgenden brauchen bei „neu“ je ~0,1 s statt ~0,7 s. Das erste Auffrischen enthält einmalig `RefitTerrainAtJunctions` (~0,5–0,6 s, Kataloge und Zustand der Kreuzungsgelände), bei 1.0 zusätzlich das Neuschneiden aller Geländelöcher.

### Berlin-Spandau ohne Projekt

| Wert | 1.0 Lauf 1 | 1.0 Lauf 2 | neu Lauf 1 | neu Lauf 2 |
|---|---|---|---|---|
| Öffnen | 1,12 s | 1,09 s | 1,08 s | 1,25 s |
| Boden / Objekte / Umrisse geladen nach | 3,8 / 7,9 / 4,4 s | 3,8 / 7,9 / 4,3 s | 4,0 / 8,2 / 4,7 s | 4,1 / 8,0 / 4,6 s |
| still, 0,4 m/px | 8,7 / 10,3 | 8,5 / 10,6 | 8,7 / 10,7 | 8,8 / 10,5 |
| verschieben, 0,4 m/px | 9,4 / 10,9 | 9,4 / 11,0 | 9,7 / 11,3 | 10,0 / 12,3 |
| verschieben, 2 m/px | 12,8 / 15,3 | 12,9 / 15,7 | 12,5 / 14,7 | 12,7 / 14,9 |
| verschieben, 8 m/px (Neuzeichnen, GC) | 15,4 / 18,9 (5,3 ms, 4) | 15,3 / 18,1 (5,3 ms, 3) | 15,4 / 18,3 (5,2 ms, 0) | 16,0 / 19,2 (5,4 ms, 0) |
| 3D, 300 m | 12,4 / 14,2 | 12,4 / 14,3 | 12,1 / 13,7 | 12,1 / 14,2 |
| 3D, 1.500 m | 11,1 / 13,1 | 11,0 / 12,6 | 10,9 / 12,7 | 10,7 / 12,4 |

### Grundorf

| Wert | 1.0 Lauf 1 | 1.0 Lauf 2 | neu Lauf 1 | neu Lauf 2 |
|---|---|---|---|---|
| Öffnen | 0,30 s | 0,29 s | 0,30 s | 0,29 s |
| Boden / Objekte / Umrisse geladen nach | 1,4 / 1,9 / 1,3 s | 1,4 / 1,9 / 1,3 s | 1,7 / 2,0 / 1,4 s | 1,5 / 1,9 / 1,4 s |
| still, 0,4 m/px | 1,6 / 2,4 | 1,5 / 2,4 | 1,9 / 2,6 | 1,5 / 2,1 |
| verschieben, 8 m/px (GC) | 1,9 / 3,2 (6) | 2,0 / 3,0 (6) | 2,3 / 3,0 (0) | 1,8 / 2,5 (0) |
| 3D, 300 m | 4,0 / 5,5 | 3,3 / 4,2 | 3,5 / 4,6 | 3,2 / 3,7 |

Lesart: Bild-, Lade- und Neuzeichenzeiten liegen bei beiden Playern innerhalb der Streuung zwischen zwei Läufen desselben Players (bis ~2 ms je Bild, bis ~0,3 s beim Laden); die Änderungen zielten nicht darauf. Messbar besser sind die Bearbeitungswege und die Garbage-Collections beim Verschieben weit draußen.

## Aufschlüsselung (Spandau mit Projekt, Probe)

| Teil | 1.0 | neu |
|---|---|---|
| `UpdatePlacements` gesamt | 112–147 ms | 57–65 ms (erstes Mal 94 ms) |
| davon Reihen-Layout (nur wenn neu nötig) | 8–23 ms | 8–13 ms |
| davon Zählen der Arten | 60–67 ms | 21–23 ms |
| davon Objekte und Anhängsel | 43–60 ms | 30–33 ms |
| davon Reihen-Instanzen | 8–9 ms | 3–4 ms |
| `RefreshTerrainHoles` erstes Mal / danach | 542 / 26 ms | 13 / 11–13 ms |
| Kachelliste (`UpdateBrowserEntry` für alle) | 14–24 ms | 16–19 ms (unverändert) |
| `ApplySelection` | 7–18 ms | 8–9 ms (unverändert) |
| je Bild still: Objekte zeichnen (`LateUpdate`) | 2,1–2,2 ms | unverändert |
| je Bild still: Boden `Update` / Shell `LateUpdate` | < 0,2 ms | unverändert |

## Stufe 5: Platzierungen je Kachel und Sichtprüfung (2. November 2026)

Vergleich: **alt** = Player von `62a16b4` (Stufen 1–4), **neu** = Zweig `perf/placements-and-culling`. Gleiches Verfahren wie oben, je zwei Läufe abwechselnd nach einem Aufwärmlauf; Bildzeit Mittel / p95 in ms. Die Werte von „alt“ liegen etwas unter denen der Tabellen oben (anderer Tag, gleicher Rechner); verglichen wird nur innerhalb dieses Abschnitts.

### Berlin-Spandau mit Projekt

| Wert | alt Lauf 1 | alt Lauf 2 | neu Lauf 1 | neu Lauf 2 |
|---|---|---|---|---|
| Auffrischen nach Bearbeitung, Mittel / max | 535 / 5.010 ms¹ | 86 / 534 ms | 83 / 526 ms | 84 / 546 ms |
| **Zweites Bild danach, Mittel / max** | 73 / 83 ms | 70 / 76 ms | 8 / 15 ms | 7 / 9 ms |
| Verweis-Index, Mittel / max | 977 / 2.739 ms¹ | 316 / 762 ms | 334 / 805 ms | 323 / 771 ms |
| **still, 0,4 m/px** | 141 / 8,3¹ | 7,0 / 8,2 | 2,5 / 3,2 | 2,8 / 3,5 |
| **verschieben, 0,1 m/px** | 7,8 / 8,9 | 8,0 / 9,2 | 2,5 / 2,8 | 2,7 / 3,2 |
| **verschieben, 0,4 m/px** | 8,8 / 10,0 | 8,8 / 9,9 | 4,3 / 4,9 | 4,3 / 5,0 |
| verschieben, 2 m/px | 12,9 / 15,9 | 12,3 / 14,3 | 10,3 / 13,6 | 9,8 / 11,7 |
| verschieben, 8 m/px | 469 / 18,6¹ | 17,6 / 18,3 | 15,8 / 18,9 | 15,5 / 19,3 |
| **3D, 300 m** | 12,5 / 14,1 | 13,8 / 18,6 | 9,6 / 11,8 | 9,5 / 10,8 |
| 3D, 1.500 m | 10,9 / 12,6 | 11,2 / 12,7 | 9,6 / 11,3 | 10,0 / 11,4 |
| 3D-Picking je Strahl, Mittel / max | 3,2 / 5,5 ms | 3,4 / 5,9 ms | 3,2 / 4,2 ms | 3,4 / 4,7 ms |

¹ Einzelne Ausreißer im ersten Lauf (ein Bild bzw. ein Aufbau von mehreren Sekunden, kalter Dateicache); der zweite Lauf ist der Vergleichswert.

### Berlin-Spandau ohne Projekt

| Wert | alt Lauf 1 | alt Lauf 2 | neu Lauf 1 | neu Lauf 2 |
|---|---|---|---|---|
| Boden / Objekte / Umrisse geladen nach | 3,5 / 7,3 / 4,1 s | 3,4 / 7,2 / 4,1 s | 3,5 / 7,2 / 4,2 s | 3,5 / 7,7 / 4,2 s |
| **still, 0,4 m/px** | 7,6 / 9,0 | 7,3 / 8,5 | 2,5 / 3,1 | 2,7 / 3,6 |
| **verschieben, 0,1 m/px** | 7,5 / 9,0 | 7,6 / 8,9 | 2,3 / 2,8 | 2,4 / 3,1 |
| **verschieben, 0,4 m/px** | 9,6 / 11,9 | 8,5 / 9,5 | 4,1 / 4,6 | 4,3 / 5,0 |
| verschieben, 2 m/px | 15,0 / 24,9 | 12,1 / 13,5 | 10,1 / 12,5 | 10,6 / 12,9 |
| verschieben, 8 m/px (Neuzeichnen) | 15,5 / 18,6 (5,2 ms) | 14,7 / 17,0 (5,0 ms) | 14,7 / 16,5 (5,1 ms) | 14,9 / 18,0 (5,2 ms) |
| **3D, 300 m** | 11,8 / 13,5 | 11,7 / 13,2 | 8,4 / 9,7 | 8,8 / 10,1 |
| 3D, 1.500 m | 10,2 / 11,8 | 10,2 / 11,6 | 8,6 / 10,0 | 9,2 / 11,0 |
| Speicher zuletzt: verwaltet / Heap / Unity | 148 / 566 / 807 MB | 158 / 566 / 791 MB | 142 / 567 / 812 MB | 144 / 567 / 772 MB |

Grundorf: alle Werte innerhalb der Streuung (still 0,4 m/px 1,1–1,4 ms, 3D aus 300 m 2,9–3,3 ms bei beiden).

Lesart: Je weniger Kacheln im Bild sind, desto mehr spart die Sichtprüfung; bei 8 m/px ist ganz Spandau im Bild, dort bleibt alles gleich. Das Auffrischen selbst ändert sich nicht, weil der Renderer die Platzierungen erst im nächsten Bild baut; dieses Bild sinkt von ~70 auf ~8 ms, weil nur noch die bearbeitete Kachel neu gebaut wird.

## Laden großer Karten (4. November 2026)

Anlass: Beim Nutzertest stand das Fenster beim Öffnen von Berlin-Spandau teils ~10 s still („Not Responding“), und die Objekte erschienen 5–10 s nach dem Boden. Gemessen mit Sonden nur in der Projektkopie (Bilder über 200 ms mit den gemessenen Schritten, Zeitmarken ab dem Öffnen), Spandau je zweimal mit und ohne Projekt, warmer Dateicache:

| Zeit ab Öffnen | Ereignis |
|---|---|
| 0 s | `LoadMap` liest die Zusammenfassung im Hauptthread (~1 s, „Open map“ im Messlauf) |
| 2,3–2,7 s | ein Bild von 800–870 ms mit 33–34 Garbage-Collections und keinem gemessenen Schritt: die Hintergrund-Threads (Boden, Objekte, Umrisse) erzeugen so viel Müll, dass der Hauptthread auf den Garbage Collector wartet |
| 3,5–3,8 s | Boden fertig |
| 4,1–4,2 s | Umrisse gelesen |
| 4,3–4,5 s | Objekte gelesen: 872 Arten, 678 Texturen |
| 6,9–7,0 s | Objekte hochgeladen (in Schritten von wenigen ms je Bild) |
| 7,2–7,4 s | 42 weitere Arten (Reihen und Anhängsel) gelesen und hochgeladen |

Sonst kein Bild über 200 ms. Der lange Stillstand beim Nutzer passt zu kaltem Dateicache: Die OMSI-Installation liegt auf D:, einem Datenträger aus zwei Festplatten (Seagate 2 TB, Hitachi 1 TB). Die Zusammenfassung allein liest 329 Kacheldateien im Hauptthread; Objekte und Umrisse lesen dieselben Modelldateien gleichzeitig in zwei Threads. Der kalte Fall selbst ist nicht gemessen (den Dateicache von Windows zu leeren braucht Administratorrechte); belegt sind die Laufwerke und die warmen Zeiten.

Speicher, den die Ladeschritte auf Spandau anlegen (Messprogramm ohne Unity mit `Editor.OMSI.dll`, `AppDomain.MonitoringTotalAllocatedMemorySize`; die Textur-Zeile bildet nach, was `MapObjectRenderer.ReadTexture` tut):

| Schritt | Zeit | angelegt | Garbage-Collections | gelesene Dateien |
|---|---|---|---|---|
| Zusammenfassung lesen | 0,56 s | 202 MB | 36 | 12 MB Kacheln |
| `.sco` lesen und zerlegen (872 Arten) | 0,22 s | 48 MB | 7 | 2 MB |
| Meshes lesen und zerlegen | 0,51 s | 157 MB | 24 | 23 MB |
| Modellkatalog gesamt (`.sco`, Meshes, Zusammenführen; 631.369 Eckpunkte) | 0,76 s | 363 MB | 55 | 25 MB |
| Texturen lesen und dekodieren (678; 411 DXT unverändert, 267 dekodiert) | 0,67 s | 918 MB | 29 | 338 MB |
| Umrisskatalog (liest alle Modelle noch einmal) | 1,88 s | 409 MB | 49 | 25 MB |

Zusammen fast 1,9 GB kurzlebiger Speicher für eine Karte, deren Dateien rund 400 MB groß sind; dazu kommt der Boden.

### Schritt 1: Karte im Hintergrund öffnen (ADR 058)

Der Messlauf zählt seither jedes Bild vom Öffnen bis zum Ende des Ladens („Frames while opening and loading“); das erste Bild mit Unitys Start zählt nicht mit.

| Wert (Spandau ohne Projekt, warm, je zwei Läufe) | vorher | nachher |
|---|---|---|
| Öffnen bis zur Ansicht | 1,04–1,05 s, in einem einzigen Bild | 1,10–1,14 s, im Hintergrund |
| Längstes Bild beim Öffnen und Laden | mindestens 1,05 s (das Öffnen allein) | 723–737 ms (das Bild mit den Garbage-Collections) |
| Bilder über 1 s | mindestens 1 | 0 |
| Boden / Objekte / Umrisse geladen nach | 3,5 / 7,2–7,3 / 4,1–4,2 s | 3,5 / 7,2–7,3 / 4,0–4,3 s |
| Auffrischen nach Bearbeitung (mit Projekt) | 85 ms | 79–82 ms |

Nutzertest nach einem Neustart des Rechners (kalter Cache, Installation auf Festplatten): kein „Not Responding“ mehr, das Fenster lässt sich beim Öffnen verschieben; das erste Laden von Spandau dauert knapp 30 s.

### Lesen von der Festplatte (kalter Cache)

Ein Messprogramm liest die Dateien, die der Objekt-Renderer für Spandau braucht (872 `.sco`, ihre Meshes und 678 Texturen: 1.633 Dateien, 342 MB), am Windows-Cache vorbei (`FILE_FLAG_NO_BUFFERING`), also wie nach einem Neustart:

| Lesen | Zeit |
|---|---|
| wie bis Schritt 1: Reihenfolge eines `HashSet`, 1 Thread | 20,2–20,6 s |
| nach Pfad sortiert, 1 Thread | 18,5 s |
| sortiert, 4 Threads | 15,5 s |
| 8 Threads (sortiert / ungeordnet) | 13,3 / 13,9–14,4 s |
| 16 bzw. 32 Threads | 12,7–13,7 s |

Rund 12 ms je Datei, fast nur Suchzeit des Lesekopfs; die 342 MB selbst wären in etwa 3 s übertragen. Mehrere wartende Anfragen lassen die Platte eine kürzere Reihenfolge wählen (NCQ). Nur gebrauchte DDS-Mipmap-Stufen zu lesen spart kaum etwas (135 statt 139 MB); 200 MB der Texturen sind unkomprimierte BMP/TGA.

### Schritt 2: Objekte nahe dem Ausschnitt zuerst (ADR 059)

Spandau, warmer Cache, je zwei Läufe gegen den Player von Schritt 1:

| Wert | Schritt 1 | 8 Arbeiter, gleichzeitig mit dem Boden | 4 Arbeiter nach dem Boden (umgesetzt) |
|---|---|---|---|
| Boden fertig | 3,5–4,2 s | 5,9–6,4 s | 3,6–4,0 s |
| Objekte fertig | 7,2–8,3 s | 6,3–7,0 s | 6,9–7,3 s |
| Bilder beim Öffnen und Laden | 330–370 | 130–135 | 170–265 |
| Längstes Bild (ohne den ersten Lauf nach einem Build) | 709–862 ms | 1,1–2,0 s | 737 ms |

Gleichzeitig mit dem Boden verzögerten die Arbeiter dessen Lesen, und jedes Bild wurde teurer. Sonden zeigten warum: Garbage Collections halten alle Threads an, die Platzierungen wurden alle 0,5 s für fast jede Kachel neu gebaut (150–230 ms), und eine einzelne Art kann beim Hochladen 30–130 ms kosten (Komprimieren von BMP/TGA-Texturen auf dem Hauptthread). Seither lesen die Arbeiter erst nach dem Boden, laden erst nach seinem Aufbau hoch, und der Abstand zwischen zwei Neubauten der Platzierungen ist mindestens das Vierfache ihrer Dauer. Grundorf: Objekte nach 1,8–1,9 statt 2,0–2,2 s, Boden unverändert.

Nutzertest nach einem Neustart des Rechners (kalter Cache, Festplatten): Spandau lädt in 19,5 statt knapp 30 s (Stoppuhr), Texturen und Objekte erscheinen spürbar früher.

### Schritt 3: weniger Müll beim Laden

Speicher, den die Ladeschritte auf Spandau anlegen (Messprogramm ohne Unity wie oben, je zwei Läufe, gleich):

| Schritt | vorher | nachher | Änderung |
|---|---|---|---|
| Meshes zerlegen | 157 MB | 109 MB | `OmsiO3dMesh` legt Eckpunkte und Dreiecke in Endgröße an |
| Modellkatalog gesamt | 363 MB, 0,72–0,81 s | 148 MB, 0,50 s | dazu keine Arrays je Eckpunkt, kein `AddRange` mit Zwischenkopie |
| Texturen | 918 MB, 0,61–0,64 s | 679 MB, 0,56–0,59 s | DDS-Stufen bleiben in den Bytes der Datei (`SetPixelData` mit Versatz), unkomprimierte TGA ohne Zwischenpuffer |
| Umrisskatalog | 409 MB | 361 MB | über das schlankere Zerlegen der Meshes |
| Zusammenfassung | 202 MB | 202 MB | unverändert (verlustfreies Dateimodell, ADR 008) |

Im Player gegen `b267d43` (Spandau warm, je zwei Läufe mit und ohne Projekt): Objekte nach 6,9–7,1 statt 7,3–8,1 s, Umrisse nach 4,3–4,4 statt 4,5–5,1 s, Boden gleich (3,8–4,0 s), längstes Bild beim Laden 751–765 statt 751–862 ms, Bilder über 100 ms 6–7 statt 7–9. Sechs Ansichten und acht Bearbeitungsfälle pixelgleich mit `b267d43` (bis auf Ladezeiten in der Statuszeile und den Gelände-Fall).

Danach acht statt vier Arbeiter, die Umrisse in Ordnerreihenfolge: warm kein Unterschied (Boden 3,7–4,0 s, Objekte 6,8–7,2 s, längstes Bild 737–765 ms, beide je zwei Läufe), kalt lesen acht die Objektdateien in 13,5 statt 15,5 s (Messprogramm am Cache vorbei, siehe oben).

Weiter offen: `ShowMap` blockiert beim Öffnen von Spandau einmal ~425 ms (Ansichten, Projektbrowser, Umriss-Vorbereitung), die Zusammenfassung erzeugt beim Lesen ein Bild von ~460 ms Garbage Collection.

## Markierungen am Straßenstück: Geländeanpassung (14. Dezember 2026)

Gemessen im Player (Release-Build, Mono, Grundorf, Testprojekt im Scratchpad, 60-m-Stück mit Kreuzung #8988, Zweig `feature/junction-builder`, Stand `c4fbfc0` plus Änderungen aus ADR 106). Zeiten in Millisekunden aus dem Player-Log; die Geländeanpassung steht in Klammern.

| Vorgang | Vorher | Nachher |
|---|---|---|
| Punkt setzen | 485 (286) | 343 (130) |
| Punkt ziehen | 398 (262) | 272 (99) |
| Auto Both | 588 (340) | 393 (130) |
| Auto Teeth | 539 (317) | 329 (132) |

Ziel aus E8 war unter 300 ms je Vorgang; erreicht bei Punkt setzen und Punkt ziehen, nicht bei den beiden Auto-Vorgängen. Die Ergebnisse sind bitgleich zu vorher (Golden-Vergleich, Terrain-Dateien im Player nach Klickfolge und Neubau, 3D-Screenshots).

Restposten je Vorgang: `OmsiRoadPieceEditing.PlanMarkings` 78 bis 160 ms; `RebuildRoadPiece` 55 bis 208 ms (215-KB-`model.x` und Texturen in den neuen Ordner; `OmsiGeneratedObjectStore.Write` prüft jede Nummer mit `Directory.Exists`; Fahrplanzuordnung). Das `.x`-Parsen braucht unter Mono etwa 35 ms; ein schnellerer Parser wäre bei der Rundung riskant und ist nicht umgesetzt.

Grenzen: ein Rechner, eine Karte, ein Stück. Vorher und nachher mit demselben Testablauf gemessen.

## Abgenutzte Markierungen: Texturerzeugung (14. Dezember 2026)

Gemessen mit .NET (Angabe aus dem Testlauf), nicht im Player. Eine neue Textur (128 × 128 px, je Startwert und Farbe) kostet etwa 14 ms. Die Muster eines Startwerts werden einmal gerechnet und für alle Farben desselben Objekts weiterverwendet. Die letzten 12 fertigen Texturen liegen im Cache (`OmsiMarkingWear.Bitmap`); ein Neubau mit demselben Startwert holt sie ohne Rechnung. Eine Textur ist 49.206 Byte groß; jede Markierungsänderung baut in einen neuen Ordner mit bis zu drei davon (ADR 108).

Offen: Messung im Player-Log bei einer Markierungsänderung am Straßenstück, um den Anteil am Vorgang zu bestimmen.

## Markierungen am Straßenstück: Neubau (15. Dezember 2026)

Gemessen im Player (Release-Build, Mono, Grundorf, Testprojekt im Scratchpad, 60-m-Stück #8981 mit 11-m-Hauptstraße und 8-m-Seitenstraße, Modell 353 KB). Je Lauf drei Vorgänge nacheinander aus demselben Arbeitsstand: Auto (Both), Punkt setzen (`-markingClick`), Punkt ziehen (`-markingDrag`). Vorher = `main` a7fe9df (7 Läufe), nachher = Zweig `feature/marking-edit-speed` (4 Läufe), abwechselnd. Zeiten in Millisekunden aus der Zeile „Marking edit:“ des Player-Logs, Median (Spanne).

| Vorgang | Vorher | Nachher |
|---|---|---|
| Auto (erster Vorgang im Lauf) | 564 (455–1609) | 378 (333–441) |
| Punkt setzen | 353 (310–625) | 200 (149–267) |
| Punkt ziehen | 435 (370–689) | 224 (207–261) |

Anteile bei Punkt setzen und Punkt ziehen: Neubau des Stücks (`PlanMarkings`) vorher 199–317, nachher 33–62; Sitzung (`RebuildRoadPiece`) vorher 47–278, nachher 77–135 (unverändert, Dateien auf der Platte); Undo-Schritt und Auffrischen vorher 55–101, nachher 53–83, davon Geländeanpassung 43–75; Ziel neu lesen 4–34.

Unter Unitys Mono außerhalb des Players (`MonoBleedingEdge\bin\mono.exe`, gleiches Stück): `PlanMarkings` 266 → 25 ms; .NET 77 → 14 ms. Ursachen und Änderungen:

- Die Mündungsfläche wird bis 2 m Kantenlänge verfeinert. `Refine` suchte die längste Kante bei jeder Teilung über alle Dreiecke (quadratisch, über 80 % der Bauzeit). `OmsiEdgeRefinement` hält je Bereich von Dreiecken die längste Kante in einem Baum und überspringt Bereiche, die die Wahl des alten Durchlaufs nicht ändern können; Wahl, Reihenfolge und Toleranz bleiben gleich.
- `OmsiXWriter.Number` formatierte jede Zahl neu (benutzerdefiniertes Format, unter Mono langsam). Ein Modell schreibt etwa 33.000 Zahlen, davon 7.400 verschiedene, und ein Neubau fast dieselben. Der Text hängt nur von den Bits des Werts ab und wird je Thread gemerkt, bis 16.384 Werte; dann beginnt ein neues Wörterbuch (nicht `Clear()`, das die Felder des vollen behielte). Ein Straßenstück hat 3.863 bis 12.774 verschiedene Werte (Median 8.314, 83 Stücke der Installation), ein wiederholt bearbeitetes Stück bleibt also im Speicher. Höchstverbrauch je Thread etwa 1,0 MB (gemessen unter Mono: 16.384 Werte 1,00 MB; vorher bei 131.072 Werten 8,6 MB, nach `Clear()` blieben 4,5 MB belegt). Kosten der kleineren Grenze: `PlanMarkings` am Messstück gleich (Median 24,1–24,4 gegen 24,3–24,5 ms), alle 83 Stücke nacheinander geplant (Speicher beginnt oft neu) 4.606–4.652 gegen 4.516–4.529 ms (+2 %).
- `OmsiXMesh.Parse` liest reine Ziffernfolgen (Anzahlen, Indizes) direkt und jede andere Zahl einmal je Datei; Wiederholungen kommen aus einem Wörterbuch. Alle 3.053 `.x`-Dateien unter `Sceneryobjects` parsen unter Mono in 5,7 statt 7,5 s.

Bytegleichheit: Alle 119 Straßenstücke der Installation (Bremerhaven, „New map“, Test, Testprojekt), je als gespeichert und mit Markierungen neu geplant (Randlinie wie gespeichert, geschnitten, behalten), unter .NET und Mono: `.sco`, `model.x`, Texturen, Pfade, Anschlüsse und Mündungsdreiecke gleich zu `main`. Die 3.053 `.x`-Dateien parsen bitgleich. Im Player ergeben gleiche Klickfolgen mit altem und neuem Build dieselben drei Stückordner, dieselbe Arbeitskopie (Kacheln, Gelände) und ein byteidentisches Bildschirmfoto. Keine der Änderungen hängt vom Arbeitsstand ab; Undo und die Arbeitskopie (ADR 057) sind nicht betroffen. Nach dem Senken der Speichergrenze auf 16.384 erneut geprüft mit den 83 Stücken, die zu diesem Zeitpunkt in der Installation lagen (Testprojekt verkleinert): unter Mono und unter .NET je gleich zu `main`.

Verbleibend je Vorgang (Player, nachher): Sitzung 77–135 ms, fast nur Schreiben auf die Platte (`model.x` 1–20 ms, Texturen kopieren 6–35 ms, Ordner anlegen 1–52 ms, unter Mono außerhalb des Players gemessen); Geländeanpassung 43–75 ms, davon etwa 16–22 ms Umriss des neuen Stücks (`.x` parsen und Umriss verfolgen) und 22 ms Formen des Geländes. Unter 150 ms je Klick kommt man nur mit weniger Dateiarbeit je Neubau (etwa Texturen nicht jedes Mal kopieren); das ändert die geschriebenen Dateien und ist nicht umgesetzt. Der erste Vorgang eines Laufs bleibt langsamer (Sitzung 126–202 ms, Geländeanpassung 152 ms statt 43–75; Ursache nicht einzeln gemessen, vermutlich erstes Übersetzen des Codes und kalte Dateien).

Grenzen: ein Rechner, eine Karte, ein Stück; die Plattenzeiten streuen stark (anderer Unity-Prozess lief zeitweise).

## Markierungen am Straßenstück: Dateiarbeit und Objektkatalog (M0/M1, 15. Dezember 2026)

Gemessen im Player (Release-Build, Mono, Grundorf), Testprojekt im Scratchpad, neu aufgebaut wie oben: 180-m-Hauptstraße, Seitenstraße mit Einmündungsstück #8981 (Stück 31,9 m, `model.x` 372 KB, 4 Texturdateien mit 394 KB). Je Lauf aus demselben Arbeitsstand Auto (Both), Punkt setzen (`-markingClick 185 -100`), Punkt ziehen (`-markingDrag p0 188 -101`); vor jedem Lauf werden die Ordner `Road piece 8981*` gelöscht. Vorher = Zweig mit den Optimierungen von `PlanMarkings` plus Messpunkten (10 Läufe), nachher = mit M1 (8 Läufe), abwechselnd. Median in Millisekunden aus der Zeile „Marking edit:“, die seit M0 auch das Schreiben aufteilt (`OmsiGeneratedObjectWrite.Describe`), das erneute Lesen der Definition und die Zahl der Speicherbereinigungen nennt; die Dauer des Katalogs steht in der Zeile „Object origins:“.

**M0 – Aufteilung vorher** (Punkt setzen und ziehen zusammen, 20 Vorgänge):

| Posten | ms |
|---|---|
| Fertig (ganzer Vorgang) | 224,5 |
| Neubau (`PlanMarkings`) | 58,5 |
| Sitzung (`RebuildRoadPiece`) | 65,0 |
| davon Schreiben gesamt | 9,3 |
| – Ordner anlegen (Exists-Schleife, `CreateDirectory`) | 0,9 (erster Vorgang im Lauf 4,8) |
| – `model.x` schreiben | 1,8 |
| – Texturen kopieren (4 Dateien) | 4,5 (Ausreißer bis 60) |
| – eigene Dateien (Markierungstextur) | 0,6 |
| – `.sco` | 0,5 |
| `.sco` wieder einlesen (`PieceDefinition`) | 1,6 (Ausreißer bis 10) |
| Undo-Schritt und Auffrischen | 84,0, davon Geländeanpassung 74,0 |
| Ziel neu lesen | 12,0 |
| Speicherbereinigungen je Vorgang | 10 (Auto 15) |
| Installationsscan nach `PushSteps` (Hintergrund) | 4.264–9.176 ms je Schritt, liest alle 6.497 `.sco` |

Befund: Die Plattenarbeit in `Write` ist mit rund 9 ms klein; die früher genannten 77–135 ms für die Sitzung enthalten vor allem Lesen und Umnummerieren von Kachel und Fahrplänen sowie Wartezeit durch den Scan. Der Scan läuft bei jedem Schritt neu, über die drei Vorgänge eines Laufs ständig, und seine Zuweisungen lösen auf dem Hauptthread Speicherbereinigungen aus (Mono, Boehm, hält alle Threads an).

**M1 – vorher/nachher** (Median, ms):

| Vorgang | Vorher | Nachher |
|---|---|---|
| Auto (erster Vorgang im Lauf) | 433 | 417 |
| Punkt setzen | 212 | 178 |
| Punkt ziehen | 233 | 164 |

| Posten (Punkt setzen und ziehen) | Vorher | Nachher |
|---|---|---|
| Neubau | 58,5 | 40,5 |
| Sitzung | 65,0 | 50,0 |
| davon Schreiben | 9,3 | 7,2 (Ordner 1,0, `model.x` 1,6, Texturen 3,9 mit 4 Hardlinks statt Kopien, eigene Dateien 0,4, `.sco` 0,3) |
| `.sco` wieder einlesen | 1,6 | 0,6 (aus dem Speicher) |
| Undo-Schritt und Auffrischen | 84,0 | 70,0 (Gelände 74,0 → 63,0) |
| Ziel neu lesen | 12,0 | 5,5 |
| Speicherbereinigungen | 10 | 6 |
| Katalog nach dem Schritt (Hintergrund) | 4.264–9.176 ms, 6.497 Dateien | 173–280 ms, 0 Dateien gelesen (nur `Mapforge`-Ordner gelistet) |

Der Gewinn kommt vor allem daher, dass der Hintergrundscan entfällt: Neubau, Sitzung und Geländeanpassung werden ohne die Last des Scans und seiner Speicherbereinigungen schneller. Hardlinks sparen bei vier kleinen Texturen kaum Zeit (Kopie und Link liegen beide bei 4–6 ms, weil vor dem Link Länge, Zeit, Stichproben und Datei-ID geprüft werden); sie sparen Platz (394 KB je Version hier, 2,2 MB bei `str_betonplatten`). **Ziel unter 150 ms nicht erreicht** (164–178 ms). Verbleibend je Klick: Neubau ~40, Sitzung ohne Schreiben ~43 (Kachel und Fahrpläne parsen, Pfade umnummerieren, Arbeitskopie speichern), Geländeanpassung ~63, Ziel ~6 ms.

Bytegleichheit: Gleiche Klickfolge mit altem und neuem Player ergibt dieselben drei Stückordner (`diff -r` ohne Unterschied, 24 Dateien), dieselbe Arbeitskopie und ein byteidentisches Bildschirmfoto von oben und in 3D; ebenso eine Sternkreuzung (Straße mit `-roadPiece off`, dann `-markings`), zwei Kreuzungsordner und Arbeitskopie gleich. Im Player sind danach alle Grundtexturen der neuen Versionen Hardlinks innerhalb von `Mapforge\PerfTest` (Linkzahl 4 bzw. 2), die Quelldateien unter `Splines` behalten Linkzahl 1.

Grenzen: ein Rechner, eine Karte, ein Stück mit kleinen Texturen; die Plattenzeiten streuen (Ausreißer bis 60 ms beim Kopieren). Der erste Lauf nach dem Kopieren eines frisch gebauten Players war deutlich langsamer (bis 1.151 ms) und ist im Median enthalten.

## Verbleibende Engpässe

1. ~~`UpdatePlacements` baut nach jeder Bearbeitung alle Platzierungen neu~~ – seit Stufe 5 nur die geänderten Kacheln (Bild danach ~8 ms). Das Auffrischen selbst kostet auf Spandau weiter ~85 ms (Kachelliste, Umrisse, Geländelöcher, Auswahl).
2. Erster Verweis-Index einer Sitzung (~0,8 s) und einmalige Kataloge beim ersten Platzieren, ersten Pinselstrich und ersten Auffrischen (je ~0,5 s auf Spandau).
3. Ruhebild Spandau ~8,5 ms Hauptthread, davon ~2,2 ms Instancing-Aufrufe für alle Instanzen der Karte, der Rest Unitys Rendering und UI Toolkit. Seit Stufe 5 werden nur Instanzen sichtbarer Kacheln abgeschickt: bei 0,4 m/px ~2,5 ms je Bild.
4. Verschieben bei 8 m/px auf Spandau 15–16 ms je Bild, davon ~5,5 ms Neuzeichnen der Vektorebene.
5. Laden erzeugt ~450 MB kurzlebigen verwalteten Speicher; der Mono-Heap bleibt danach bei ~570–600 MB.

## Grenzen

- Kein Unity Profiler, Profile Analyzer oder Memory Profiler: Der Projektinhaber hatte den Editor offen, gemessen wurde mit Release-Playern aus einer Projektkopie. Render-Thread-Zeit, GC-Allokation je Bild und Grafikspeicher liefert ein Release-Player nicht (im Bericht „n/a“).
- Ein Rechner, eine Auflösung. Stadtückheim, ein dichtes Szenario mit vielen gleichen Objekten jenseits von Spandau, eine große erzeugte Kreuzung, Straßen-Vorschau beim Ziehen, Spurverbindungen, Markierungen und Kartenwechsel sind nicht als Szenario im Messlauf; die Straßen- und Kreuzungswege wurden in diesem Meilenstein nicht geändert. Verfahren für sie: im Player mit `-road`/`-testJunction`/`-markings` (DevelopmentSetup) und der Zeitmessung `Probe` einer Projektkopie wie oben.
- Kalte Dateicaches verzerren Ladezeiten stark (Grundorf einmal 27 statt 1,4 s); verglichen wurde nur nach einem Aufwärmlauf.
