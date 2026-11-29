# Pakete bauen und Releases veröffentlichen

Die Anwendung wird als zwei Windows-x64-ZIPs ausgeliefert. Der Workflow
[Build and verify](../.github/workflows/ci.yml) baut und prüft beide Varianten.
Eine neue Veröffentlichung entsteht automatisch nach einem erfolgreichen
`push` auf `main` im Repository `YoungJibbit95/Win11-Cleaner`, sofern für die
Projektversion noch kein Release oder Tag existiert.

## Die vier Release-Dateien

Für die in `Directory.Build.props` gesetzte Version `2.0.0`:

| Datei | Zweck |
| --- | --- |
| `Win11Cleaner-2.0.0-win-x64-portable.zip` | Standarddownload mit enthaltener .NET-/WPF-Laufzeit. Start ohne gesonderte Runtime- oder App-Installation. |
| `Win11Cleaner-2.0.0-win-x64-framework-dependent.zip` | Kleineres Paket; benötigt die .NET 10 Desktop Runtime für Windows x64. |
| `release-manifest.json` | Version, vollständiger Quellcommit, Architektur, SDK- und Runtime-Pack-Versionen sowie Größe und SHA-256 der beiden ZIPs. |
| `SHA256SUMS.txt` | SHA-256 der beiden ZIPs und des Release-Manifests. |

`Win11Cleaner.exe` liegt direkt auf der obersten Ebene jedes entpackten ZIPs.
Die zugehörigen DLLs, Konfigurationen und gegebenenfalls Laufzeitdateien bleiben
im selben Paket. Es handelt sich nicht um eine einzelne EXE, einen Installer
oder eine getrimmte WPF-Auslieferung.

Jedes Paket enthält außerdem `START-HIER.txt` mit dem passenden Startabschnitt
und dem Benutzerhandbuch, `BUILD-INFO.json`, `THIRD_PARTY_NOTICES.md` sowie
`licenses/<Runtime-Pack-ID>/<Version>/` mit den unveränderten Lizenz- und
Hinweisdateien der exakt aufgelösten Microsoft-Runtime-Packs. Beim kleineren
Paket kennzeichnet `BUILD-INFO.json`, dass diese Laufzeiten nicht mitgeliefert werden.

„Portable“ bedeutet hier einen frei entpackbaren App-Ordner. Die Anwendung
speichert Verlauf und Wiederherstellungsdaten weiterhin unter
`%LOCALAPPDATA%\Win11Cleaner`. Dies steht auch in der Downloadanleitung.

## Lokal bauen und prüfen

Voraussetzungen sind Windows x64, ein stabiles .NET 10 SDK, Git und PowerShell 7.
Für die zusätzliche unabhängige Bundle-Prüfung wird Python 3.11 oder neuer
benötigt. Benutzer der fertigen Pakete benötigen weder Git noch Python noch ein SDK.

Verwende einen sauberen Checkout des gewünschten Commits. Führe im Repository
zuerst den Build und die beiden Testprogramme aus:

```powershell
dotnet build Win11Cleaner.slnx -c Release
dotnet run --project tests/Win11Cleaner.Tests -c Release --no-build
dotnet run --project tests/Win11Cleaner.Windows.Tests -c Release --no-build
```

Erstelle anschließend die beiden Pakete:

```powershell
$packageCommit = (git rev-parse HEAD).Trim()
pwsh ./scripts/package.ps1 -Commit $packageCommit -OutputDirectory artifacts/packages
python scripts/publish_release.py --directory artifacts/packages --commit $packageCommit
```

`scripts/package.ps1` liest die Version standardmäßig aus `Directory.Build.props`.
Ein optionales `-Version 2.0.0` muss exakt dazu passen. `-Commit` muss der
vollständige SHA des ausgecheckten Quellstands sein. Die einzige unterstützte
Konfiguration ist `Release`; die Zielarchitektur ist `win-x64`.

