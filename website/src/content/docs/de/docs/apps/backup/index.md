---
title: 'Die App Backup'
description: 'Was die App Backup macht, welche Art von Backup du brauchst, das erste Backup in ein paar Minuten und woran du erkennst, dass es funktioniert.'
status: ready
audience: admin
since: '1.4.0'
sidebar:
  order: 3
---

Die App **Backup** kopiert deine Dateien und Apps an einen Ort außerhalb der Box und holt sie zurück, wenn etwas schiefgeht. Platten gehen kaputt, jemand löscht den falschen Ordner, Schadsoftware verschlüsselt Dateien: Gespiegelte Platten oder ein Snapshot in der Box helfen nicht gegen all das, ein Backup auf einem anderen Gerät schon. Die App ist für Administratoren.

![Die App Backup auf ihrer Übersicht: vier Kacheln, ein Kalender der Läufe, was gerade läuft, was Aufmerksamkeit braucht und ein Diagramm der Daten](../../../../../../assets/screenshots/backup-overview.de.webp)

_Die Übersicht zeigt, ob alles in Ordnung ist._

## Das erste Backup

1. Öffne **Backup** im Pithyx-Menü und wähle **Backup hinzufügen**, dann **Ordner und Apps dieser Box sichern**.
2. **Wohin soll dein Backup?** In einen Ordner auf einem anderen NAS oder einem PC, auf gemieteten Speicher, eine zweite Pithyx-Box oder einen eigenen Server. Gib Adresse, Benutzer und Passwort ein.
3. **Was möchtest du sichern?** Hake an, was du nicht verlieren willst, danach die Apps.
4. **Wann soll gesichert werden?** Jede Nacht ist eine gute Wahl.
5. Wähle **Backup erstellen und starten**. Die Box zeigt einen **Schlüssel**. Heb ihn außerhalb der Box auf, zum Beispiel in einem Passwortmanager oder ausgedruckt auf Papier: Das Backup ist verschlüsselt, und ohne den Schlüssel kann es niemand lesen, auch du nicht.

Ab jetzt macht die Box das von allein und meldet sich nur, wenn etwas nicht stimmt. Mehr zu jedem Schritt: [Box-Backups](/de/docs/apps/backup/box-backups/).

## Welche Art von Backup?

| Du willst                                                              | Nimm                                                                                                          |
| ---------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------- |
| Ordner und Apps dieser Box sichern, mit früheren Versionen             | ein [Box-Backup](/de/docs/apps/backup/box-backups/), die übliche Wahl                                         |
| eine einfache Kopie auf einem Server, die du ohne Pithyx öffnen kannst | einen [Spiegel](/de/docs/apps/backup/mirrors/), am besten neben einem Box-Backup, denn er hat keine Versionen |
| die Dateien eines Linux-Servers auf dieser Box sammeln                 | ein [Server-Backup](/de/docs/apps/backup/servers/)                                                            |
| Benutzer, Rechte und Einstellungen der Box sichern                     | das [Konfigurations-Backup](/de/docs/admin/backup/) in den Einstellungen                                      |

Gut für zu Hause: ein Box-Backup auf ein Gerät im Haus, weil es schnell ist, ein zweites an einen Ort außerhalb, weil es auch einen Brand oder Diebstahl übersteht, und ein Konfigurations-Backup, nachdem du etwas geändert hast. Jedes Box-Backup hat seinen eigenen Ort, Zeitplan und Schlüssel.

## Etwas zurückholen

**Wiederherstellen** in der App öffnet eine Version als Ordner, in denen du stöberst. Hake an, was du brauchst, und leg es an seinen alten Ort oder daneben. Die Seite durchsucht auch alle Versionen nach dem Namen, wenn du nicht weißt, seit wann eine Datei fehlt. Ist die ganze Box weg, installierst du Pithyx auf einer neuen und öffnest das Backup dort mit seinem Schlüssel. Alles dazu steht unter [Wiederherstellen](/de/docs/apps/backup/restore/).

## Woran du erkennst, dass es funktioniert

- Die [Übersicht](/de/docs/apps/backup/overview/) zeigt jeden Tag in einem Kalender, und **Braucht Aufmerksamkeit** listet jedes Problem mit der Schaltfläche, die hilft.
- Die Box sagt den Administratoren Bescheid, wenn ein Backup fehlschlägt, Dateien auslässt oder zu lange nicht geklappt hat, auf Wunsch auch per E-Mail oder Push, wenn du das unter [Benachrichtigungen](/de/docs/admin/notifications/) eingerichtet hast.
- Einmal im Monat stellt die Box ein neues Box-Backup zur Probe wieder her und vergleicht es mit deinen Dateien ([Wiederherstellungstest](/de/docs/apps/backup/box-backups/#wiederherstellungstest)).
- Ist ein Backup dort, wo es liegt, beschädigt, heilt **Reparieren** es aus den Dateien auf der Box ([Schäden und Reparatur](/de/docs/apps/backup/box-backups/#schäden-und-reparatur)).
- Ist das andere Gerät aus oder reißt die Verbindung ab, [versucht die Box es noch einmal](/de/docs/apps/backup/box-backups/#wenn-ein-lauf-ausfällt-oder-fehlschlägt).

## Was sie noch nicht kann

- Platten, die du über USB anschließt, und Objektspeicher (S3) sind noch keine Ziele.
- Ein Backup ist eine Kopie. Geht das Gerät verloren, auf dem es liegt, ist auch das Backup weg. Mach von dem, was dir am wichtigsten ist, ein zweites.
- Wer die Box als Administrator übernimmt, erreicht auch die Orte, an die sie sichert. Davor schützt ein Gerät, das von dem Backup-Ordner selbst Snapshots oder Kopien macht.

## Jede Seite der App

- [Übersicht](/de/docs/apps/backup/overview/) und [Aktivität](/de/docs/apps/backup/activity/): was passiert ist, was läuft und was dich braucht.
- [Box-Backups](/de/docs/apps/backup/box-backups/), [Ziele](/de/docs/apps/backup/targets/) und [Spiegel](/de/docs/apps/backup/mirrors/): von dieser Box an einen anderen Ort.
- [Server-Backups](/de/docs/apps/backup/servers/): von einem Linux-Server auf diese Box.
- [Wiederherstellen](/de/docs/apps/backup/restore/): Dateien, Ordner und Apps zurückholen.
