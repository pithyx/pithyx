---
title: 'Container'
description: 'Die App Container: eigene Docker-Compose-Projekte neben den Store-Apps betreiben, sehen, was sie brauchen, ihre Logs lesen, ein Terminal öffnen, ihnen Rechte und freigegebene Ordner geben und sie wieder entfernen.'
status: ready
audience: admin
since: '1.5.0'
sidebar:
  order: 22
---

Mit **Container** betreibst du eigene Docker-Container auf der Box, neben den Apps aus dem [Store](/de/docs/apps/store/). Du gibst der App eine Compose-Datei, die Box zeigt, was die Datei will, und du entscheidest. Die App ist für Administratoren.

Nimm eine App aus dem Store, wenn es sie dort gibt: Sie ist für die Box eingerichtet und aktualisiert sich selbst. Container ist für alles andere, was es als Docker-Image gibt.

## Projekte

![Die App Container mit der Liste der Projekte, ihrem Status, ihrer Adresse, CPU und RAM und rechts den Details des ausgewählten Projekts](../../../../../assets/screenshots/containers.de.webp)

_Die Projekte einer Box. Die Adresse öffnet die Weboberfläche eines Projekts._

Ein Projekt ist eine Compose-Datei mit einem oder mehreren Containern, die zusammengehören, zum Beispiel eine Foto-App mit ihrer Datenbank. **Projekte** listet sie mit Status, Adresse und dem auf, was sie gerade an CPU und RAM brauchen; **Karten** und **Liste** wechseln die Ansicht. Die Adresse besteht aus dem Namen, unter dem du den Desktop geöffnet hast, und dem Port, den das Projekt veröffentlicht. Ports, die bekanntlich keine Webseiten sind, etwa die von Datenbanken, fehlen dort.

**Projekt öffnen**, ein Doppelklick oder die Eingabetaste zeigt die eigene Seite des Projekts mit seinen Containern, seinen Logs, einem Terminal, seiner Compose-Datei und seinen Einstellungen.

**Container** in der Navigation listet die Container aller Projekte zusammen auf, mit Image, Ports, Netzwerkverkehr und Neustarts. CPU und RAM werden nur gemessen, solange die App offen ist.

## Ein Projekt hinzufügen

1. Wähl **Projekt hinzufügen**.
2. Füg die Compose-Datei ein oder wähl **Datei öffnen**. Nutzt die Datei Variablen, trag sie unter **Variablen (.env, optional)** ein. Von dort liest sie auch eine Zeile `env_file: .env`. Gib dem Projekt einen Namen; er lässt sich später nicht ändern.
3. Wähl **Prüfen**. Noch startet nichts: Die Box liest die Datei und zeigt die Container, ihre Ports, die freigegebenen Ordner, die sie nutzen, und die Rechte, die sie verlangen.
4. Wähl den Pool, wenn das das erste Projekt oder die erste App auf der Box ist, und dann **Erstellen und starten**.

Die Box lädt dann die Images herunter und startet die Container. Das läuft im Hintergrund, du kannst das Fenster also schließen. Später öffnet **Bearbeiten** die Datei wieder, und nur geänderte Container werden neu erstellt.

Ein Dienst, der sein Image selbst baut (`build:`), geht nicht; nenn stattdessen ein fertiges Image.

### Freigegebene Ordner

Schreib einen freigegebenen Ordner mit seinem Pfad auf der Box in die Compose-Datei. [Einstellungen > Freigegebene Ordner](/de/docs/admin/shared-folders/) zeigt ihn unter dem Namen des Ordners:

```yaml
services:
  web:
    image: nginx:stable
    ports:
      - '8080:80'
    volumes:
      - /tank/shares/documents:/usr/share/nginx/html:ro
      - ./config:/config
```

Der Container kann dort lesen und schreiben, ohne dass sich die Rechte des Ordners ändern, und was er schreibt, können alle nutzen, die den Ordner nutzen dürfen. Häng `:ro` an, wenn er nur lesen soll.

Pfade, die mit `./` beginnen, liegen im eigenen Ordner des Projekts auf der Box. Die Seite des Projekts zeigt ihn unter **Compose-Datei**.

