# Win11 Cleaner

**Speicher freigeben und vermeidbare Hintergrundlast reduzieren.** Win11 Cleaner
ist eine native, deutschsprachige Anwendung für Windows 11. Du prüfst alte Dateien,
wählst passende Hintergrundprogramme aus und bestätigst konkrete Änderungen.
Die Anwendung steuert keine Lüfter und verändert keine Lüfterkurven.

## Herunterladen und starten

Öffne die [offiziellen Releases](https://github.com/YoungJibbit95/Win11-Cleaner/releases/latest)
und wähle das passende Paket für **Windows 11 x64**:

| Paket für Version 2.2.0 | Für wen? |
| --- | --- |
| `Win11Cleaner-2.2.0-win-x64-portable.zip` | Empfohlen. Enthält die benötigte .NET-Laufzeit; keine Installation der App oder einer zusätzlichen Runtime erforderlich. |
| `Win11Cleaner-2.2.0-win-x64-framework-dependent.zip` | Kleinerer Download, wenn die [.NET 10 Desktop Runtime für Windows x64](https://dotnet.microsoft.com/download/dotnet/10.0) bereits installiert ist. |

1. Lade das ZIP und `SHA256SUMS.txt` aus demselben Release.
2. Prüfe die Datei wie im [Benutzerhandbuch](docs/user-guide.md#download-prüfen) beschrieben.
3. Entpacke das gesamte ZIP in einen eigenen Ordner und öffne `Win11Cleaner.exe`.

Die Anwendung läuft mit deinem normalen Benutzerkonto. „Portable“ beschreibt den
App-Ordner: Verlauf und Wiederherstellungsdaten liegen zusätzlich unter
`%LOCALAPPDATA%\Win11Cleaner`. Bewahre diese Daten auf, solange du Änderungen
zurücknehmen möchtest. Die GitHub-Downloads **Source code** enthalten den Quellcode;
zum direkten Start verwendest du eines der oben genannten Pakete.

Die Anwendung ist nicht mit einem Herausgeberzertifikat signiert; Windows kann
beim Start warnen, deshalb prüfe die offizielle Releasequelle und die Prüfsumme.

## Was du damit machen kannst

| Bereich | Funktion und Wirkung |
| --- | --- |
| **Übersicht und Systemlast** | Reale CPU-, RAM- und Laufwerkswerte; laufende Prozesse mit Suche, numerischer CPU-/RAM-Sortierung und gemessener Eigenlast des Cleaners. |
| **Speicher** | Ältere temporäre Benutzerdateien, archivierte Fehlerberichte und Absturzabbilder analysieren, in der Vorschau prüfen und gezielt löschen. |
| **Gaming & Desktop** | Ausdrücklich ausgewählten, unterstützten Hintergrundprogrammen Windows-EcoQoS zuweisen. Gaming senkt zusätzlich deren normale CPU-Priorität auf „Unter normal“. |
| **Autostart** | Unterstützte Run-Einträge des eigenen Benutzerkontos sichern, entfernen und ohne Überschreiben fremder Änderungen wiederherstellen. |
| **Verlauf** | Ausgeführte Aktionen, tatsächliche Ergebnisse und übersprungene Dateien nachvollziehen; bei Bedarf als JSON exportieren. |

### Erst analysieren, dann bereinigen

Eine Analyse verändert keine Dateien. Nach der Auswahl von Bereichen öffnet
**Auswahl prüfen** die konkrete Dateivorschau. Erst nach deiner ausdrücklichen
Bestätigung beginnt die Bereinigung. **Gelöschte Dateien landen nicht im Papierkorb
und können durch dieses Tool nicht wiederhergestellt werden.**

Temporäre Dateien müssen mindestens sieben Tage, Fehlerberichte und Absturzabbilder
mindestens 30 Tage alt sein. Vor dem Löschen werden Alter, Identität und Pfad erneut
geprüft. Geänderte, gesperrte, verlinkte und nicht sicher zugängliche Dateien werden
übersprungen. Die Bereinigung ist auf lokale, fest verbundene NTFS-Laufwerke begrenzt.
Die angezeigten Bytes sind logische Dateigrößen; der freie Laufwerksspeicher kann
sich um einen anderen Betrag verändern.

### Hintergrundarbeit gezielt anpassen

Die Profile unterstützen zunächst **OneDrive, Dropbox und Epic Games Launcher**
an bekannten Installationspfaden. Die Auswahl ist anfangs leer. Downloads,
Synchronisierung und andere Aufgaben dieser Programme können langsamer werden.
Später gestartete Prozesse werden nicht automatisch aufgenommen.

Die ursprünglichen Werte werden vor der Änderung gesichert. Eigene Änderungen
werden über **Änderungen zurücknehmen**, bei Vordergrundnutzung und beim regulären
Beenden zurückgenommen. Nach einem unerwarteten Ende versucht die App dies beim
nächsten Start; offene Wiederherstellungen und Konflikte bleiben sichtbar.

Im Autostart sind bekannte Benutzereinträge von **Steam, Spotify und Discord**
mit unterstützten Pfaden und Startargumenten änderbar. Die Wirkung beginnt bei
der nächsten Anmeldung. Andere Einträge und Startquellen verwaltest du über
**Windows-Autostart öffnen**.

## Wirkung und Grenzen

Weniger Hintergrundarbeit kann die Leistungsaufnahme und Abwärme reduzieren.
Eine reine Dateibereinigung garantiert weder niedrigere Temperaturen noch mehr
FPS. Der CPU-Vergleich zeigt beobachtete Gesamtlast mit Messzeiten; er belegt keine
ursächliche Leistungssteigerung. **GPU-Temperatur** fragt in der Übersicht auf
Wunsch den vorhandenen Grafiktreiber ab. Die Verfügbarkeit hängt von Hardware
und Treiber ab; CPU-Package und Hotspot werden nicht gemessen. Die App fragt
Sensoren nicht automatisch ab und installiert keine Treiber.

Persönliche Dokumente, Downloads, Spielstände, Browserprofile, Shader-Caches,
Prefetch und Windows-Update-Daten gehören nicht zur Bereinigung. Es gibt keine
RAM-Leerung, pauschalen Registry-Tweaks, Sicherheitsabschaltung, Dienstedeaktivierung,
Treiberinstallation oder Änderung von Energieplänen, BIOS, Spannungen und Taktraten.
Spiele sowie Audio-, Anruf- und Sicherheitsprogramme gehören nicht zum Profilkatalog.

Die App installiert keinen Hintergrunddienst. Normale Messungen pausieren bei
minimiertem Fenster; die Prüfung aktiver Profile und ein laufender kurzer
CPU-Vergleich bleiben dann so lange wie nötig aktiv. Daten werden lokal verarbeitet.

## Anleitung und Projektinformationen

- [Benutzerhandbuch: Bedienung, Wiederherstellung, Aktualisierung und Entfernen](docs/user-guide.md)
- [Änderungen in Version 2.2.0](CHANGELOG.md)
- [Architektur und Windows-APIs](docs/architecture.md)
- [Sicherheitsmodell der Bereinigung](docs/safety-model.md)
- [Profile, Autostart und Wiederherstellung](docs/performance-and-recovery.md)
- [Unslop-Designrichtung](docs/design.md)
- [Umsetzung und Abnahmestand](docs/implementation-plan.md)
- [Paketbau und Releases](docs/releasing.md)

## Aus dem Quellcode starten

Für die Entwicklung benötigst du Windows 11 und das
[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).
Im entpackten oder geklonten Repository:

```powershell
dotnet build Win11Cleaner.slnx -c Release
dotnet run --project src/Win11Cleaner.App -c Release
```

Alternativ startet `run.bat` die Anwendung über das SDK. Die Testprogramme werden
direkt ausgeführt:

```powershell
dotnet run --project tests/Win11Cleaner.Tests -c Release
dotnet run --project tests/Win11Cleaner.Windows.Tests -c Release
```

Die Kerntests laufen auch auf Linux. Native Windows-Tests prüfen Dateizugriffe,
Prozesseinstellungen und Registrierungstransaktionen in isolierten Testumgebungen.
Der Windows-Workflow baut die WPF-App und prüft ihre Seiten und Dialoge in mehreren
Fenstergrößen. Das ersetzt keine Gaming- oder Temperaturmessung auf realer Hardware.

## Gestaltung und Lizenzhinweise

Die Oberfläche wurde mit der für WPF angepassten
[Unslop-Anleitung von Damir Sokolovsky (@heydamir)](https://github.com/heydamir/unslop)
gestaltet. Die Anleitung steht unter CC BY 4.0; Anpassungen und Hinweise zu .NET
stehen in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
Für den Projektcode ist derzeit keine eigene Lizenzdatei hinterlegt; aus der
Lizenz der Designanleitung folgt keine Lizenz für den Anwendungscode.