Das Script veröffentlicht mit `dotnet publish` beide Varianten, prüft deren
Dateien und Runtime-Konfiguration, erzeugt ZIPs, entpackt diese in eigene
Verzeichnisse und startet **die EXE aus jedem fertigen ZIP** im UI-Prüfmodus.
Die Testpfade enthalten absichtlich Leerzeichen. Ein erfolgreicher Build allein
reicht nicht als Paketnachweis. Erst wenn beide entpackten Varianten ihre Prüfung
bestehen, werden die vier Release-Dateien nach `artifacts/packages` übernommen.

Vorhandene Ausgabedateien werden nicht überschrieben. Für einen erneuten lokalen
Versuch verwende ein neues Ausgabeverzeichnis, beispielsweise
`-OutputDirectory artifacts/packages-retry`. Zwischendateien liegen unter
`artifacts/package-work/<Kennung>`, die Start- und UI-Prüfergebnisse unter
`artifacts/package-verification/<Kennung>`.

Die abschließende Python-Prüfung ohne `--publish` kontaktiert GitHub nicht. Sie
prüft unter anderem Version, Commit, Architektur, Dateinamen, Paketmodus,
Dateigrößen, alle aufgeführten Prüfsummen und die erwarteten vier Dateien.

Der Buildablauf ist nachvollziehbar, verspricht aber keine byteidentischen ZIPs
über unterschiedliche SDK-Versionen und Buildzeitpunkte hinweg. Die tatsächlich
verwendeten SDK- und Runtime-Pack-Versionen stehen im Manifest und in
`BUILD-INFO.json`; das ZIP des betreffenden Releases ist über seine SHA-256 eindeutig
prüfbar.

## Automatischer Ablauf in GitHub Actions

Der Workflow `.github/workflows/ci.yml` besteht aus vier aufeinander aufbauenden
Jobs:

1. **Core safety tests** führt die plattformneutralen Kerntests unter Linux aus.
2. **Windows build, integration and UI** baut alle Projekte, führt Kern- und
   native Windows-Tests aus und prüft WPF-Seiten und Dialoge. Die UI-Nachweise
   stehen im Artefakt `native-ui-<Commit>`.
3. **Package and start both Windows downloads** läuft erst nach erfolgreichen
   Kern- und Windows-Jobs. Er baut beide ZIPs, startet die entpackten Anwendungen
   und prüft das Bundle unabhängig. Die vier Dateien stehen im Artefakt
   `windows-x64-<Commit>`, Paketprüfungen in `packaged-ui-<Commit>`.
4. **Publish verified main release** lädt genau das Paketartefakt desselben
   Workflow-Laufs, prüft erneut die Prüfsummen und den erwarteten Quellcommit
   und veröffentlicht gegebenenfalls die neue Version.

Der Veröffentlichungsjob läuft ausschließlich bei einem `push` auf `main` im
Originalrepository. Pull Requests, Forks und ein manueller `workflow_dispatch`
können prüfen und Pakete bauen, veröffentlichen aber kein Release. Nur der
Veröffentlichungsjob erhält `contents: write`; die Build- und Testjobs bleiben
bei lesenden Repositoryrechten.

`scripts/publish_release.py` kontrolliert vor dem Anlegen einer Veröffentlichung
zusätzlich, dass der geprüfte Commit weiterhin die Spitze von `main` ist.
Ist bereits ein neuerer Commit vorhanden, überlässt der Lauf die Veröffentlichung
dem neueren geprüften Workflow.

## Eine neue Version vorbereiten

1. Erhöhe `Version` in `Directory.Build.props` auf eine neue dreiteilige Version,
   zum Beispiel `2.0.1`. Die veröffentlichte Version erhält den Tag `v2.0.1`.
2. Ergänze `CHANGELOG.md` und passe versionsbezogene Downloadnamen in README
   und Benutzerhandbuch an. Prüfe Änderungen an Bedienung und Wiederherstellung.
