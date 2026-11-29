# Änderungsprotokoll

## 2.2.0

- GPU-Temperatur: einmalige, schreibgeschützte Abfrage der vom vorhandenen Windows-Grafiktreiber gemeldeten Haupttemperatur je physischem Grafikadapter. Keine zusätzlichen Treiber oder Bibliotheken.
- Fehlende oder unplausible Werte bleiben leer; Abfragezeit, Hardwarekennung und Quelle werden angezeigt. Keine automatische Abfrage, keine CPU-/Hotspot-Schätzung.
- Asynchrone Abfrage mit sichtbarem Zeitlimit; keine parallelen Sensorabfragen und keine verspätete Übernahme alter Werte.
- Native Integrations- und UI-Tests für Einheiten, ABI, Adapterfilter, nicht verfügbare Daten, Zeitlimit und ausdrücklich ausgelöste Abfrage.

Eine Sensorabfrage kann eine ruhende GPU kurz aufwecken. Keine Lüfter-, Takt-, Spannungs- oder Leistungssteuerung. Keine Temperatur- oder FPS-Gewinne behauptet.

## 2.1.0

- Systemlast: Suche nach Prozessname oder exakter PID, sichtbare Trefferzahl und numerisch sortierbare CPU-/RAM-Spalten.
- Wiederverwendete Prozesszeilen: laufende Messungen aktualisieren die Werte bestehender Prozessinstanzen statt die gesamte Tabelle neu aufzubauen; beendete Prozesse und wiederverwendete PIDs werden getrennt behandelt.
- Sichtbare Eigenlast des Cleaners (CPU und Working Set) aus derselben Prozessmessung, ohne zusätzliche Prozessabfrage.
- Neue UI-Regressionsprüfung für Suche, numerische Sortierung, Auswahl und Prozessidentität.

Keine neuen Systemeingriffe. Keine Lüftersteuerung, Energieplanwechsel oder garantierten Leistungsgewinne.

## 2.0.0

Vollständiger Umbau von der bisherigen Python-Konsole zu einer nativen
Windows-Anwendung mit C#/.NET 10 und WPF. Die Oberfläche und die Abläufe sind
deutschsprachig und auf konkrete, bewusst bestätigte Aktionen ausgerichtet.

### Neu

- **Übersicht und Systemlast:** reale CPU-, RAM- und Laufwerkswerte, CPU-Verlauf
  und Prozessliste mit gemessener Auslastung. Fehlende Werte werden ausdrücklich
  als nicht verfügbar angezeigt.
- **Speicheranalyse:** begrenzte, abbrechbare Metadatenanalyse für temporäre
  Benutzerdateien ab sieben Tagen sowie archivierte Fehlerberichte und
  Absturzabbilder ab 30 Tagen.
- **Kontrollierte Bereinigung:** leere Anfangsauswahl, Kategorien, konkrete
  Dateivorschau, ausdrückliche Zustimmung und erneute Prüfung vor jeder Löschung.
- **Lokaler Verlauf:** tatsächliche Ergebnisse einschließlich übersprungener und
  fehlgeschlagener Dateien, begrenzte Speicherung und manueller JSON-Export.
- **Desktop-Profil:** Windows-EcoQoS für ausdrücklich ausgewählte unterstützte
  Instanzen von OneDrive, Dropbox und Epic Games Launcher.
- **Gaming-Profil:** EcoQoS und zusätzlich Absenken einer normalen CPU-Priorität
  auf „Unter normal“ für diese Hintergrundprozesse.
- **Profilwiederherstellung:** dauerhaft gesicherte Ausgangswerte; Rücknahme auf
  Wunsch, bei Vordergrundnutzung und beim regulären Beenden; erneute Prüfung nach
  einem unerwarteten Ende.
- **Autostart:** Run-Übersicht und gesichertes Entfernen beziehungsweise
  Wiederherstellen unterstützter Steam-, Spotify- und Discord-Einträge des
  aktuellen Benutzers.
- **CPU-Beobachtungen:** sichtbare Vorher-/Nachher-Zeitfenster mit gültigen
  Messpunkten statt behaupteter Performancegewinne.
