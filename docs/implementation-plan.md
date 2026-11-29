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

- Ausgewählte normale Benutzeranwendungen geordnet schließen, ohne Zwangsabbruch.
- Autostarts sichtbar machen und ausgewählte unterstützte Änderungen rückgängig machen.
- Vorhandene Windows-Energiepläne bewusst wählen; vorherigen Zustand sichern.
- Gaming-/Desktop-Sitzung mit ausdrücklichen Änderungen und Wiederherstellung.
- Vorher-/Nachher-Messung mit klaren Messbedingungen und Grenzen.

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
