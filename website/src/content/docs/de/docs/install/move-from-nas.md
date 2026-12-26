---
title: 'Von einem anderen NAS umziehen'
description: 'Deine Dateien Schritt für Schritt von einem alten NAS auf eine Pithyx-Box umziehen: was mitkommt, zwei Wege zu kopieren, was du prüfst und was mit dem alten Gerät passiert.'
status: ready
audience: admin
sidebar:
  order: 8
---

Pithyx übernimmt kein anderes System. Du richtest die neue Box ein, kopierst die Dateien über das Netzwerk und nutzt das alte NAS weiter, bis alles da und geprüft ist. Diese Seite zeigt, wie das geht, ohne dass deine Dateien auch nur einen Moment lang nur einmal existieren.

:::danger[Zieh nicht die Platten um]
Die Platten eines anderen NAS-Systems kann Pithyx in der Regel nicht lesen, und einen Pool darauf anzulegen löscht sie. Bau die Box mit anderen Platten und lass das alte NAS, wie es ist, bis du fertig bist. Die eine Ausnahme sind Platten mit einem ZFS-Pool: Die kannst du [importieren](/de/docs/admin/storage/#importieren-und-exportieren), zuerst schreibgeschützt.
:::

## Was mitkommt

| Vom alten NAS                            | Auf der Pithyx-Box                                                                   |
| ---------------------------------------- | ------------------------------------------------------------------------------------ |
| Dateien und Ordner mit ihrem Datum       | Über das Netzwerk kopiert                                                            |
| Benutzer, Passwörter, Gruppen und Rechte | Neu angelegt, denn Passwörter lassen sich aus einem anderen System nicht auslesen    |
| Snapshots und ältere Versionen           | Bleiben auf dem alten NAS                                                            |
| Apps, Container und ihre Daten           | Neu installiert; zieh die Daten mit dem Export der App selbst um, wenn sie einen hat |
| Backups, die das alte NAS gemacht hat    | Kann nur das Programm öffnen, das sie gemacht hat                                    |

## 1. Die Box einrichten

1. [Installiere Pithyx](/de/docs/install/installer/) und geh die [erste Einrichtung](/de/docs/install/first-setup/) durch.
2. Lege einen [Pool](/de/docs/admin/storage/) an, der Platz für alles und noch etwas mehr hat. Ein Mirror oder RAID-Z läuft weiter, wenn eine Platte ausfällt.
3. Lege die [Benutzer und Gruppen](/de/docs/admin/users-and-groups/) und die [freigegebenen Ordner](/de/docs/admin/shared-folders/) an. Setze die Rechte jetzt, dann bekommen die kopierten Dateien sie gleich.
4. Schalte SMB unter [Dateidienste](/de/docs/admin/file-services/) ein.

## 2. Die Dateien kopieren

Fang mit einem kleinen Ordner an und sieh dir das Ergebnis an, bevor du den Rest kopierst. Während du kopierst, sollte niemand Dateien auf dem alten NAS ändern, oder du lässt die Kopie am Ende ein zweites Mal laufen.

### Mit einem Computer, über Netzlaufwerke

Das geht mit jedem NAS. Verbinde den freigegebenen Ordner des alten NAS und den der Pithyx-Box als Netzlaufwerke ([Von anderen Geräten zugreifen](/de/docs/user/file-access/)) und kopiere vom einen auf das andere. Melde dich an der Box als der Benutzer an, dem die Dateien gehören sollen. Alle Daten laufen durch den Computer, nimm also ein Kabel statt WLAN und lass den Computer wach.

### Ohne Computer, mit einem Server-Backup

Bietet das alte NAS SSH und hat es rsync mit dem Hilfsprogramm `rrsync`, holt sich die Box die Dateien selbst: mit einem [Server-Backup](/de/docs/apps/backup/servers/) in der App **Backup**. Es darf tagelang laufen, macht nach einer Unterbrechung weiter, und der nächste Lauf holt nur, was sich seitdem geändert hat. Der letzte Lauf vor dem Wechsel ist darum kurz.

1. Füge das alte NAS unter **Server** hinzu und lege ein Server-Backup seiner Ordner mit **Gehört der Box** an.
2. Ist der letzte Lauf fertig, öffne den Ordner des Backups in [Dateien](/de/docs/apps/files/) und kopiere den Inhalt in deine freigegebenen Ordner. Das braucht den Platz doppelt, bis du das Server-Backup mit **Auch den Ordner und alle seine Versionen löschen** löschst.

Endet der Test mit [`backup.server.rsync_missing`](/de/docs/reference/errors/#backup.server.rsync_missing), fehlt dem alten NAS eins von beiden; kopiere dann über Netzlaufwerke.

## 3. Prüfen

- Vergleiche die Zahl der Dateien und die Größe jedes Ordners auf beiden Seiten.
- Öffne einige Dateien jeder Art, auch große und alte.
- Melde dich als ein anderer Benutzer an und sieh nach, ob er erreicht, was er soll, und sonst nichts.
- Verbinde deine Computer und Telefone mit der neuen Box und benutze sie eine Weile.

## 4. Sichern, dann das alte NAS in Rente schicken

Mach ein [Box-Backup](/de/docs/apps/backup/) der neuen Box, bevor du am alten NAS etwas änderst. Das alte NAS ist ein guter Ort dafür: Gib dort einen leeren Ordner frei und füge ihn als **Netzwerkordner** hinzu. Dann liegen die Dateien wieder auf zwei Geräten, jetzt mit Versionen und Tests, und das alte NAS hat eine neue Aufgabe. Lösche seine alten Dateien erst, wenn das erste Backup geklappt hat und dir nichts mehr fehlt.

Pithyx ist jung. Behalte von allem, was du nicht ersetzen kannst, eine zweite Kopie, bis du die Box aus dem Alltag kennst.
