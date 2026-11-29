# Sicherheitsmodell der Bereinigung

## Ablauf

1. **Analysieren** liest Metadaten aus einer festen Liste von Benutzerpfaden.
2. **Auswahl prüfen** erzeugt aus dieser Analyse einen kurzlebigen Löschplan.
   Dabei werden native Dateidentitäten und Verzeichnisidentitäten aufgenommen.
3. Ein separates Fenster zeigt die tatsächlich freigegebenen Dateien, Anzahl,
   logische Größe und Ablaufzeit. Die Zustimmung ist anfangs nicht gesetzt.
4. Erst nach Bestätigung und dauerhaft gespeichertem Startprotokoll beginnt
   die einzelne, erneut geprüfte Löschung.
5. Der Verlauf enthält das tatsächliche Ergebnis einschließlich übersprungener,
   fehlgeschlagener und nach Abbruch nicht mehr bearbeiteter Dateien.

Die Bereinigung ist endgültig und verwendet keinen Papierkorb. Gelöschte
Tempdateien werden nicht als wiederherstellbar beworben. Einstellungsänderungen
sind davon getrennt und dürfen eigene Wiederherstellungsfunktionen besitzen.

## Zulässige Ziele

| Kategorie | Pfad relativ zum lokalen AppData-Ordner des Benutzers | Mindestalter |
| --- | --- | --- |
| Temporäre Dateien | `Temp` | 7 Tage |
| Archivierte Fehlerberichte | `Microsoft/Windows/WER/ReportArchive` | 30 Tage |
| Absturzabbilder | `CrashDumps` | 30 Tage |

Die App bietet keine frei editierbaren Bereinigungspfade an. Die bekannte
Windows-Ordnerzuordnung wird geprüft; es gibt keinen Ersatzpfad aus dem
Arbeitsverzeichnis oder einem geratenen Benutzerprofil.

Die normale Analyse erkennt Kandidaten anhand des Änderungsdatums. Die native
Freigabe verlangt zusätzlich ein ausreichend altes Erstellungsdatum. Eine neu
extrahierte Datei mit historischem Änderungsdatum wird deshalb nicht gelöscht.

## Prüfungen unmittelbar vor jeder Löschung

- Der Plan stammt aus derselben Service-Instanz, ist noch gültig und unverbraucht.
- Zielkategorie und exakter Pfad gehören zur festen Allowlist.
- Das Dateisystem ist ein lokales, fest verbundenes NTFS-Laufwerk. Andere
  Dateisysteme können analysiert werden, werden aber nicht automatisch bereinigt.
- Verzeichnisse vom Laufwerksstamm bis zum Elternverzeichnis werden über
  native Handles geprüft und während des Vorgangs gegen Austausch gesperrt.
- Reparse Points, Junctions, symbolische Links, Gerätepfade, Netzwerkpfade,
  alternative Datenströme und mehrdeutige Pfade sind ausgeschlossen.
- Die Datei wird exklusiv geöffnet. Offene Dateien werden übersprungen.
- Dateidentität, Verzeichnisidentitäten, Größe, Erstellungs- und Änderungszeit
  stimmen mit der freigegebenen Vorschau überein.
- System-, schreibgeschützte, verschlüsselte, ausgelagerte oder mehrfach
  verlinkte Dateien sind ausgeschlossen.
- Gelöscht wird ausschließlich die geöffnete reguläre Datei über ihr Handle.
  Es gibt keine rekursive Verzeichnislöschung.

Ein Löschplan ist nicht importierbar und kann nicht als JSON wieder ausgeführt
werden. Die 15-Minuten-Gültigkeit wird auch gegen monotone Zeit geprüft;
Rückstellen der Systemuhr verlängert sie nicht.

## Abbruch, Fehler und Verlauf

Abbruch stoppt zwischen Dateien. Bereits abgeschlossene Löschungen bleiben
abgeschlossen. Das Schließen des Fensters wartet auf Abbruch und abschließendes
Protokoll, statt eine laufende Bereinigung im Hintergrund fortzuführen.

Der Verlauf liegt lokal unter `%LOCALAPPDATA%/Win11Cleaner/history.json` und
ist begrenzt. Er enthält Dateinamen und Resultate, keine vollständigen
Benutzerpfade. Ein JSON-Export erfolgt nur auf ausdrückliche Dateiauswahl.
Beschädigte Verlaufsdaten werden nicht still überschrieben. Kann der Start
nicht protokolliert werden, findet keine Bereinigung statt.

Die dargestellten gelöschten Bytes sind die Summe erfolgreich gelöschter
logischer Dateigrößen. Kompression, Dateisystemverwaltung und gleichzeitige
Aktivitäten anderer Programme können die Änderung des freien Platzes beeinflussen.

## Verbleibende Grenzen

Alte temporäre Dateien können noch manuell benötigte Daten enthalten; deshalb
bleibt die konkrete Vorschau notwendig. Fehlerberichte können für eine laufende
Problemanalyse wichtig sein und werden nicht ungefragt ausgewählt.

Die App läuft mit den Rechten des aktuellen Benutzers. Sie ist kein Schutz vor
einem bereits kompromittierten Windows-Kernel oder gleichberechtigtem Code, der
die App selbst verändert. Es werden keine zusätzlichen Rechte angefordert.

## Referenzen

- [CreateFile und Share-Modi](https://learn.microsoft.com/windows/win32/api/fileapi/nf-fileapi-createfilew)
- [SetFileInformationByHandle](https://learn.microsoft.com/windows/win32/api/fileapi/nf-fileapi-setfileinformationbyhandle)
- [FILE_DISPOSITION_INFO](https://learn.microsoft.com/windows/win32/api/winbase/ns-winbase-file_disposition_info)
- [Reparse Point Operations](https://learn.microsoft.com/windows/win32/fileio/reparse-point-operations)