### Die Box selbst erreichen

Container erreichen das Internet und dein Netzwerk, aber nicht die Dienste der Box. **Darf die Dienste der Box erreichen** erlaubt das, etwa für einen Container, der einen freigegebenen Ordner über SMB oder die Weboberfläche der Box nutzt. Einen freigegebenen Ordner wie oben einzuhängen braucht das nicht.

:::caution
Die Ports, die ein Projekt veröffentlicht, sind für dein ganzes Netzwerk offen, auch wenn die [Firewall](/de/docs/admin/network/) der Box an ist. Veröffentliche nur Ports, die du brauchst, und gib einer Weboberfläche ein Passwort.
:::

## Logs

![Die Seite eines Projekts mit dem Reiter Logs: Zeilen seiner Container mit ihrer Zeit, eine Warnung ist markiert, darüber Container, Stufe, Suche und Anhalten](../../../../../assets/screenshots/containers-logs.de.webp)

_Die Logs eines Projekts, mit den Zeilen aller Container in einer Liste._

**Logs** auf der Seite eines Projekts zeigt, was seine Container schreiben, live und nach Zeit geordnet. Wähl einen einzelnen Container oder eine Stufe, oder such nach einem Text; **Ältere Zeilen laden** geht weiter zurück. **Anhalten** hält die Liste an, während du liest, **Live** springt zurück zur neuesten Zeile. Die Stufe stammt aus der Zeile selbst; nennt ein Programm keine, steht auch keine da.

- **Herunterladen** speichert alles, was die Box von einem Container noch hat, als Textdatei.
- **Leeren** blendet aus, was bisher geschrieben wurde, und zwar für alle Administratoren. Das lässt sich nicht rückgängig machen.
- **Eigenes Fenster** öffnet die Logs neben dem Rest, damit du sie im Blick hast, während du etwas anderes machst. Zeigt die Seite mehrere Container, wählst du einen davon aus.

Jeder Container behält höchstens 50 MB, die ältesten Zeilen fallen zuerst weg. Die **Einstellungen** der App ändern das für alle Projekte, die **Einstellungen** auf der Seite eines Projekts für dieses eine. Richtet eine Datei ihr `logging` selbst ein, gelten ihre eigenen Grenzen.

Die Logs stehen nicht im [Protokoll-Center](/de/docs/apps/log-center/), weil sie es schnell füllen würden. **Auch ins Protokoll-Center schreiben** in den Einstellungen eines Projekts nimmt sie ab dann dort auf, damit du sie zusammen mit dem Rest der Box durchsuchen kannst. Endet ein Container mit einem Fehler oder startet er ständig neu, steht das immer dort.

## Terminal

**Terminal** öffnet eine Kommandozeile in einem laufenden Container, auf der Seite eines Projekts oder aus der Liste der Container. Du bist dann im Container, nicht auf der Box. Nutz es, um dich umzusehen oder einen Befehl auszuführen, den die Anleitung des Images verlangt. Was du außerhalb von Volumes und freigegebenen Ordnern änderst, ist weg, sobald der Container neu erstellt wird.

Das Terminal startet als root im Container, mit bash, wenn das Image sie hat, sonst mit sh. Wähl den Benutzer des Images, wenn ihm Dateien gehören sollen. Ein Image ganz ohne Shell hat kein Terminal.

Hat ein Projekt ein Recht mit **Hohes Risiko** oder **Root-Zugriff**, fragt die Box zuerst nach deinem Passwort, denn das Terminal kann alles, was der Container kann. Das gilt auch für die Container des Systems. Jedes geöffnete Terminal steht im Audit-Protokoll. Wenn du das Fenster schließt oder dich abmeldest, endet es.

**Strg+F6** verlässt das Terminal mit der Tastatur, **Strg+Umschalt+C** kopiert und **Strg+Umschalt+V** fügt ein.

## Besondere Rechte

![Der zweite Schritt beim Hinzufügen eines Projekts mit den Rechten, die die Compose-Datei verlangt, jedes mit seinem Risiko, und den Feldern zum Bestätigen](../../../../../assets/screenshots/containers-rights.de.webp)