- **Bedienung:** native Fenster, Tastaturfokus, Kontrastunterstützung und
  virtualisierte Listen. Gestaltung nach der für WPF angepassten Unslop-Anleitung.
- **Auslieferung:** Windows-x64-ZIPs mit enthaltener .NET-Laufzeit oder als
  kleineres framework-dependent Paket, SHA-256-Prüfsummen und Benutzerhandbuch.

### Sicherheit und Zuverlässigkeit

- Fester Katalog von Bereinigungspfaden; keine frei wählbaren Löschverzeichnisse.
- Prüfung von Dateialter, Dateidentität, Verzeichnisidentitäten und Zugriffsstatus;
  Ausschluss von Reparse Points, Junctions, Links und mehrdeutigen Pfaden.
- Einzeldateilöschung über native Handles auf lokalen NTFS-Laufwerken;
  keine rekursive Verzeichnislöschung.
- Abbruch zwischen Dateien mit sichtbarem Teilergebnis und abschließendem Verlauf.
- Dauerhafte Sicherungen vor Prozess- und Autostartänderungen; beschädigte Daten
  werden nicht automatisch durch leere Dateien ersetzt.
- Registry-Transaktionen mit Schreibkonfliktprüfung vor dem Zustandsvergleich;
  ein erfolgreicher konkurrierender Schreiber wird nicht durch eine
  Wiederherstellung überschrieben.
- Prozessidentität umfasst Startzeit, Programmpfad, Benutzer und Sitzung.
  Erkannte fremde Einstellungsänderungen bleiben bei der Rücknahme erhalten.
- Eine App-Instanz pro Benutzerkonto über mehrere Anmeldesitzungen hinweg zum
  Schutz gemeinsamer Wiederherstellungsdaten.
- Plattformneutrale Kerntests, native Windows-Integrationstests und WPF-Prüfungen
  für Seiten und Bestätigungsdialoge in mehreren Fenstergrößen.

### Gegenüber der bisherigen Version geändert

- Die frühere Python-Konsole und pauschalen Bereinigungsabläufe werden durch die
  native Anwendung ersetzt. Der frühere Stand bleibt in der Git-Historie verfügbar.
- Die Anwendung arbeitet mit normalen Benutzerrechten und installiert keinen
  Hintergrunddienst.
- Benutzer entscheiden über jede Bereinigung, Profilanwendung und
  Autostartänderung anhand einer konkreten Vorschau. Ein bestätigtes temporäres
  Profil umfasst auch seine beschriebenen automatischen Rücknahmen.
- Normale Messungen pausieren bei minimiertem Fenster. Aktive Profilrücknahmen
  und ein laufender kurzer CPU-Vergleich werden weiter betreut.

### Grenzen dieser Version

- Bereinigung ist endgültig: kein Papierkorb und keine Wiederherstellung
  gelöschter Dateien durch das Tool.
- Profile können Hintergrundaufgaben verlangsamen und unterstützen einen bewusst
  begrenzten Programmkatalog. Sie werden nicht auf neu gestartete Prozesse übertragen.
- Die Autostartanzeige deckt Run-Einträge und eigene Sicherungen ab; sie bildet
  nicht sämtliche Windows-Startquellen oder `StartupApproved` ab.
- Keine Temperatur- oder FPS-Messung und kein garantierter Temperatur- oder
  Leistungsgewinn. Keine Lüftersteuerung oder Änderung von Lüfterkurven.
- Keine Energieplanwechsel, RAM-Leerung, Sicherheitsabschaltung, Dienstetweaks,
  Treiberinstallation oder Bereinigung von Shader-Caches, Spielständen und
  persönlichen Dokumenten.
- Die Pakete sind nicht mit einem Herausgeberzertifikat signiert. Prüfsummen
  werden mit dem jeweiligen offiziellen Release bereitgestellt.

Für die Bedienung, den Wechsel auf diese Version und das Entfernen der App siehe
das [Benutzerhandbuch](docs/user-guide.md). Build- und Veröffentlichungsablauf stehen
unter [Releases erstellen](docs/releasing.md).
