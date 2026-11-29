# UI-Richtung: Win11 Cleaner

## Grundlage

Diese Oberfläche folgt einer für eine native Windows-Anwendung angepassten
[Unslop-Anleitung](https://github.com/heydamir/unslop) von
**Damir Sokolovsky ([@heydamir](https://x.com/heydamir))**, lizenziert unter
[CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).

Gelesen wurden `skills/unslop/SKILL.md` sowie `references/signs.md`,
`references/tokens.md`, `references/refs.md` und `references/visuals.md`.
Die verwendete Fassung von `SKILL.md` hatte den Git-Blob
`93eed69f2a91b28035e91998a641d6a3faf9b62e`.
Die Anleitung wird als Designverfahren angewendet; sie wird nicht als
Laufzeitabhängigkeit eingebunden.

## Audit des Bestands

Das ursprüngliche `main.py` verwendet Cyan-Magenta-Verläufe in
`gradient_line`, `vertical_gradient` und `print_box`, Emoji-Dekoration in
`print_storage_box`, Großschrift und feste 54-Zeichen-Konsolenfelder.
`human_readable` zeigt unabhängig von der Größe nur MB. Blockierende
Aufrufe und `sleep` verhindern eine durchgehend bedienbare Oberfläche.
Die Store-Cache-Aktion zählt pauschal 10 MiB als vermeintliche Einsparung.

Die Neufassung zeigt ausschließlich tatsächlich ermittelte Werte. Ein
fehlender Wert wird als nicht verfügbar behandelt. Die reine Analyse
verändert keine Dateien. Eine neu hinzugefügte Funktion wird erst dann
als bedienbare Aktion sichtbar, wenn sie tatsächlich implementiert ist.

## Richtung in fünf Sätzen

- **Produkt:** Win11 Cleaner hilft Windows-Nutzern, Datenträgerspeicher und
  vermeidbare Hintergrundlast zu erkennen und gezielt zu reduzieren.
- **Charakter:** Ruhig, präzise, zugänglich.
- **Welt:** Ein übersichtliches Instrumentenpanel am eigenen Desktop.
- **Momente:** Ein echter CPU-Verlauf und klar gesetzte, gemessene
  Ergebnisse der Speicheranalyse.
- **Signatur:** Messungen tragen einen Zeitpunkt oder einen Zeitraum;
  aktuelle Werte und ältere Ergebnisse bleiben unterscheidbar.

## Neun Durchgänge

1. **Abstände:** 4-DIP-Raster, 240-DIP-Navigation, 32-DIP-Inhaltsränder,
   gleich hohe Tabellenzeilen und gleiche Innenabstände verwandter Panels.
2. **Farben:** Graphitneutrale Oberflächen, drei Textrollen und Türkis als
   Akzent für den CPU-Verlauf und ein zentrales Ergebnis.
3. **Icons:** Wenige eigene monochrome Vektorpfade in der Navigation,
   16 DIP, Strichstärke 1,5; keine Emoji und keine zusätzliche Iconbibliothek.
4. **Texte:** Kurze deutsche Handlungsnamen, konkrete Aussagen und
   nachvollziehbare Zustände. Keine erfundenen Einsparungen, Temperaturen,
   FPS-Werte oder Systembewertungen.
5. **Typografie:** Native Segoe UI, Größen 12/14/16/28/32 DIP,
   überwiegend normales und mittleres Gewicht, tabellarische Ziffern.
6. **Layout:** Native Fenstertitelleiste, feste Navigation und flexible
   Inhalte. Lange Seiten scrollen. Tabellen behalten eine begrenzte
   Ansichtsfläche und Zeilenvirtualisierung.
7. **Details:** Sichtbarer Tastaturfokus, unterscheidbare Auswahl und
   Hover-Zustände, 8-DIP-Bedienelemente und 12-DIP-Panels, vollständige Pfade
   über Tooltips und Tabellenkopie.
8. **Visuals:** Die Anwendung zeigt ihre echten Daten. Es gibt keine
   dekorativen Bilder, künstlichen Beispieldaten oder zusätzlichen Mini-Charts.
9. **Bewegung:** Keine dekorativen Daueranimationen. Ein Fortschrittsbalken
   ist nur während einer laufenden Arbeit sichtbar. Rückmeldungen erfolgen
   über Status und eindeutig deaktivierte konkurrierende Aktionen.

## Farbrollen

| Rolle | Farbe |
| --- | --- |
| Hintergrund | `#141415` |
| Navigation | `#0F0F10` |
| Panel | `#19191B` |
| Erhöhte Fläche | `#232325` |
| Auswahl | `#2D3735` |
| Haarlinie | `#2C2C2F` |
| Primärer Text | `#EDEDED` |
| Sekundärer Text | `#A1A1A6` |
| Metadaten | `#909096` |
| Akzent | `#6AC6B3` |
| Hauptbutton | `#EDEDED` mit Text `#171717` |

Brushes werden über `DynamicResource` verwendet. Dadurch kann die
Anwendung bei aktiviertem Windows-Kontrastmodus die Palette zentral durch
Systemfarben ersetzen. Fokus, Auswahl und Text dürfen dabei nicht allein
durch eine Farbnuance vermittelt werden.

## Funktionsumfang nach dem zweiten Schritt

Die Navigation enthält Übersicht, Speicher, Systemlast, Verlauf und
Informationen. Die Systemlastansicht bietet echte Messwerte und den
Einstieg in den Windows-Task-Manager. Die Anwendung zeigt nur bereits
implementierte Aktionen.

Die Speicheransicht trennt die schreibgeschützte Analyse, die bewusste
Auswahl von Bereichen und die Bestätigung des konkreten Löschplans.
Checkboxen sind anfangs nicht ausgewählt. Die Zeilenauswahl zeigt die
Dateivorschau; erst ein gesetzter Haken wählt einen Bereich zur
Bereinigung aus. Hinweise zur Analyse lassen sich separat aufklappen.

Der native Bestätigungsdialog zeigt Dateiliste, Umfang, ausgeschlossene
Dateien und Ablaufzeit des Plans. Der Hinweis auf **endgültiges Löschen
ohne Papierkorb** bleibt sichtbar. Der Nutzer muss eine anfangs leere
Bestätigung selbst setzen. Der Löschbutton ist vorher deaktiviert und
niemals die Standardaktion für die Eingabetaste. Abbrechen und Escape
schließen den Dialog ohne Zustimmung. Eine Wiederherstellung gelöschter
Dateien wird nicht versprochen.

Der Verlauf zeigt sowohl das Gesamtergebnis als auch Ergebnisse einzelner
Dateien und erlaubt einen Berichtsexport. Logische Dateigrößen werden
ausdrücklich von tatsächlich zusätzlich verfügbarem Laufwerksspeicher
unterschieden. Übersprungene oder inzwischen geänderte Dateien dürfen
nicht als erfolgreich gelöscht dargestellt werden.

## Prüfung unter Windows

- Anwendung bei normaler Größe und bei 1000 × 700 DIP öffnen.
- Windows-Skalierung 100 %, 150 % und 200 % prüfen.
- Navigation, Tabellen und Aktionen ausschließlich per Tastatur bedienen.
- Fokus, Auswahl, Hover, deaktivierte Aktionen und laufende Analyse prüfen.
- Lange Dateipfade, viele Zeilen, leere Ergebnisse und Fehlerzustände prüfen.
- Windows-Kontrastmodus verwenden; Text und Fokus müssen erkennbar bleiben.
- Rendering des echten WPF-Fensters prüfen, nicht nur die XAML-Quelldatei.

Diese Liste beschreibt die erforderlichen Prüfungen; sie ist keine
Behauptung, dass jeder manuelle Prüfschritt bereits durchgeführt wurde.
