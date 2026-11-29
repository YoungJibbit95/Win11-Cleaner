# Umbau in einzeln geprüften PRs

## Ziel und verbindliche Grenzen

Win11 Cleaner wird eine native, deutschsprachige Windows-Anwendung für verständliche
Speicherbereinigung und weniger vermeidbare Hintergrundlast. Es gibt keine
Lüftersteuerung, Treiberinstallation, BIOS-/Spannungs-/Taktänderung, pauschale
Registry-Optimierung, Sicherheitsabschaltung oder RAM-Leerung. Eine geringere
Hintergrundlast kann Strom und Abwärme reduzieren; FPS- und Temperaturgewinne
werden ohne Hardwaremessung nicht versprochen.

Jeder Schritt wird geplant, implementiert, geprüft und erst dann in `main`
gemergt. Ein fehlgeschlagener Windows-Build oder Sicherheitstest blockiert den Merge.

## Stand der Umsetzung

| Schritt | Stand |
| --- | --- |
| 1. Native, lesende Grundlage | In [PR #1](https://github.com/YoungJibbit95/Win11-Cleaner/pull/1) implementiert, unter Windows und im plattformneutralen Kern geprüft und in `main` gemergt. |
| 2. Kontrollierte Speicherbereinigung | In [PR #2](https://github.com/YoungJibbit95/Win11-Cleaner/pull/2) implementiert, einschließlich nativer Datei- und Speicherungstests geprüft und in `main` gemergt. |
| 3. Hintergrundlast, Autostart und Profile | In [PR #3](https://github.com/YoungJibbit95/Win11-Cleaner/pull/3) implementiert, einschließlich Wiederherstellung und konkurrierender Registry-Änderungen geprüft und in `main` gemergt. |
| 4. Bedienbarkeit, Auslieferung und Abschlussprüfung | Implementiert. Windows-, UI- und Paketprüfungen sowie die Freigabe sind in [PR #4](https://github.com/YoungJibbit95/Win11-Cleaner/pull/4) nachvollziehbar. Die Veröffentlichung erfolgt nach dem Merge über den Main-Workflow; verfügbare Downloads stehen in den [Releases](https://github.com/YoungJibbit95/Win11-Cleaner/releases). |

Die Benutzerabläufe stehen im [Benutzerhandbuch](user-guide.md), die Änderungen
in [Version 2.0.0](../CHANGELOG.md) und der nachvollziehbare Veröffentlichungsablauf
in [Releases erstellen](releasing.md). Der vierte Schritt gilt erst mit grüner
Verifikation und geprüftem herunterladbarem Paket als abgeschlossen.

## Schritt 1: Native, lesende Grundlage

- .NET 10, WPF, getrennter plattformneutraler Kern und Windows-Adapter.
- Unslop-Design mit echten Werten, Tastaturbedienung und virtualisierten Listen.
- Begrenzte, abbrechbare Analyse alter Benutzer-Tempdateien und Fehlerberichte.
- CPU, RAM, Systemlaufwerk und Prozesslast ausschließlich lesend.
- Regressionsprüfungen sowie Windows-Build und native UI-Renderprüfung.
- Bisherige pauschalen Löschskripte und alte Binär-/Logdateien entfernen.

Abnahme: Build ohne Warnungen; Kern- und Windows-Tests erfolgreich; jede Seite
bei normaler und kleiner Fenstergröße gerendert, ohne Binding-Fehler.

## Schritt 2: Kontrollierte Speicherbereinigung

- Konkrete Dateivorschau und ausdrückliche Bestätigung der Auswahl.
- Ablaufzeit für Analyseergebnisse, erneute Prüfung unmittelbar beim Löschen.
- Handle-basierte Löschung mit Pfad-, Link-, Identitäts- und Altersprüfungen.
- Gesperrte oder veränderte Dateien überspringen; Abbruch zwischen Dateien.
- Lokaler Verlauf mit tatsächlichen Ergebnissen und verständlichen Fehlern.

Abnahme: Windows-Integrationstests mit isolierten Testdateien einschließlich
gesperrter, veränderter und verlinkter Dateien; keine rekursive Verzeichnislöschung.

## Schritt 3: Hintergrundlast, Autostart und Profile

- Nur ausdrücklich ausgewählte, unterstützte Hintergrundprogramme mit Windows-EcoQoS
  behandeln. Desktop verwendet EcoQoS; Gaming kann zusätzlich normale CPU-Priorität
  auf „Unter normal“ senken. Spiele, Audio-/Anrufprogramme und Sicherheitsprozesse
  gehören nicht zur Freigabeliste.
- Ausgangswerte vor der ersten Änderung dauerhaft sichern. Beim Beenden, beim
  nächsten Start nach einem Abbruch und bei Vordergrundnutzung wiederherstellen;
  erkannte fremde Änderungen erhalten und Konflikte sichtbar melden.
- Autostarts sichtbar machen und unterstützte Einträge des eigenen Benutzerkontos
  nach Vorschau deaktivieren beziehungsweise ohne Überschreiben wiederherstellen.
- Echte CPU-Beobachtungen vor und nach der Änderung samt Zeitfenster anzeigen.
  Wechselnde Arbeitslast erlaubt daraus keine kausale Leistungsbehauptung.

Präzisierung vor der Umsetzung: Energieplanwechsel entfallen, weil ein Plan auch
Kühlungsrichtlinien enthalten kann. Automatisches Schließen entfällt, weil dabei
Synchronisierung oder ungespeicherte Arbeit betroffen sein könnte. Die gezielte
Windows-Prozesseinstellung ist für diese Aufgabe der engere, rücknehmbare Eingriff.

Abnahme: geschützte Prozesse/Registrierungseinträge bleiben unangetastet;
Wiederherstellung prüft externe Änderungen; Fehler bleiben sichtbar.

## Schritt 4: Bedienbarkeit, Auslieferung und Abschlussprüfung

- Alle tatsächlichen Funktionen und Rückwege durchgehen; Fehlermeldungen und
  leere/abgebrochene Zustände prüfen.
- Portable Windows-Pakete, Prüfsummen und nachvollziehbare Build-Anleitung.
- Aktuelle README, Architektur-/Sicherheitsdokumentation, Änderungsprotokoll.
- Vollständiger Windows-Testlauf und visuelle Kontrolle der erzeugten UI-Bilder.

Abnahme: durchgehend grüne Prüfungen und herunterladbares, startfähiges
Windows-Paket. Reale Gaming-/Temperaturmessungen werden als Hardwareprüfung
kenntlich gemacht und nicht durch CI-Ergebnisse ersetzt.

## Fortsetzung: Systemlast mit weniger UI-Arbeit (Version 2.1.0)

Plan vor Umsetzung: Prozesszeilen anhand PID und Startzeit aktualisieren, nur
neue und beendete Instanzen hinzufügen beziehungsweise entfernen. Suche nach
Prozessname/PID, numerische CPU-/RAM-Sortierung und Eigenlast aus derselben
Messung sichtbar machen. Bestehendes Graphit-/Türkis-Design und echte Messwerte
beibehalten. Keine neuen schreibenden Windows-Funktionen.

Abnahme: Windows-UI prüft die echte Suchbindung, numerische Sortierung,
Auswahl bei wechselnder Last, Prozessende und PID-Wiederverwendung sowie
Eigenlast aus der Live-Messung. Bestehende Kern-, Integrations- und Paketprüfungen
müssen erfolgreich bleiben. Ein tatsächlicher Geschwindigkeitsvergleich mit
Version 2.0.0 auf Nutzerhardware bleibt ein separater Benchmark.

## Fortsetzung: GPU-Temperatur auf Anfrage (Version 2.2.0)

Plan vor Umsetzung: die vorhandene Windows-WDDM-Schnittstelle verwenden, keine
zusätzlichen Sensortreiber, keine Ausführung von Hilfsprogrammen, keine periodischen
GPU-Abfragen. Physische Adapter eindeutig beschriften, Treiberwerte nur als
Haupttemperatur in Celsius anzeigen, unbekannte Werte nicht ersetzen. Keine
Verwechslung mit CPU-Package, Hotspot oder GPU-Nummern im Task-Manager. Bestehende
Unslop-Gestaltung mit einer ruhigen Messwertanzeige beibehalten. Timeout sichtbar
machen, keine parallelen oder verspäteten Abfragen.

Abnahme: Windows-ABI, Einheiten und Adapterfilter testen, echte native Abfrage
auch auf Hardware ohne verfügbare Sensoren, UI-Smoke mit klar beschrifteten
Testdaten für Ergebnis, fehlende Werte, Doppelabfrage und Timeout. Bestehende
Kern-, Integrations- und Paketprüfungen müssen erfolgreich bleiben. Verfügbarkeit
und Genauigkeit auf realen Verbraucher-GPUs bleiben hardwareabhängig.
