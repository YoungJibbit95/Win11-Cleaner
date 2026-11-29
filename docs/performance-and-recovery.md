# Hintergrundlast und Wiederherstellung

## Welche Wirkung ist beabsichtigt?

Ein voller Datenträger und vermeidbare Hintergrundarbeit sind unterschiedliche
Probleme. Die Bereinigung entfernt ausgewählte alte Dateien. Die Profile geben
Windows einen engeren Hinweis für ausgewählte laufende Hintergrundprozesse.
Autostartänderungen beeinflussen erst spätere Anmeldungen. Keine dieser Funktionen
ist ein pauschales Versprechen für mehr FPS oder eine bestimmte Temperatur.

Microsoft beschreibt EcoQoS als Möglichkeit, Hintergrundarbeit energieeffizienter
auszuführen. Windows kann dafür effizientere Kerne oder niedrigere Frequenzen
verwenden. Das Tool setzt keine feste Frequenz, Spannung oder Leistungsgrenze.
Es schreibt keine Lüfterwerte und wechselt keinen Energieplan.

## Zwei explizite Profile

| Profil | Änderung an ausgewählten Prozessen | Mögliche Folge |
| --- | --- | --- |
| Desktop | `PROCESS_POWER_THROTTLING_EXECUTION_SPEED` aktivieren | Hintergrundarbeit kann langsamer, aber energieeffizienter ausgeführt werden. |
| Gaming | EcoQoS; zusätzlich normale CPU-Priorität auf `BELOW_NORMAL_PRIORITY_CLASS` senken | Ausgewählte Hintergrundarbeit wird bei Konkurrenz weniger bevorzugt. Bereits niedrigere Prioritäten werden nicht erhöht. |

Die erste Freigabeliste enthält OneDrive, Dropbox und Epic Games Launcher an
genau bestimmten üblichen lokalen Installationspfaden. Andere Installationen
werden nicht geraten. Spiele, Browser, Audio-/Anrufprogramme, Dienste,
Sicherheitsprogramme, erhöhte oder geschützte Prozesse werden nicht behandelt.
Die App aktiviert keine Debug-Berechtigungen und fordert keine Administratorrechte.

Die Auswahl ist anfangs leer. Eine separate Vorschau nennt die betroffenen Prozesse
und die konkrete Änderung. Ein Plan ist an seine Service-Instanz gebunden, einmal
verwendbar und höchstens zwei Minuten gültig, zusätzlich mit monotoner Zeit geprüft.
Später gestartete Prozesse werden nicht automatisch in ein Profil aufgenommen.

## Identität und Rücknahme

Eine PID allein reicht nicht. Vor jedem Eingriff werden Prozessstartzeit,
Programmpfad, Benutzer-SID, Sitzung und Schutzstatus geprüft. Der tatsächliche
Windows-Prozesshandle bleibt während der betreffenden Operation geöffnet.

Vor der ersten Änderung stehen ursprüngliche und beabsichtigte Werte dauerhaft
in `%LOCALAPPDATA%\Win11Cleaner\background-session.json`. Die Datei ist auf
32 Prozesse und 128 KiB begrenzt. Ein nicht lesbarer oder beschädigter Datensatz
wird nicht still ersetzt. Kein JSON-Import kann eine neue Profilaktion autorisieren.

Eigene Änderungen werden zurückgenommen:

- über **Änderungen zurücknehmen**;
- wenn ein unterstütztes behandeltes Programm in den Vordergrund wechselt;
- bevor das Fenster regulär geschlossen wird;
- beim nächsten Start nach einem unerwarteten Ende.

Der Vordergrund wird bei aktivem Profil alle zwei Sekunden geprüft, auch bei
minimiertem Fenster. Bei Wiederherstellungsfehlern wird die automatische Wiederholung
auf 30 Sekunden begrenzt; der manuelle Rückweg bleibt verfügbar. Es gibt keine
dauerhafte Hintergrundinstallation und keinen Dienst.

EcoQoS und Priorität werden getrennt unmittelbar vor der Rücknahme verglichen.
Erkannte fremde Änderungen bleiben erhalten; andere Power-Throttling-Flags,
insbesondere Timer-Richtlinien, werden nicht absichtlich geändert. Windows bietet
für diese Prozesswerte kein atomares Compare-and-Swap. Ein gleichzeitig schreibendes
Programm kann deshalb zwischen Prüfung und Schreibaufruf eingreifen. Die App
behauptet keine vollständige Transaktion über die beiden Prozesseinstellungen.

