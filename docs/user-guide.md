# Win11 Cleaner verwenden

Diese Anleitung beschreibt Version 2.2.0 für Windows 11 x64. Die App hilft dir,
alte Benutzerdateien gezielt zu entfernen und unterstützte Hintergrundprogramme
bewusst anzupassen. Für die Bedienung sind keine Administratorrechte nötig.

## Herunterladen und erster Start

Lade die Dateien von den
[Releases dieses Projekts](https://github.com/YoungJibbit95/Win11-Cleaner/releases/latest).

| Download | Voraussetzung |
| --- | --- |
| **`Win11Cleaner-2.2.0-win-x64-portable.zip`** | Empfohlen. Die benötigte Laufzeit ist enthalten; die App wird nicht installiert. |
| `Win11Cleaner-2.2.0-win-x64-framework-dependent.zip` | Die .NET 10 Desktop Runtime für Windows x64 muss installiert sein. |

Für das zweite Paket findest du auf der
[offiziellen .NET-Downloadseite](https://dotnet.microsoft.com/download/dotnet/10.0)
den Bereich **.NET Desktop Runtime**, darin **Windows / x64**. Diese Desktop-Laufzeit
unterstützt WPF; eine allein installierte ASP.NET Core Runtime reicht für die App
nicht aus. Ein SDK ist nur für das Entwickeln und Bauen aus dem Quellcode nötig.

### Download prüfen

Lade auch `SHA256SUMS.txt` aus demselben Release herunter. Öffne PowerShell
im Downloadordner und berechne die Prüfsumme deines ZIPs, zum Beispiel:

```powershell
Get-FileHash ".\Win11Cleaner-2.2.0-win-x64-portable.zip" -Algorithm SHA256
```

Vergleiche den vollständigen Wert in der Spalte `Hash` mit dem Eintrag für genau
diesen Dateinamen in `SHA256SUMS.txt`. Die Werte müssen übereinstimmen. Bei einer
Abweichung verwende das Paket nicht und lade es erneut aus dem offiziellen Release.
Für das andere Paket ersetze im Befehl den Dateinamen. Microsoft dokumentiert
den Befehl unter
[Get-FileHash](https://learn.microsoft.com/powershell/module/microsoft.powershell.utility/get-filehash).

Die Anwendung ist nicht mit einem Herausgeberzertifikat signiert; Windows kann
beim Start warnen, deshalb prüfe die offizielle Releasequelle und die Prüfsumme.

### Starten

1. Entpacke das gesamte ZIP mit **Alle extrahieren** in einen eigenen lokalen Ordner.
2. Öffne im entpackten Ordner `Win11Cleaner.exe`. Behalte die mitgelieferten Dateien
   zusammen; starte die App nicht direkt innerhalb der ZIP-Ansicht.
3. Warte kurz auf die ersten Messwerte. Beim Start prüft die App außerdem, ob
   eigene Prozessänderungen aus einer früheren Sitzung zurückgenommen werden müssen.

Pro Benutzerkonto kann nur eine Instanz laufen, auch über mehrere
Windows-Anmeldesitzungen hinweg. Wenn bereits eine geöffnet ist, verwende diese
oder schließe sie zuerst regulär.

„Portable“ bezieht sich auf den Programmordner. Die App speichert Verlauf und
Wiederherstellungsdaten zusätzlich in `%LOCALAPPDATA%\Win11Cleaner`.
Sie installiert keinen Dienst und trägt sich nicht selbst in den Autostart ein.

## Die Bereiche der App

| Seite | Wofür du sie verwendest |
| --- | --- |
| **Übersicht** | CPU-Auslastung, Arbeitsspeicher, Systemlaufwerk und Stand der Speicheranalyse ansehen. |
| **Speicher** | Analysieren, Bereiche auswählen, Dateivorschau prüfen und bestätigte Dateien bereinigen. |
| **Systemlast** | Laufende Prozesse mit CPU-Last und Arbeitsspeicher ansehen; bei Bedarf den Task-Manager öffnen. |
| **Gaming & Desktop** | Unterstützte Hintergrundprogramme auswählen, ein temporäres Profil anwenden oder Änderungen zurücknehmen. |
| **Autostart** | Vorhandene Run-Einträge prüfen und unterstützte Benutzereinträge mit Sicherung ändern. |
| **Verlauf** | Ergebnisse und Hinweise früherer Aktionen lesen oder einen JSON-Bericht exportieren. |
| **Informationen** | Funktionsweise, Grenzen und Gestaltungshinweise nachlesen. |

Die Oberfläche unterstützt Tastaturbedienung mit `Tab`, `Umschalt+Tab`, Pfeiltasten
und Leertaste. In Bestätigungsfenstern ist **Abbrechen** anfangs fokussiert.
Eine Änderung erfordert die gesetzte Zustimmung und die passende Aktionsschaltfläche.

## Speicher bereinigen

### 1. Analysieren

Öffne **Speicher** und wähle **Analysieren**. Dabei liest die App Metadaten aus
festgelegten Benutzerordnern. Sie verändert keine Dateien. Die Analyse lässt
sich über **Abbrechen** stoppen.

| Bereich | Geprüfter Ordner | Mindestalter |
| --- | --- | --- |
| Temporäre Dateien | `%LOCALAPPDATA%\Temp` | 7 Tage |
| Alte Fehlerberichte | `%LOCALAPPDATA%\Microsoft\Windows\WER\ReportArchive` | 30 Tage |
| Alte Absturzabbilder | `%LOCALAPPDATA%\CrashDumps` | 30 Tage |

Das Alter bezieht sich zunächst auf die letzte Änderung. Vor der Löschung muss
auch das Erstellungsdatum alt genug sein. Eine gerade neu angelegte Datei mit
altem Änderungsdatum wird daher nicht allein wegen dieses Datums gelöscht.

Die Arbeit ist begrenzt, damit sehr große Verzeichnisbäume die App nicht
unbegrenzt beschäftigen. Die Standardanalyse stoppt unter anderem nach zwei
Minuten, 100.000 geprüften Dateien oder 25.000 Kandidaten. Ein erreichtes Limit
wird als **Teilergebnis** angezeigt. Nicht lesbare oder ausgeschlossene Pfade
erscheinen in den Hinweisen. Ein leeres Ergebnis bedeutet, dass in den geprüften
Bereichen keine geeigneten Dateien gefunden wurden.

### 2. Bereiche und Vorschau prüfen

Setze die Häkchen nur bei den gewünschten Bereichen. Wähle eine Zeile aus, um
darunter ihre Dateien und Pfade zu sehen. Alte Fehlerberichte oder Absturzabbilder
können für eine laufende Fehlersuche noch wichtig sein; lasse den Bereich dann
abgewählt. Die Auswahl erfolgt nach Bereichen, nicht über einzelne Datei-Häkchen.

**Auswahl prüfen** öffnet nach einer weiteren Sicherheitsprüfung ein separates
Fenster mit den tatsächlich freigegebenen Dateien, Anzahl, Größe und Ablaufzeit.
Es können weniger Dateien als im ersten Analyseergebnis übrig bleiben, etwa weil
eine Datei inzwischen geöffnet oder geändert wurde. Lies die Vorschau, bevor du
die Zustimmung setzt. Mit **Abbrechen** kehrst du ohne Löschung zurück.

### 3. Bestätigen und Ergebnis lesen

**Ausgewählte Dateien löschen** führt die bestätigte Bereinigung aus.
**Die Dateien werden endgültig gelöscht, ohne Papierkorb. Die App besitzt dafür
keine Wiederherstellungsfunktion.**

Unmittelbar vor jeder Löschung werden Datei und Pfad erneut geprüft. Veränderte,
gesperrte, mehrfach verlinkte oder nicht sicher zugängliche Dateien werden
übersprungen. Links und Junctions werden nicht verfolgt. Die App löscht einzelne
geprüfte Dateien; sie entfernt keine Verzeichnisbäume rekursiv.

Die Bereinigung unterstützt lokale, fest verbundene NTFS-Laufwerke. Auf anderen
Dateisystemen kann eine Analyse möglich sein, ohne dass Dateien zur Löschung
freigegeben werden. Eigene Bereinigungspfade lassen sich nicht hinzufügen.

Du kannst die Ausführung abbrechen. Der Abbruch wirkt zwischen Dateien;
bereits gelöschte Dateien bleiben gelöscht. Beim Schließen wartet die App auf
das Ende des Vorgangs und das Speichern des Ergebnisses. Prüfe anschließend
**Verlauf**. Für eine weitere Bereinigung ist eine neue Analyse erforderlich.

Die ausgewiesene Datenmenge ist die Summe logischer Dateigrößen. Kompression,
Dateisystemverwaltung und gleichzeitig arbeitende Programme können erklären,
warum der freie Platz auf dem Laufwerk nicht exakt um diesen Betrag steigt.

## GPU-Temperatur prüfen

In der **Übersicht** unten **Temperatur abfragen** wählen. Die Anwendung liest
einmalig über die vorhandene Windows-Grafiktreiberschnittstelle D3DKMT den
Haupttemperaturwert geeigneter physischer Grafikadapter. Keine automatische
Abfrage im Hintergrund, keine zusätzlichen Treiber und keine höheren Rechte
erforderlich, soweit der vorhandene Treiber den Wert freigibt.

- Die Hardwarekennung enthält, wenn verfügbar, Hersteller und PCI-Geräte-ID,
  sowie die Windows-Adapterkennung (LUID) und den physischen Index. Sie ist
  keine Zuordnung zur GPU-Nummer im Task-Manager und kann sich beim Neustart ändern.
- „—“ bedeutet nicht verfügbar. Null und offensichtlich unplausible Werte werden
  bewusst verworfen. Ein Treiber kann auch einen älteren oder ungenauen Wert liefern.
- Der angezeigte Zeitpunkt ist die Abfragezeit, nicht ein Zeitstempel des Sensors.
  Für eine neue Momentaufnahme erneut abfragen. Eine Abfrage kann eine ruhende GPU
  kurz aufwecken und damit selbst die Last beeinflussen.
- Nach einem Zeitlimit werden keine alten Werte angezeigt. Erst wenn der noch
  laufende Treiberaufruf endet, ist eine erneute Abfrage möglich. Die Oberfläche
  bleibt währenddessen bedienbar.
- CPU-Package, GPU-Hotspot, Lüfterdrehzahl und FPS werden nicht ermittelt.
  Es gibt keine allgemeingültige Zieltemperatur oder automatische Temperaturregelung.

## Systemlast verstehen

**Übersicht** zeigt die gemessene CPU-Auslastung, belegten Arbeitsspeicher und das
Systemlaufwerk. **Systemlast** ergänzt Prozesswerte. Die CPU-Anteile beziehen
sich auf die gesamte CPU; neu erfasste Prozesse brauchen zwei Messpunkte.
Ein Strich oder „nicht verfügbar“ bedeutet einen fehlenden Messwert, nicht null Last.

Suche über das Feld **Nach Prozessname oder PID suchen** nach einem Namensbestandteil
oder einer exakten Prozessnummer. Die Trefferzahl bezieht sich nur auf die erfassten
Prozesse. Die CPU- und Arbeitsspeicher-Spalten lassen sich über ihre Überschriften
numerisch sortieren; fehlende CPU-Werte stehen bei absteigender Sortierung am Ende.
Bestehende Zeilen werden bei einer neuen Messung aktualisiert statt ersetzt.
Ein wiederverwendeter PID gehört zu einer neuen Prozessinstanz.

**Win11 Cleaner selbst** zeigt CPU und Working Set des Tools aus derselben Messung.
Das Working Set ist der aktuell im physischen Speicher befindliche Adressraum,
einschließlich gegebenenfalls gemeinsam genutzter Seiten; es ist nicht der allein
durch das Tool belegte RAM. Diese Anzeige ist kein Vorher-/Nachher-Benchmark.

Die regulären Messungen laufen ungefähr alle drei Sekunden. Die Prozessliste
wird auf der geöffneten Seite erfasst. Bei minimiertem Fenster pausiert die
normale Messung. Eine aktive Profilwiederherstellung und der kurze CPU-Vergleich
werden bei Bedarf weiter überwacht. Geschützte oder nicht zugängliche Prozesse
können fehlen; die App fordert dafür keine höheren Rechte an.

Die Anzeige beendet keine Prozesse. Wenn du ein Programm nicht mehr brauchst,
kannst du es selbst regulär schließen. **Task-Manager öffnen** führt zur
Windows-Verwaltung.

## Gaming- und Desktop-Profile

Profile gelten für bewusst ausgewählte, bereits laufende Hintergrundprogramme.
Der aktuelle Katalog enthält **OneDrive, Dropbox und Epic Games Launcher** an
bestimmten üblichen Installationspfaden. Ein gleicher Programmname allein reicht
nicht. Nicht unterstützte Installationen, Programme im Vordergrund, fremde
Benutzer oder Sitzungen sowie erhöhte und geschützte Prozesse werden nicht angepasst.

| Profil | Konkrete Änderung | Was du bemerken kannst |
| --- | --- | --- |
| **Desktop** | Windows-EcoQoS für die ausgewählten Prozesse; CPU-Priorität bleibt unverändert. | Windows kann die Hintergrundarbeit energieeffizienter einplanen. Synchronisierung oder Downloads können länger dauern. |
| **Gaming** | EcoQoS; zusätzlich normale CPU-Priorität auf **Unter normal** senken. | Bei CPU-Konkurrenz wird diese Hintergrundarbeit weniger bevorzugt. Bereits niedrigere Prioritäten werden nicht erhöht. |

Microsoft beschreibt EcoQoS in der Dokumentation zu
[SetProcessInformation](https://learn.microsoft.com/windows/win32/api/processthreadsapi/nf-processthreadsapi-setprocessinformation).
Die App setzt keine feste CPU-Frequenz, Leistungsgrenze oder Lüfterdrehzahl.

### Ein Profil anwenden

1. Öffne **Gaming & Desktop** und wähle das gewünschte Profil.
2. Wähle **Programme prüfen**, falls die Liste noch nicht aktuell ist.
3. Markiere nur die unterstützten Programme, deren Aufgaben im Hintergrund länger
   dauern dürfen. Die Auswahl ist anfangs leer.
4. Öffne **Profil anwenden**, lies die konkreten Änderungen und bestätige sie.
5. Prüfe den Status und **Ergebnis der Profilaktionen**. Übersprungene oder
   fehlgeschlagene Prozesse werden dort erläutert.

Die Ausgangswerte werden vor dem Eingriff dauerhaft gesichert. Eine nicht
speicherbare Sicherung verhindert die Änderung. Ein Profil erfasst keine
später gestarteten Prozesse. Vor einer anderen Auswahl nimmst du die noch
aktiven Änderungen zurück und prüfst die Programme erneut.

### Zurücknehmen und Wiederherstellen

**Änderungen zurücknehmen** stellt die eigenen Prozesseinstellungen wieder her,
soweit der Zustand eindeutig geprüft werden kann. Die App versucht das außerdem,
wenn ein behandeltes Programm in den Vordergrund wechselt und bevor du die App
regulär schließt. Die Vordergrundprüfung erfolgt regelmäßig; die Rücknahme ist
nicht unmittelbar an den Fensterwechsel gekoppelt.

Nach einem Absturz bleiben laufende Prozesse zunächst in ihrem aktuellen Zustand.
Beim nächsten Start prüft Win11 Cleaner die Sicherung und versucht die Rücknahme.
Ein beendeter Prozess wird nicht mit einem neuen Prozess verwechselt, der zufällig
dieselbe Nummer hat. Bei fehlendem Zugriff oder unklarer Identität bleibt die
Sicherung erhalten und der Status nennt das Problem. Erkannte fremde Änderungen
werden nicht absichtlich zurückgesetzt.

Wenn eine Wiederherstellung offen bleibt, lies das Ergebnis und versuche
**Änderungen zurücknehmen** erneut. Du kannst das betroffene Programm auch nach
dem Speichern deiner Arbeit regulär beenden und neu starten; die alten
Prozesseinstellungen gelten für diese neue Prozessinstanz nicht. Lösche offene
Wiederherstellungsdaten nicht, um eine Fehlermeldung zu umgehen.

### Den CPU-Vergleich einordnen

Nach einer angewendeten Änderung beobachtet die App die Gesamtlast für ungefähr
30 Sekunden. Falls passende Messpunkte vorliegen, zeigt sie Vorher- und
Nachher-Mittelwerte samt Zeitfenstern und Anzahl der Messpunkte. Bleibe für einen
brauchbaren Vergleich möglichst bei derselben Arbeitslast.

Ein gleichzeitiger Download, Spielstart oder Windows-Update kann den Vergleich
stärker beeinflussen als das Profil. Die Anzeige ist eine Beobachtung und kein
Nachweis, dass das Tool einen bestimmten Leistungsgewinn verursacht hat. Bei zu
wenigen, unterbrochenen oder veralteten Messwerten wird kein vollständiger
Vergleich ausgegeben. FPS werden nicht gemessen. Die separate GPU-Temperaturabfrage gehört nicht zum CPU-Vergleich.

## Autostart verwalten

Öffne **Autostart** und wähle **Einträge aktualisieren**. Die Liste zeigt
Run-Einträge deines Benutzerkontos, lesbare systemweite Run-Einträge und eigene
Sicherungen. **Eingetragen** bedeutet, dass ein Wert in dieser Run-Quelle vorhanden
ist. Windows kann seinen Start zusätzlich an anderer Stelle erlauben oder sperren.
Die Liste ist keine vollständige Abbildung aller Windows-Autostartquellen.

Änderbar sind bekannte Benutzereinträge von **Steam, Spotify und Discord**, wenn
Pfad, Programmdatei, Werttyp und Startargumente zum unterstützten Katalog passen.
Andere Varianten und Systemeinträge bleiben zur Ansicht verfügbar. Verwende
für sie **Windows-Autostart öffnen**. Das Tool verändert weder `RunOnce` noch
Autostartordner, Aufgabenplanung, Dienste oder die Windows-Freigaben
`StartupApproved` und führt angezeigte Startbefehle nicht aus.

### Deaktivieren

Wähle einen unterstützten Eintrag und lies seinen Startbefehl. Über
**Autostart deaktivieren** öffnest du die Vorschau. Nach deiner Bestätigung
wird das Original dauerhaft gesichert und der noch unveränderte Benutzereintrag
entfernt. Bei einem Konflikt oder fehlender Transaktionsunterstützung wird der
Vorgang ohne ungesicherten Ersatzweg beendet.

Die Änderung betrifft die nächste Anmeldung. Ein bereits laufendes Programm
bleibt geöffnet. Andere Startquellen desselben Programms können weiter bestehen;
ein Programm kann seinen Eintrag auch später erneut anlegen.

### Wiederherstellen

Wähle den entfernten Eintrag und **Autostart wiederherstellen**. Nach der Vorschau
und Bestätigung wird der gesicherte Befehl wieder eingetragen, sofern an dieser
Stelle kein anderer Wert vorhanden ist und das Programm weiterhin unterstützt wird.
Das Programm wird dadurch nicht sofort gestartet.

Ist exakt der ursprüngliche Eintrag bereits vorhanden, bietet die App
**Sicherung abschließen** an. Damit wird nach Prüfung nur die erledigte Sicherung
abgeschlossen. Bei einem inzwischen anderen Eintrag bleibt dieser erhalten und
die App zeigt einen Konflikt. Ein fehlendes oder verschobenes Programm kann die
Wiederherstellung ebenfalls verhindern; die Sicherung wird dann nicht verworfen.

## Verlauf und lokale Daten

Im **Verlauf** siehst du Zeit, Aktion, Ergebnis und einzelne Hinweise. Wähle eine
Aktion, um ihre Details zu lesen. Der Verlauf enthält höchstens 200 Aktionen und
bis zu 100 Details je Aktion; bei größeren Vorgängen sind weitere Ergebnisse
zusammengefasst. Eine zusätzliche Größenbegrenzung kann ältere Aktionen früher
entfernen. **Bericht exportieren** speichert nach deiner Dateiauswahl eine JSON-Datei.
Sie ist ein Bericht, keine importierbare Sicherung oder erneut ausführbare Aktion.

| Datei in `%LOCALAPPDATA%\Win11Cleaner` | Inhalt |
| --- | --- |
| `history.json` | Aktionen, Ergebnisse und Dateinamen. Vollständige Bereinigungspfade werden nicht in diesen Verlauf übernommen. |
| `background-session.json` | Offene Profilsicherungen mit den benötigten Prozessidentitäten und Ausgangswerten. |
| `startup-backups.json` | Originale entfernter unterstützter Autostarteinträge einschließlich Startbefehlen. |

Wiederherstellungsdaten können Programmpfade und Benutzerkennungen enthalten.
Die App verarbeitet diese Daten lokal. Teile einen Bericht oder eine Sicherung
nur nach Prüfung des Inhalts. Es gibt keinen automatischen Upload.

Beschädigte oder unerwartete Zustandsdateien werden nicht still überschrieben.
Kann der Beginn einer neuen Änderung nicht protokolliert oder ihr Original nicht
gesichert werden, startet die Änderung nicht. Scheitert erst das abschließende
Speichern, kann die Aktion bereits erfolgt sein; beachte dann die sichtbare
Ergebnismeldung. Eine unterbrochene Bereinigung wird beim nächsten Start nicht
automatisch fortgesetzt.

## Aktualisieren

1. Nimm aktive Profiländerungen zurück und schließe die bisherige App regulär.
2. Lade und prüfe das neue Paket. Entpacke es vollständig in einen neuen Ordner.
3. Starte die neue `Win11Cleaner.exe` mit demselben Benutzerkonto.
4. Prüfe offene Wiederherstellungen und den Verlauf, bevor du den alten
   Programmordner entfernst.

Die lokalen Zustandsdateien bleiben unabhängig vom Programmordner erhalten.
Mische keine DLLs oder andere Dateien unterschiedlicher Paketversionen.
Autostartänderungen bleiben bestehen, bis du sie bewusst wiederherstellst oder
in der betreffenden Anwendung beziehungsweise in Windows änderst.

## Die App entfernen

Es gibt keinen Installer und daher keinen automatischen Deinstallationsschritt.
Gehe vor dem Entfernen der Daten so vor:

1. Öffne die App mit dem Benutzerkonto, mit dem du Änderungen vorgenommen hast.
2. Wähle **Gaming & Desktop → Änderungen zurücknehmen** und prüfe offene Sicherungen.
3. Entscheide unter **Autostart** für jeden gesicherten Eintrag, ob er wieder mit
   Windows starten soll. Stelle gewünschte Einträge wieder her beziehungsweise
   schließe bereits erledigte Sicherungen ab.
4. Exportiere den Verlauf, falls du ihn behalten möchtest, und schließe die App regulär.
5. Entferne den entpackten Programmordner. Lösche den lokalen Datenordner nur dann
   manuell, wenn keine benötigte Wiederherstellung offen ist und du den Verlauf
   sowie verbliebene Sicherungen bewusst verwerfen möchtest.

Das Löschen des Programmordners oder von Sicherungsdateien stellt entfernte
Autostarteinträge nicht wieder her. Die App entfernt ihre lokalen Daten nicht
automatisch. Bereits bereinigte Dateien können auch vor der Deinstallation nicht
durch das Tool zurückgeholt werden.

## Häufige Situationen

| Anzeige oder Problem | Bedeutung und nächster Schritt |
| --- | --- |
| **Keine Dateien zur Löschung freigegeben** | Die zweite Prüfung kann alle Kandidaten ausschließen, etwa bei geöffneten Dateien oder einem nicht unterstützten Dateisystem. Lies die Hinweise; erweitere keine Berechtigungen nur für die Bereinigung. |
| **Teilergebnis / Aufwandslimit** | Die App hat ihr Arbeitslimit erreicht. Prüfe das vorhandene Ergebnis; eine erneute Analyse ist eine neue Momentaufnahme. |
| **Kein unterstütztes Hintergrundprogramm gefunden** | Keines der Programme aus dem engen Katalog ist gerade passend verfügbar. Es besteht kein Handlungsbedarf. |
| Eine Schaltfläche ist ausgegraut | Es fehlt eine geeignete Auswahl, eine Aktion läuft oder eine Wiederherstellung ist noch offen. Lies den Status der jeweiligen Seite. |
| **Verlauf oder Sicherung beschädigt** | Die App bewahrt die vorhandene Datei. Sichere sie bei Bedarf für eine Fehlersuche und melde den genauen Fehler; lösche offene Originalwerte nicht als schnellen Ersatz für eine Wiederherstellung. |
| **GPU-Temperatur: Nicht verfügbar** | Der vorhandene Treiber stellt keinen geeigneten Sensorwert bereit. Software- und virtuelle Adapter werden ausgeschlossen. Keine fehlenden Werte geschätzt; CPU-Package und Hotspot sind nicht verfügbar. |
| Die App fragt nach .NET | Installiere für das framework-dependent Paket die .NET 10 Desktop Runtime x64 oder nutze das portable Paket mit enthaltener Laufzeit. |
| Die App ist bereits geöffnet | Verwende die vorhandene Instanz; sie kann auch in einer anderen Windows-Anmeldesitzung desselben Kontos laufen. |

Für eine Fehlermeldung sind App-Version, Windows-Version, betroffene Seite,
sichtbarer Fehlertext und die ausgeführten Schritte hilfreich. Poste persönliche
Dateipfade oder komplette Wiederherstellungsdateien nicht ungeprüft in ein
öffentliches [GitHub-Issue](https://github.com/YoungJibbit95/Win11-Cleaner/issues).

## Klare Grenzen

Weniger Hintergrundlast kann Leistungsaufnahme und Abwärme reduzieren. Eine
bestimmte Temperatur, eine bestimmte Zahl zusätzlicher FPS oder eine pauschale
Beschleunigung wird nicht versprochen. Speicherbereinigung und Prozessprofile
lösen unterschiedliche Aufgaben.

Win11 Cleaner steuert keine Lüfter, ändert keine Energiepläne, Spannungen,
Taktraten oder BIOS-Einstellungen und installiert keine Sensortreiber. Persönliche
Dokumente, Downloads, Spielstände, Browserprofile, Shader-Caches, Prefetch und
Windows-Update-Daten werden nicht bereinigt. Sicherheitsfunktionen und
Windows-Dienste bleiben außerhalb der Änderungen. Es gibt keine RAM-Leerung und
keine pauschalen Registry-Optimierungen.

Die technischen Schutzmaßnahmen und ihre Grenzen erläutern das
[Sicherheitsmodell](safety-model.md) und die
[Dokumentation zu Profilen und Wiederherstellung](performance-and-recovery.md).
