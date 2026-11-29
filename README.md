# Win11 Cleaner

Eine native Windows-Anwendung für verständliche Speicherbereinigung und weniger
vermeidbare Hintergrundlast beim Gaming und am Desktop.

## V2: Bereinigung und gezielte Hintergrundprofile

Der Umbau ersetzt die bisherige Python-Konsole durch **C# / .NET 10
und WPF**. Die Anwendung arbeitet als normaler Benutzer und installiert keinen
Hintergrunddienst. Die Anwendung bietet:

- eine deutsche Oberfläche mit Übersicht, Speicheranalyse und Systemlast;
- abbrechbare Analyse alter temporärer Dateien und alter Fehlerberichte;
- Dateivorschau und gemessene Größen statt pauschaler Speichergewinn-Angaben;
- reale CPU-/RAM-/Laufwerkswerte und nach CPU sortierte Prozesse;
- gedrosselte Messungen, die beim Minimieren normalerweise pausieren;
- Tastaturfokus, native Fensterbedienung und Unterstützung für Systemkontrast;
- gezielte Kategorieauswahl, erneut geprüfte Dateivorschau und ausdrücklich
  bestätigte Einzeldatei-Bereinigung;
- einen lokalen Verlauf mit tatsächlichen Ergebnissen und optionalem JSON-Export;
- Desktop-/Gaming-Profile für bewusst ausgewählte unterstützte Hintergrundprogramme;
- gesicherte Ausgangswerte und Rücknahme beim Beenden, Vordergrundwechsel oder
  nächsten Start nach einem Abbruch;
- Autostart-Übersicht mit gesichertem Entfernen und Wiederherstellen bekannter
  Benutzereinträge;
- echte CPU-Beobachtungen vor und nach einer Profiländerung.

Eine Analyse verändert keine Dateien. Über **Auswahl prüfen** öffnest du die
konkrete Löschvorschau. Erst nach ausdrücklicher Zustimmung werden die dort
aufgelisteten Dateien endgültig gelöscht; es gibt dafür keine Rückgängig-Funktion.
Gesperrte, geänderte oder neu erstellte Dateien werden übersprungen. Die
automatische Bereinigung ist auf lokale NTFS-Laufwerke begrenzt.

Die Profile verwenden Windows-EcoQoS für passende Hintergrundprogramme.
Gaming senkt bei diesen Prozessen zusätzlich eine normale CPU-Priorität auf
„Unter normal“. Spiele und Audio-/Anrufprogramme werden nicht behandelt.
Die anfängliche Freigabeliste umfasst OneDrive, Dropbox und Epic Games Launcher
an bekannten Installationspfaden. Downloads und Synchronisierung können länger
dauern. Es gibt keine automatische Auswahl und keinen pauschalen „Boost“.

Der Autostart zeigt vorhandene Run-Einträge. Bekannte Einträge von Steam,
Spotify und Discord lassen sich nach Vorschau im eigenen Benutzerkonto ändern.
Andere Quellen bleiben in der Windows-Verwaltung. Die tragbaren Pakete folgen im
abschließenden Auslieferungs-PR; der Ablauf steht im [Umsetzungsplan](docs/implementation-plan.md).

## Sicherheitsgrenzen

Keine Lüftersteuerung. Keine RAM-Leerung, Registry-„Booster“, Defender-Abschaltung,
Dienstedeaktivierung, Treiberinstallation oder Änderung von BIOS, Spannungen und
Taktraten. Windows-Update-Daten, Prefetch, Shader-Caches, Spielstände,
Browserprofile und persönliche Dokumente werden nicht pauschal bereinigt.

Die Analyse betrachtet nur fest definierte Benutzerpfade. Dateien in Temp müssen
mindestens sieben Tage, Fehlerberichte und Absturzabbilder mindestens 30 Tage alt
sein. Links, Junctions und ungeeignete Pfade werden ausgeschlossen. Die angezeigte
Größe ist die logische Dateigröße; sie ist keine Garantie für die physisch frei
werdenden Blöcke eines komprimierten oder gemeinsam genutzten Dateisystems.

Weniger Hintergrundlast kann Stromaufnahme und Abwärme reduzieren. Eine reine
Dateibereinigung garantiert weder niedrigere Temperaturen noch mehr FPS.
Temperaturen bleiben ohne geeignete Sensorquelle als nicht verfügbar gekennzeichnet.

## Starten und entwickeln

Voraussetzung: Windows 11 und ein [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
dotnet build Win11Cleaner.slnx -c Release
dotnet run --project src/Win11Cleaner.App -c Release
```

Alternativ `run.bat` im Repository öffnen. Die Anwendung benötigt keine
Administratorrechte. Die alte Python-Version bleibt in der Git-Historie erhalten.

```powershell
dotnet run --project tests/Win11Cleaner.Tests -c Release
dotnet run --project tests/Win11Cleaner.Windows.Tests -c Release
```

Die Kern-Tests laufen auch auf Linux. Der Windows-CI-Job baut alle Projekte,
führt die nativen Tests aus und rendert jede WPF-Seite in zwei Fenstergrößen.
Die Bilder werden als GitHub-Actions-Artefakt bereitgestellt.

## Aufbau und Gestaltung

- [Architektur und Windows-APIs](docs/architecture.md)
- [Sicherheitsmodell und Grenzen der Bereinigung](docs/safety-model.md)
- [Profile, Autostart und Wiederherstellung](docs/performance-and-recovery.md)
- [Unslop-Designrichtung](docs/design.md)
- [Schrittweise Umsetzung und Abnahmekriterien](docs/implementation-plan.md)
- [Anerkennung externer Quellen](THIRD_PARTY_NOTICES.md)

Die Gestaltung folgt der für WPF angepassten
[Unslop-Anleitung von Damir Sokolovsky](https://github.com/heydamir/unslop), CC BY 4.0.
