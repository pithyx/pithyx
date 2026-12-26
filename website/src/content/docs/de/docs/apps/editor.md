---
title: 'Editor'
description: 'Die App Editor aus dem offiziellen Katalog: Text-, Konfigurations- und Codedateien bearbeiten, Markdown mit Vorschau schreiben und Binärdateien Byte für Byte ändern.'
status: ready
audience: user
sidebar:
  order: 25
---

Der **Editor** öffnet und ändert Textdateien direkt im Browser: Notizen, Konfigurationsdateien, Markdown und Code, dazu Binärdateien Byte für Byte. Er ist vom Pithyx-Projekt, gehört aber nicht zum Lieferumfang der Box; ein Administrator installiert ihn aus dem offiziellen Katalog im [Store](/de/docs/apps/store/).

## Öffnen und speichern

- Klick eine Text-, Markdown-, Konfigurations- oder Codedatei in [Dateien](/de/docs/apps/files/) doppelt an. Ohne den Editor öffnen sich diese Dateien im Betrachter, der sie nur anzeigt.
- **Neu** erstellt eine leere Datei, **Öffnen** holt eine aus deinen Ordnern, und auch Dateien, die du von deinem Computer auf das Fenster ziehst, öffnen sich.
- **Speichern** schreibt die Datei zurück, **Speichern unter** erstellt eine Kopie, wo du willst. Eine Datei, die du nur lesen darfst, kannst du als Kopie speichern.
- Mehrere Dateien öffnen sich als Tabs in einem Fenster, und jedes Fenster ist für sich. Eine nicht gespeicherte Datei fragt nach, bevor sie sich schließt, und nicht gespeicherter Text ist nach einem Neuladen der Seite noch da.

Nach einem Neuladen bittet dich der Editor, seine Dateien wieder zu öffnen: Sein Zugriff auf sie endet mit dem Fenster. Er sieht immer nur die Dateien, die du ihm gibst, und schickt nichts aus der Box hinaus.

## Schreiben

- **Farben** richten sich nach der Sprache der Datei; ändere sie in der Statusleiste, wenn der Editor falsch geraten hat.
- **Fehler** markiert er im Text bei JSON, YAML, TOML, XML, HTML, CSS, JavaScript, TypeScript, Python und SQL. Das hilft, bevor du einen Dienst mit einer kaputten Konfigurationsdatei neu startest.
- **Dokument formatieren** räumt JSON, YAML, Markdown, CSS, HTML, JavaScript und TypeScript auf.
- **Markdown** hat drei Ansichten: **Bearbeiten**, **Geteilt** mit der Vorschau neben dem Text und **Vorschau**.
- Zeilenenden und Kodierung bleiben, wie sie waren, solange du sie nicht in der Statusleiste änderst.

## Hex-Editor

Eine Datei, die kein Text ist, öffnet sich im Hex-Editor, und **Hex-Editor** in der Symbolleiste öffnet jede andere Datei darin. Er zeigt die Bytes als Zahlen und als Text, überschreibt oder fügt ein, springt zu einer Position und zeigt den Wert am Cursor als Zahl.

## Grenzen

Dateien dürfen bis zu 64 MB groß sein. Text muss in UTF-8 vorliegen; andere Dateien öffnen sich im Hex-Editor.

## Tastenkürzel

| Tasten                        | Aktion                                       |
| ----------------------------- | -------------------------------------------- |
| **Strg+S**                    | Speichern                                    |
| **Strg+Umschalt+S**           | Speichern unter                              |
| **Strg+O**                    | Öffnen                                       |
| **Alt+N**                     | Neue Datei                                   |
| **Alt+W**                     | Tab schließen                                |
| **Alt+Bild auf**, **Bild ab** | Vorheriger oder nächster Tab                 |
| **Strg+F**                    | Suchen und ersetzen                          |
| **Strg+Alt+G**                | Gehe zu Zeile                                |
| **Umschalt+Alt+F**            | Dokument formatieren                         |
| **Einfg** (Hex-Editor)        | Zwischen Überschreiben und Einfügen wechseln |
