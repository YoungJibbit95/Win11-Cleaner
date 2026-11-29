# Architektur

`Win11Cleaner.Core` enthält unveränderliche Analyseergebnisse, Pfadregeln und
Aufwandsgrenzen. Der Scanner liest nur Metadaten, durchläuft Verzeichnisse
einmal und meldet Fortschritt gedrosselt. Die Tests laufen auch unter Linux.

`Win11Cleaner.Windows` kapselt Windows-APIs und feste Bereinigungskategorien.
Die Benutzeroberfläche kann keine beliebigen Löschpfade oder Shell-Befehle
übergeben. Windows-spezifische Prüfungen laufen auf einem Windows-Runner.

`Win11Cleaner.App` ist eine WPF-Anwendung ohne Browserlaufzeit und ohne
Drittanbieterpakete. Aufwändige Arbeit läuft außerhalb des UI-Threads.
Systemwerte werden regulär alle drei Sekunden abgefragt, Prozesse nur auf
der Seite Systemlast. Manuelles Aktualisieren und Seitenwechsel können eine neue
Abfrage anfordern; überlappende Abfragen werden zusammengeführt. Beim Minimieren
stoppt die Abfrage, außer während des kurzen Vergleichs nach einer Profiländerung.
Ein aktives Profil prüft separat alle zwei Sekunden den Vordergrund. Es wird kein Dienst,
Autostarteintrag oder Task Scheduler Job für die Anwendung installiert.

Unbekannte CPU-Werte bleiben leer bis zur zweiten Messung. CPU-Differenzen
verwenden monotone Zeit und PID plus Startzeit. Temperaturwerte werden nicht
aus ACPI-Zonen als CPU-Temperatur ausgegeben. Die GPU-Abfrage erfolgt separat
und ausschließlich nach ausdrücklichem Klick via D3DKMT (gdi32.dll aus
System32). D3DKMTEnumAdapters2 liefert kurzlebige Adapterhandles; sie werden
nach den lesenden Abfragen geschlossen. D3DKMTQueryAdapterInfo liest
Adaptertyp, Anzahl physischer Adapter, Geräte-IDs und den Haupttemperaturwert
aus D3DKMT_ADAPTER_PERFDATA in Zehntelgrad Celsius. Software-, indirekte,
paravirtualisierte, Test- und Prototypadapter werden ausgeschlossen. Maximal
32 logische Adapter und 64 physische Sensorzeilen werden verarbeitet. Null
und Werte über 150 °C werden nicht angezeigt. Das native ABI wird geprüft;
eine tatsächliche Hardwaremessung ist in virtueller CI nicht garantiert.

Die App führt höchstens eine Abfrage gleichzeitig auf einem Worker aus.
Nach acht Sekunden meldet sie ein Zeitlimit; ein laufender Treiberaufruf
wird nicht gewaltsam beendet. Verspätete Werte werden verworfen. Die nächste
Abfrage bleibt bis zum Ende des alten Aufrufs gesperrt; Schließen bleibt möglich.
Keine regelmäßige GPU-Abfrage, kein Anlegen eines Grafikdevices. Auch eine
reine Abfrage kann die GPU aufwecken. Keine anderen Felder der Leistungsstruktur
werden für die Anzeige verwendet. Das Programm installiert keinen Sensortreiber
und besitzt keine Lüftersteuerung.

Microsoft-Referenzen: [Adapter-Enumeration](https://learn.microsoft.com/windows-hardware/drivers/ddi/d3dkmthk/nf-d3dkmthk-d3dkmtenumadapters2),
[Adapterabfragen](https://learn.microsoft.com/windows-hardware/drivers/ddi/d3dkmthk/nf-d3dkmthk-d3dkmtqueryadapterinfo),
[Temperatur-Einheit und Struktur](https://learn.microsoft.com/windows-hardware/drivers/ddi/d3dkmthk/ns-d3dkmthk-_d3dkmt_adapter_perfdata).

Die Anwendung startet als normaler Benutzer (`asInvoker`). Windows-Update,
Prefetch, Shader-Caches, Browserprofile, Downloads, Dokumente und Spielstände
gehören nicht zu den automatischen Bereinigungszielen.

## Build und Verifikation

- .NET 10 SDK, `global.json` lässt gewartete Feature-Bänder zu.
- Keine NuGet-Bibliotheken außerhalb der .NET-/Windows-Referenzpakete.
- Deterministischer Release-Build; Compilerwarnungen gelten als Fehler.
- Ausführbare, dependency-freie Testsuiten geben bei Fehlern einen Exitcode 1 aus.
- `--smoke-test <directory>` rendert jede echte WPF-Seite in zwei Fenstergrößen
  und scheitert bei Binding-Fehlern. Dabei erfolgt keine Bereinigung.

## Einstellungen und Wiederherstellung

`AtomicLocalStore<T>` speichert begrenzte, validierte Dokumente über denselben
geprüften handle-relativen Dateizugriff wie der Verlauf. Profil-Ausgangswerte und
Autostartbefehle liegen in getrennten festen Dateien. Neue Änderungen beginnen
erst nach gesichertem Ausgangszustand; Wiederherstellung bleibt auch verfügbar,
wenn nur das menschenlesbare Aktionsprotokoll beschädigt ist.

`BackgroundSessionService` kapselt Identitätsprüfung, EcoQoS, Priorität und
Rücknahme. `StartupService` kapselt den festen HKCU-Run-Schlüssel und native
Registry-Transaktionen. Keine UI-Komponente führt einen angezeigten Autostartbefehl
aus. Details stehen in [Profile und Wiederherstellung](performance-and-recovery.md).

## API-Referenzen

- [GetSystemTimes](https://learn.microsoft.com/windows/win32/api/processthreadsapi/nf-processthreadsapi-getsystemtimes)
- [GlobalMemoryStatusEx](https://learn.microsoft.com/windows/win32/api/sysinfoapi/nf-sysinfoapi-globalmemorystatusex)
- [GetFileInformationByHandle](https://learn.microsoft.com/windows/win32/api/fileapi/nf-fileapi-getfileinformationbyhandle)
- [SetFileInformationByHandle](https://learn.microsoft.com/windows/win32/api/fileapi/nf-fileapi-setfileinformationbyhandle)
- [.NET-Support](https://dotnet.microsoft.com/platform/support/policy/dotnet-core)