3. Öffne einen PR und warte auf erfolgreiche Kern-, Windows- und Paketprüfungen.
   Prüfe die relevanten UI-Nachweise und die gestarteten Paketvarianten.
4. Merge den geprüften PR nach `main`. Auch der daraus entstehende Main-Commit
   muss seine eigenen Prüfungen erfolgreich durchlaufen.
5. Kontrolliere das veröffentlichte Release, seinen Commit, alle vier Assets und
   die Prüfsumme eines daraus heruntergeladenen Pakets. Die Nutzeranleitung
   verwendet `Get-FileHash -Algorithm SHA256`.

Die Veröffentlichung legt den fehlenden Tag `refs/tags/v<Version>` zuerst atomar
am exakt geprüften Commit an, für Version 2.0.0 also `refs/tags/v2.0.0`.
Ein zwischenzeitlich von einem anderen Vorgang angelegter Tag wird dabei nicht
überschrieben. Danach erstellt der Workflow den Releaseentwurf, lädt alle vier
Dateien hoch und prüft die Uploadbestätigungen. Unmittelbar vor der Veröffentlichung
prüft er erneut, dass die Tag-Referenz weiterhin auf den erwarteten Commit zeigt.
Erst danach wird der Entwurf öffentlich.

Ein Fehler nach dem Anlegen kann den eigenen Tag und gegebenenfalls einen
unvollständigen Releaseentwurf zur Prüfung zurücklassen. Diese werden nicht
automatisch entfernt und nicht als fertige Veröffentlichung behandelt.

### Bereits vorhandene Versionen und Fehler

Ein vorhandenes veröffentlichtes Release bleibt unverändert. Ein vorhandener Tag
wird weder verschoben noch ersetzt; dafür wird kein neues Release angelegt.
Ein bereits vorhandener Entwurf für dieselbe Version führt zu einem sichtbaren
Fehler, damit ein unvollständiger Veröffentlichungsversuch geprüft werden kann.
Der Workflow ersetzt keine Assets und räumt keine fremden oder früheren
Releaseentwürfe automatisch auf.

Bei einer unterbrochenen Veröffentlichung zuerst Workflow-Protokoll, Commit,
Tag-Referenz, gegebenenfalls vorhandenen Entwurf und Assets prüfen. Ein neuer
Lauf überschreibt weder den erhaltenen Tag noch den Entwurf.
Eine Veröffentlichung mit geändertem Inhalt benötigt eine neue Version;
bereits ausgegebene Versionsnummern werden nicht für andere Binärdateien verwendet.

## Signatur, Lizenzen und Aussagekraft

Ein Herausgeberzertifikat steht für diese Version nicht zur Verfügung; die
Anwendung wird daher nicht als signiert ausgewiesen. Die Nutzeranleitung nennt
die mögliche Windows-Warnung und die Prüfung von Releasequelle und SHA-256.
Prüfsummen sind ein Integritätsnachweis für die heruntergeladenen Dateien und
ersetzen kein Herausgeberzertifikat.

Das Repository enthält derzeit keine eigene Lizenzdatei für den Anwendungscode.
Das Packaging ergänzt keine Projektlizenz. Die CC-BY-4.0-Hinweise beziehen sich
auf die verwendete Unslop-Designanleitung; die mitgelieferten Microsoft-Lizenzen
auf die jeweiligen Runtime-Komponenten. Sie ändern nicht die Lizenzlage des
Projektcodes.

Automatisierte Prüfungen belegen die getesteten Datei-, Prozess-, Registry- und
UI-Abläufe sowie den Start der entpackten Anwendungen. Sie messen keine FPS,
Temperaturen oder garantierte Energieeinsparung auf dem PC eines Nutzers. Solche
Aussagen erfordern getrennte Hardwaremessungen mit vergleichbarer Arbeitslast.