_Was eine Datei über die Abschottung hinaus will, steht mit seinem Risiko da, bevor etwas startet._

Projekte laufen abgeschottet von der Box. Manche brauchen mehr, etwa eine Grafikkarte, das Netzwerk der Box oder einen Ordner, der nicht freigegeben ist. Container lehnt das nicht ab, sondern zeigt jedes Recht mit seinem Risiko und fragt dich:

| Kennzeichen      | Beispiele                                                           | Was du bestätigst                                                 |
| ---------------- | ------------------------------------------------------------------- | ----------------------------------------------------------------- |
| **Erhöht**       | eine Grafikkarte                                                    | ein Kästchen                                                      |
| **Hohes Risiko** | das Netzwerk der Box, ein Ordner außerhalb der freigegebenen Ordner | ein Kästchen und dein Passwort                                    |
| **Root-Zugriff** | `privileged`, der Docker-Socket, eine ganze Festplatte              | ein Kästchen, dein Passwort und der eingetippte Name des Projekts |

Will eine spätere Fassung der Datei mehr, fragt die Box erneut. Um ein Recht wegzunehmen, entfern seine Zeile aus der Datei. Jedes Recht, das du gibst, steht im Audit-Protokoll im [Protokoll-Center](/de/docs/apps/log-center/). Die ganze Liste steht unter [Container-Projekte](/de/docs/developers/daemon/containers/#rechte).

## Symbol

Die Seite eines Projekts hat unter **Einstellungen** den Knopf **Symbol ändern**. Wähl ein Symbol, ein eigenes Bild oder **Von der Weboberfläche holen**: Dann fragt die Box das laufende Projekt nach dem kleinen Bild, das ein Browser in seinem Tab zeigt. Sie fragt nur das Projekt selbst, nie das Internet.

## Stoppen und entfernen

**Stoppen** beendet die Container eines Projekts; es bleibt gestoppt, bis du es startest, auch nach einem Neustart der Box. Laufende Projekte kommen nach einem Neustart von selbst wieder.

**Entfernen** fragt, was mit den Dateien und Volumes des Projekts geschieht:

- **Behalten**: Sie bleiben auf dem Pool. Ein neues Projekt mit demselben Namen übernimmt sie.
- **Löschen**: Sie werden mit ihren Snapshots endgültig gelöscht, auch Datenbanken.

Freigegebene Ordner werden nie angefasst.

:::note
Die App [Backup](/de/docs/apps/backup/) sichert die Volumes von Projekten noch nicht. Leg Daten, die du nicht verlieren darfst, in einen freigegebenen Ordner, und lass das Projekt seine Datenbank dorthin exportieren.
:::

## Container des Systems

Auch manche Store-Apps haben Container. Die Box startet und stoppt sie selbst, deshalb blendet die App sie aus. **Container des Systems zeigen** in den Einstellungen von Container zeigt sie mit an. Wenn du einen stoppst, steht seine App still, bis die Box ihn zurückholt. Steuere diese Apps also im Store.

## Wenn etwas nicht geht

- **Der Status ist "Läuft nicht" oder "Läuft teilweise"**: Das Projekt zeigt den Grund, den die Box von Docker bekommen hat. Ein Start, der fehlschlug, weil ein Image nicht geladen werden konnte, wird nach 1, 5 und 15 Minuten wiederholt.
- **"Startet ständig neu"**: Der Container endet gleich nach seinem Start, oft weil eine Variable oder ein Ordner fehlt. Den Grund nennen meist seine **Logs**.
- **Das Projekt wartet auf einen Pool**: Ein freigegebener Ordner, den es nutzt, liegt auf einem Pool, der gesperrt ist oder fehlt. Es startet, sobald der Pool zurück ist.
- **Keine Adresse**: Das Projekt veröffentlicht keinen Port oder nur Ports, die keine Webseiten sind.
- **Die Adresse öffnet sich nicht**: Warte, bis der Status **Läuft** ist, und prüf, ob der Webserver des Containers auf dem Port lauscht, den die Datei nennt.