Beendete oder eindeutig ersetzte Prozesse werden nicht durch neue Prozesse mit
derselben PID ersetzt. Bei unklarer Identität oder fehlendem Zugriff bleibt eine
offene Wiederherstellung sichtbar. Nach einem Absturz laufen die Prozesse zunächst
mit ihrem aktuellen Zustand weiter; der Rückweg erfolgt beim nächsten App-Start
oder durch Beenden/Neustarten des betreffenden Programms.

Pro Benutzerkonto ist nur eine App-Instanz erlaubt, auch über mehrere Windows-
Anmeldesitzungen hinweg. So können parallele Instanzen ihre Sicherungen nicht
gegenseitig überschreiben. Läuft ein gesicherter Prozess noch in einer anderen
Sitzung, bleibt sein Datensatz erhalten, ohne dort Prozesseinstellungen zu ändern.

## Autostart

Die Übersicht liest `HKCU`- und `HKLM`-`Run`-Einträge sowie die eigenen Sicherungen.
**Eingetragen** heißt, dass der Wert in dieser Quelle vorhanden ist. Es ist keine
Aussage über alle Startquellen oder den Zustand in Windows `StartupApproved`.
Aufgabenplanung, Dienste, `RunOnce`, Autostartordner und paketierte Apps werden
nicht umgeschrieben. **Windows-Autostart öffnen** führt zur Windows-Verwaltung.

Änderbar sind nur bekannte Benutzereinträge für Steam, Spotify und Discord mit
genau geprüften lokalen Pfaden und Argumenten. Unbekannte Befehle, dynamische
Umgebungsvariablen, Systemeinträge und nicht unterstützte Varianten bleiben lesend.
Der Startbefehl wird angezeigt, aber niemals durch das Tool ausgeführt.

Vor dem Entfernen wird die Originalangabe in `startup-backups.json` gespeichert.
Lesen, Zustandsvergleich und Registry-Änderung erfolgen innerhalb einer nativen
Windows-Registry-Transaktion. Nicht unterstützte Transaktionen und Konflikte
beenden die Aktion ohne ungesicherten Ersatzweg. Die Wiederherstellung überschreibt
keinen vorhandenen, fremd geänderten Eintrag. Das beeinflusst die nächste Anmeldung;
laufende Programme werden nicht geschlossen.

Vor dem Zustandsvergleich wird der Schlüssel mit einem privaten, leeren binären
Wert in die schreibende Transaktion aufgenommen. Dieser Wert ist außerhalb der
Transaktion unsichtbar, enthält keinen Startbefehl und wird vor dem Commit entfernt.
Das schließt die Lücke zwischen einem bloßen transaktionalen Lesen und dem ersten
Schreiben; konkurrierende Änderungen werden in Windows-Integrationstests geprüft.

## Beobachtete Systemlast

Der Vorher-/Nachher-Bereich verwendet echte CPU-Zählerintervalle mit sichtbaren
Messzeiten und Stichprobenzahlen. Fehlende, veraltete oder unterbrochene Daten
werden nicht als null Prozent interpretiert. Nach einer Profiländerung läuft ein
kurzes Beobachtungsfenster weiter, auch bei minimiertem Fenster; danach pausiert
die normale Systemmessung dort wieder.

Die Gesamtlast kann sich durch Spiele, Downloads, Updates oder normale Arbeit
ändern. Der Vergleich weist deshalb keine kausale Einsparung, FPS-Steigerung oder
Temperatursenkung aus. Für Hardwareaussagen sind reproduzierbare Messungen am
Ziel-PC mit vergleichbarer Arbeitslast erforderlich.

## Primärquellen

- [SetProcessInformation und EcoQoS](https://learn.microsoft.com/windows/win32/api/processthreadsapi/nf-processthreadsapi-setprocessinformation)
- [Prozessprioritätsklassen](https://learn.microsoft.com/windows/win32/api/processthreadsapi/nf-processthreadsapi-setpriorityclass)
- [Run und RunOnce](https://learn.microsoft.com/windows/win32/setupapi/run-and-runonce-registry-keys)
- [RegOpenKeyTransactedW](https://learn.microsoft.com/windows/win32/api/winreg/nf-winreg-regopenkeytransactedw)
- [CommitTransaction](https://learn.microsoft.com/windows/win32/api/ktmw32/nf-ktmw32-committransaction)
