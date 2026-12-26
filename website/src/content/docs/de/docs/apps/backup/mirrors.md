---
title: 'Spiegel'
description: 'Eine einfache, aktuelle Kopie freigegebener Ordner und Home-Ordner auf einem Backup-Ziel halten, mit rsync über SSH, ohne Versionen, und was das für gelöschte und beschädigte Dateien heißt.'
status: ready
audience: admin
since: '1.4.0'
sidebar:
  order: 8
---

Ein **Spiegel** ist ein Box-Backup der Art **Spiegel** in der App **Backup**. Er hält eine einfache Kopie von Ordnern aus freigegebenen Ordnern und Home-Ordnern in einem Ordner auf einem [Backup-Ziel](/de/docs/apps/backup/targets/) und bringt sie nach Zeitplan mit [rsync](https://rsync.samba.org/) über SSH auf den neuesten Stand. Die Dateien auf dem Ziel sind gewöhnliche Dateien, die du dort direkt öffnen kannst, ohne die Box und ohne Schlüssel. Spiegel stehen unter **Box-Backups** neben den versionierten Backups, mit der Art **Spiegel** unter ihrem Namen, und ihre Läufe stehen unter [Aktivität](/de/docs/apps/backup/activity/) und in der [Übersicht](/de/docs/apps/backup/overview/).

:::caution[Ein Spiegel ist kein versioniertes Backup]
Ein Spiegel behält keine Versionen und ist nicht verschlüsselt. Eine Datei, die auf der Box geändert, beschädigt oder von Schadsoftware verschlüsselt wird, ändert sich beim nächsten Lauf auch auf dem Ziel, und mit **Auf dem Ziel löschen, was hier gelöscht wurde** ist eine versehentlich gelöschte Datei auch in der Kopie weg. Nimm einen Spiegel zusätzlich zu einem [versionierten Box-Backup](/de/docs/apps/backup/box-backups/), nicht stattdessen.
:::

## Was das Ziel braucht

Ein Spiegel braucht rsync auf dem Ziel und einen Benutzer, der es über SSH starten darf. Ein [Netzwerkordner](/de/docs/apps/backup/targets/#ein-netzwerkordner-smb) kann keinen Spiegel aufnehmen, deshalb bietet der Dialog ihn nicht an. Der SFTP-Ordner des Ziels allein reicht nicht: Lässt das Ziel die Box nur für SFTP herein oder hat es kein rsync, scheitert das Hinzufügen mit [`backup.target.rsync_missing`](/de/docs/reference/errors/#backup.target.rsync_missing).

- Ein Linux-Server mit installiertem rsync funktioniert mit dem Benutzer des Ziels.
- Nimm auf einer zweiten Pithyx-Box einen Benutzer mit dem Recht **Über SSH mit einer Shell anmelden** und schalte dort unter Einstellungen > **Dateidienste** die **SSH-Anmeldungen** ein. Ein Benutzer nur mit SFTP kann rsync nicht starten.
- Speicherdienste, die rsync über SSH anbieten, funktionieren ebenfalls; manche bieten es auf einem anderen Port als SFTP an, zum Beispiel 23. Trag diesen Port beim Ziel ein.

## Einen Spiegel hinzufügen

1. Wähle **Box-Backup hinzufügen** unter **Box-Backups**, beantworte **Wohin?**, **Was?** und **Wann?** wie bei einem [Box-Backup](/de/docs/apps/backup/box-backups/#ein-box-backup-hinzufügen) und öffne im letzten Schritt **Weitere Einstellungen**.
2. Prüf den Namen.
3. Unter **Zu sichernde Ordner** stehen deine Ordner schon; **Ordner darin** grenzt einen ein.
4. Wähle unter **Art** den **Spiegel**.
5. Wähle das Ziel. **Ordner auf dem Ziel** unter **Weitere Einstellungen** ist der Ordner unterhalb des Ordners des Ziels, der die Kopie enthält; er folgt dem Namen, bis du ihn änderst. Die Box legt ihn an, wenn er fehlt. Eine Kopie, die schon dort liegt, zum Beispiel von vor einer Neuinstallation, bringt der erste Lauf auf den neuesten Stand. Zwei Backups der Box können nicht denselben Ordner auf einem Ziel nutzen ([`backup.repository.exists`](/de/docs/reference/errors/#backup.repository.exists)).
6. Wähle, ob die Box **Auf dem Ziel löschen, was hier gelöscht wurde** soll. Aus, die Vorgabe, behält Dateien auf dem Ziel, die auf der Box weg sind.
7. Wähle, wann er **Spiegelt**, und unter **Weitere Einstellungen** die Upload-Grenze, die Zeit bis überfällig und die Ausnahmen (rsync-Muster, zum Beispiel `*.tmp` oder `cache/`).
8. Wähle **Erstellen**. Die Box legt den Ordner über SFTP an, schreibt und entfernt eine Testdatei und lässt rsync den Ordner auflisten; dann speichert sie den Spiegel. Ein Spiegel hat keinen Schlüssel.

**Bearbeiten** ändert alles außer der Art, dem Ziel und dem Ordner auf dem Ziel; für andere legst du einen neuen Spiegel an. Ein Spiegel hat keine aufzubewahrenden Versionen, keinen Wiederherstellungstest und keine Download-Grenze, und der Daemon lehnt sie ab ([`backup.job.invalid`](/de/docs/reference/errors/#backup.job.invalid)).

## Was ein Lauf macht

Ein Lauf nimmt zuerst einen ZFS-Snapshot jeder Quelle, wie ein Box-Backup, mit den Datasets darunter, damit die Kopie einen einzigen Moment zeigt. Dann schickt rsync die Ordner in den Ordner des Spiegels auf dem Ziel, jeden unter dem Namen seines freigegebenen Ordners oder Home-Ordners: Der Ordner `Photos/2026` des freigegebenen Ordners Media landet in `<Ordner>/Media/Photos/2026`, ein Home-Ordner in `<Ordner>/homes/<Benutzer>`. rsync schickt nur geänderte Dateien und davon nur die geänderten Teile und behält Änderungszeiten, symbolische Links und harte Links. Besitzer, Rechte und ACLs bleiben nicht erhalten: Die Dateien gehören dem Benutzer des Ziels, der sie immer lesen und ändern kann.

Die **Größe** eines Laufs ist die Größe der Kopie, die hinzugekommenen Daten sind, was rsync übertragen hat. Eine Datei, die die Box nicht lesen konnte oder die während des Laufs verschwand, macht den Lauf zu **Mit Warnungen gesichert** und steht in seinen Details. Ein Ziel, das voll ist oder das Schreiben verweigert, lässt den Lauf mit [`backup.target.not_writable`](/de/docs/reference/errors/#backup.target.not_writable) scheitern; ein Ziel, das nicht erreichbar ist oder den Schlüssel ablehnt, wie bei jedem Ziel.

## Die Kopie prüfen

Ein Lauf vergleicht Größe und Zeit, sieht also nicht, wenn eine Datei auf dem Ziel beschädigt wurde. **Die Kopie nach Zeitplan mit den Originalen vergleichen** unter **Weitere Einstellungen** (**Prüfung**) oder **Jetzt prüfen** auf der Seite des Spiegels vergleicht stattdessen jede Datei nach ihrem Inhalt. Das liest alle Dateien auf beiden Seiten, deshalb macht es ein neuer Spiegel einmal im Monat. Eine beschädigte Datei wird neu kopiert, und die Prüfung endet mit der Warnung [`backup.mirror.repaired`](/de/docs/reference/errors/#backup.mirror.repaired) und den Namen der Dateien. Passiert das öfter, geht vielleicht der Speicher des Ziels kaputt.

## Aus einem Spiegel wiederherstellen

Die Kopie besteht aus einfachen Dateien auf dem Ziel, also holst du sie mit jedem SFTP-Programm zurück, mit rsync oder über die Dateidienste des Ziels, zum Beispiel SMB auf einer zweiten Box. Ein Spiegel hat keinen Reiter **Versionen**, keinen **Schlüssel** und kein **Wiederherstellung testen** und erscheint nicht unter [Wiederherstellen](/de/docs/apps/backup/restore/) ([`backup.job.unsupported`](/de/docs/reference/errors/#backup.job.unsupported)).

## Einen Spiegel löschen

**Löschen** entfernt den Spiegel und seine Läufe von der Box. Die Kopie bleibt auf dem Ziel.
