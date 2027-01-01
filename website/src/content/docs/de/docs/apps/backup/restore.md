---
title: 'Aus einem Backup wiederherstellen'
description: 'Die Versionen eines Box-Backups oder Server-Backups durchsuchen, Dateien und Ordner daraus herunterladen und an ihren Ort oder in einen anderen Ordner wiederherstellen, mit Besitzer, Rechten und Zeiten.'
status: ready
audience: admin
since: '1.4.0'
sidebar:
  order: 6
---

**Wiederherstellen** in der App **Backup** öffnet die Versionen eines [Box-Backups](/de/docs/apps/backup/box-backups/) oder [Server-Backups](/de/docs/apps/backup/servers/), zeigt ihre Ordner und Dateien und holt Dateien und Ordner auf die Box zurück: an ihren Ort oder in einen anderen Ordner. Es steht in der Navigation der App unter **Überblick**; **Durchsuchen und wiederherstellen** an einer Version auf der Seite eines Backups öffnet dieselbe Seite bei dieser Version. Wiederherstellen ist für Administratoren.

![Die App Backup, Wiederherstellen: das Backup Documents und eine seiner Versionen, eine Zeitleiste der Versionen, der Ordner Documents/Taxes/2025 mit markierten neuen und geänderten Dateien und rechts die Versionen der gewählten Datei](../../../../../../assets/screenshots/backup-restore.de.webp)

_Wiederherstellen zeigt einen Ordner so, wie er in der gewählten Version war; die rechts gewählte Datei zeigt ihre Versionen, und die Leiste unten stellt wieder her, was angehakt ist._

## Eine Version wählen

Die Werkzeugleiste wählt das Backup und seine Version; **Ältere Version** und **Neuere Version** gehen durch die Versionen, und die Zeitleiste darunter zeigt jede Version zu ihrer Zeit, geschützte markiert. Es sind die Versionen, die die Box nach ihrem letzten Lauf gespeichert hat ([Versionen](/de/docs/apps/backup/box-backups/#versionen)).

Die Box liest eine Version, indem sie das Repository des Backups schreibgeschützt einhängt. Der erste Ordner eines Backups dauert einen Moment, weil restic den Index des Repositorys vom Ziel liest; danach öffnet jeder Ordner aus dem Einhängepunkt. Das Einhängen endet zehn Minuten nach dem letzten Lesen und vor einem Lauf, einer Prüfung oder einer Änderung des Schutzes dieses Backups; die Seite hängt es dann von selbst wieder ein. Eine Version, die neuer ist als das Einhängen, hängt es ebenfalls neu ein.

## Durchsuchen

Oben zeigt eine Version die Ordner, die sie enthält, benannt nach dem freigegebenen Ordner oder Home und dem Pfad darunter, so wie sie jetzt heißen. Doppelklick oder Enter öffnet einen Ordner; **Einen Ordner nach oben** und der Pfad gehen zurück. Einträge, die gegenüber der Version davor neu sind, tragen **neu**, geänderte (nach Größe oder Zeit) **geändert**; die älteste Version hat keine Markierungen.

Ein gewählter Eintrag erscheint rechts: sein Besitzer, seine Rechte und seine Zeit in der gezeigten Version und seine Versionen: die auf der Box jetzt und jede Version des Backups, mit Größe und Zeit, oder **nicht vorhanden**. Ein Klick auf eine Version öffnet sie. **Diese Version herunterladen** lädt eine Datei herunter, einen Ordner als Zip seiner Dateien und Ordner (symbolische Links und Geräte bleiben weg). **Neben der aktuellen ablegen** stellt ihn mit **Beide behalten** an seinem Ort wieder her.

Ein Bild, ein PDF oder eine Textdatei zeigt auch eine Vorschau, gelesen aus der Version. Ein Text zeigt sein erstes Megabyte; ein Bild oder PDF über 20 MB hat keine Vorschau, weil das Ziel langsam sein kann, andere Dateiarten ebenso wenig. Webseiten erscheinen als Quelltext und werden nie ausgeführt.

## Alle Versionen durchsuchen

**Alle Versionen durchsuchen** in der Werkzeugleiste findet Dateien und Ordner eines Box-Backups nach Namen, in jeder Version zugleich: wo eine Datei lag, in wie vielen Versionen es sie gibt und seit wann sie weg ist. Jedes Wort muss im Namen vorkommen, Groß- und Kleinschreibung zählt nicht. Ein Doppelklick öffnet den Ordner in der neuesten Version, die die Datei hat, und wählt sie aus, bereit zum Wiederherstellen.

Nach jedem Lauf trägt die Box die Namen der neuen Version in einen Index neben dem Cache des Backups auf dem Pool ein, deshalb braucht eine Suche keine Verbindung zum Ziel. Ein Backup aus der Zeit vor dieser Funktion wird beim nächsten Lauf einmal eingelesen; bis dahin sagt die Seite, dass Dateien fehlen können. Der Index enthält nur Namen, verschwindet mit dem Backup und ist in keinem Support-Bundle. Server-Backups haben keine Suche; ihr neuester Stand liegt in Dateien und dessen Suche.

## Wiederherstellen

Hake Dateien und Ordner an (die Auswahl bleibt beim Wechsel der Version für Einträge, die es in der neuen gibt) und wähle **Wiederherstellen…** in der Leiste unten:

- **Wohin**: **An den ursprünglichen Ort** legt jeden Eintrag zurück in seinen Ordner, und fehlende Ordner darüber werden wieder angelegt. **In einen anderen Ordner** legt jeden Eintrag unter seinem Namen in einen Ordner eines freigegebenen Ordners oder Homes, den du wählst.
- **Wenn eine Datei schon da ist**: **Beide behalten** legt die wiederhergestellte Datei daneben als `<name> (version yyyy-MM-dd HH.mm UTC)<endung>`, so wie [vorherige Versionen](/de/docs/apps/files/#frühere-versionen) in Dateien wiederhergestellt werden, und lässt eine Datei mit derselben Größe und Zeit wie die vorhandene aus, weil sich nichts geändert hat, ebenso einen symbolischen Link mit demselben Ziel; **Ersetzen** setzt die wiederhergestellte Datei an ihre Stelle; **Lassen** behält die vorhandene Datei und lässt die wiederhergestellte weg. Ein Ordner, der schon da ist, wird mit dem wiederhergestellten zusammengeführt, und ein Ordner ersetzt nie eine Datei oder umgekehrt: Beide bleiben.

Eine Datei, deren Daten im Backup beschädigt sind, nimmt nie den Platz einer heilen ein: Was davon lesbar war, liegt als `<name> (damaged) (version ...)<endung>` neben den anderen, egal was du oben gewählt hast, und die Wiederherstellung endet mit [`backup.restore.failed`](/de/docs/reference/errors/#backup.restore.failed) und den Namen der Dateien. Eine Datei, deren Daten auf dem Ziel ganz fehlen, bleibt weg und wird genauso genannt. Der Rest wird wiederhergestellt. [Repariere](/de/docs/apps/backup/box-backups/#schäden-und-reparatur) das Backup oder nimm die Datei aus einer älteren Version.

Dateien kommen mit Besitzer, Gruppe, Rechten, ACLs und Zeiten zurück. Was diese Box selbst gesichert hat und du **An den ursprünglichen Ort** wiederherstellst, ist genau wie vorher, auch eine Datei mit den Rechten eines anderen Ordners der Box, etwa weil sie über SSH dorthin verschoben wurde. Kommen Dateien in einen anderen freigegebenen Ordner oder ein anderes Home als das, aus dem sie stammen, stammen sie von einer anderen Box oder haben sie nur die Rechte eines freigegebenen Ordners, den es nicht mehr gibt, bekommen sie stattdessen den Besitzer und die Rechte des Ordners, in den sie kommen, damit dessen Benutzer sie öffnen können. Ein Backup, das du mit seinem Schlüssel geöffnet hast, zählt für die Box als das einer anderen, bis sie darin selbst neue Versionen anlegt. Eine Datei mit mehreren Namen (Hardlinks) bleibt eine Datei, wenn alle ihre Namen zusammen wiederhergestellt werden; sind es nur einige, werden sie zu einer eigenen Datei, denn eine Wiederherstellung fasst nichts an, was du nicht ausgewählt hast. Eine Wiederherstellung ist eine Aufgabe der Box: Ihr Fortschritt steht in der Aufgabenliste und auf der Seite, und am Ende sagt die Seite, wie viele Einträge sie wiederhergestellt, ersetzt, daneben gelegt und ausgelassen hat. Eine Wiederherstellung wartet, solange ein Lauf oder eine Prüfung desselben Backups läuft ([`backup.job.busy`](/de/docs/reference/errors/#backup.job.busy)).

Die Box stellt in einen versteckten Ordner `.pithyx-restore-<nummer>` in dem Ordner wieder her, in den die Einträge kommen (an ihren Ort: im freigegebenen Ordner), und verschiebt die Einträge von dort, darum braucht eine Wiederherstellung dort Platz für das, was sie zurückholt. Ein freigegebener Ordner oder Home-Ordner, der in Pithyx gelöscht wurde, kann die Einträge nicht an ihren Ort zurücknehmen ([`backup.restore.failed`](/de/docs/reference/errors/#backup.restore.failed) mit dem Grund place); stelle sie stattdessen in einen anderen Ordner wieder her.

Jede Wiederherstellung und jeder Download steht im Log Center in der Quelle **audit**, ebenso jede Datei, deren Vorschau du ansiehst, einmal, solange du sie dir ansiehst.

## Apps

Oben zeigt eine Version auch die [Apps](/de/docs/apps/backup/box-backups/#apps), die sie enthält. Hake eine App an und stell sie **An den ursprünglichen Ort** wieder her, dann hat sie wieder den Stand dieser Version: ihre Dateien, ihre Datenbanken und was sie sich für jeden Benutzer merkt. Was sie seitdem gespeichert hat, wird ersetzt, denn die Dateien einer App gehören zusammen; die Frage nach schon vorhandenen Dateien kommt deshalb nicht.

Die App hält für die Wiederherstellung an und startet danach mit den wiederhergestellten Daten. Startet sie damit nicht, oder ist eine ihrer Dateien im Backup beschädigt, behält sie ihre Daten von vorher oder bekommt sie zurück, und die Wiederherstellung endet mit [`backup.restore.failed`](/de/docs/reference/errors/#backup.restore.failed) und dem Grund. Auch nach einem Stromausfall mittendrin hat die App ihre Daten von vorher.

Eine einzelne Datei oder ein Ordner einer App kann nicht in die App zurück ([`backup.app.partial`](/de/docs/reference/errors/#backup.app.partial)); stell sie **in einen anderen Ordner** wieder her, um sie anzusehen oder etwas herauszuholen.

Die App muss installiert sein, denn das Backup enthält ihre Daten und nicht das Programm ([`backup.app.not_installed`](/de/docs/reference/errors/#backup.app.not_installed)). Auf einer neuen Box installierst du sie zuerst im Store und stellst sie dann wieder her. Nimm die Version, mit der das Backup entstand, oder eine neuere: Eine ältere App versteht neuere Daten vielleicht nicht. Benutzer werden an ihrem Namen erkannt; was sich eine App für jemanden merkt, kommt also zurück, wenn es diesen Benutzer gibt.

## Server-Backups

Die Versionen eines Server-Backups sind ZFS-Snapshots auf dieser Box, deshalb öffnen sie sofort und ohne Verbindung. Oben zeigt eine Version den Ordner des Backups mit den Pfaden des Servers, und Besitzer erscheinen als die Nummern des Servers.

Der Dialog bietet drei Orte an:

- **Zurück auf den Server** legt jeden Eintrag an seinen alten Platz. Gib einen Benutzer ein, der dort schreiben darf, und das Passwort; die Box nutzt es nur für diese Wiederherstellung und speichert es nicht, denn ihr eigener Schlüssel kann auf dem Server nur lesen. Eine ersetzte Datei bleibt neben der wiederhergestellten, mit `.before-restore-<Zeit>` hinter dem Namen, Ordner werden zusammengeführt, und gelöscht wird nichts. Eine Datei, die der Benutzer nicht schreiben darf, bleibt, wie sie ist, und die Seite sagt, wie viele es waren ([`backup.restore.failed`](/de/docs/reference/errors/#backup.restore.failed)). Systemdateien wie die in `/etc` brauchen `root`, den viele Server nicht mit Passwort hereinlassen; stell sie in einem anderen Ordner wieder her und kopiere sie selbst dorthin.
- **In den Ordner des Backups auf dieser Box** legt die Einträge dorthin zurück, wo das Backup sie aufbewahrt. Der nächste Lauf holt dann bei einer Datei, die sich unterscheidet, wieder die Fassung des Servers und entfernt Dateien, die der Server nicht hat, falls das Backup entfernt, was der Server entfernt hat.
- **In einen anderen Ordner** behält wiederhergestellte Dateien dauerhaft auf dieser Box. Dort bleiben setuid- und setgid-Bits und Datei-Capabilities weg, die ein Server gesetzt hat, damit nichts vom Server auf der Box mit mehr Rechten läuft.

## Backups einer anderen Box

**Vorhandenes Backup öffnen** öffnet ein Box-Backup, das schon auf einem Ziel liegt: von einer Box, die kaputtging, von dieser vor einer Neuinstallation oder von deiner anderen Box.

1. **Wo?** Wähle ein Ziel, das die Box schon hat, oder richte den Ort mit Benutzer und Passwort ein, wie bei einem [neuen Box-Backup](/de/docs/apps/backup/box-backups/).
2. **Welches Backup?** Die Box durchsucht den Ordner des Ziels, zwei Ordner tief, und listet die Backups auf, die sie findet, mit der Zahl ihrer Versionen. Wähle eins und gib seinen Schlüssel ein, den die alte Box beim Anlegen des Backups gezeigt hat.

Die Seite zeigt dann seine Versionen, und du stellst wie gewohnt wieder her. Ordner, die diese Box nicht kennt, erscheinen mit ihrem Pfad auf der alten Box, etwa `tank/photos`, und können nur **in einen anderen Ordner**; liegt wieder ein freigegebener Ordner am selben Pfad, geht auch **An den ursprünglichen Ort**. Das Öffnen ändert nichts an den Versionen des Backups, und es läuft nie von selbst: Unter **Box-Backups** steht dabei **Zum Wiederherstellen geöffnet**. Willst du darin weitersichern, zum Beispiel auf der neu installierten Box, füge unter **Bearbeiten** Ordner hinzu und schalte es ein.

### Mit dem Konfigurations-Backup

Hast du auch ein [Konfigurations-Backup](/de/docs/admin/backup/) der alten Box, brauchst du keinen Schlüssel:

1. Installiere Pithyx und lege einen Pool **mit demselben Namen** wie vorher an.
2. Stelle das Konfigurations-Backup wieder her. Benutzer, Rechte, freigegebene Ordner und die Backups der Box mit ihren Schlüsseln sind wieder da, aber bei den Ordnern steht, dass ihr Pool nicht verbunden ist, weil der neue Pool sie nicht hat.
3. Öffne unter **Wiederherstellen** die neueste Version, hake alle Ordner an und stelle sie **An den ursprünglichen Ort** wieder her. Die Box legt die fehlenden Ordner mit ihren Rechten auf dem neuen Pool wieder an und füllt sie.
4. Bei den Apps steht im Store **Dateien fehlen**. Öffne jede und wähle **Neu installieren** (oder **Aus Datei aktualisieren** bei einer App aus einer Datei); ihre Rechte und zugeordneten Ordner behält sie. Danach stellst du die Apps genauso **An den ursprünglichen Ort** wieder her.

Bis ein Ordner wiederhergestellt ist, schlagen die Läufe seines Backups mit [`backup.source.unavailable`](/de/docs/reference/errors/#backup.source.unavailable) fehl, und seine alten Versionen bleiben. Heißt der Pool anders, stelle stattdessen in einen neuen freigegebenen Ordner wieder her (sonst kommt [`fs.share.unavailable`](/de/docs/reference/errors/#fs.share.unavailable)).

Spiegel bestehen aus gewöhnlichen Dateien und müssen nicht geöffnet werden: Lies sie direkt auf dem Ziel.

## Ohne die Box

Jedes Repository ist ein gewöhnliches restic-Repository. Ist die Box weg, öffnet restic es mit seinem Schlüssel von jedem Rechner aus, der das Ziel über SFTP mit einem eigenen SSH-Schlüssel erreicht, zum Beispiel `restic -r sftp:<benutzer>@<server>:<ordner>/<repository> restore latest --target <ordner>`. Nutzt der Server einen anderen SSH-Port, etwa 23 bei manchem gemieteten Speicher, schreib stattdessen `sftp://<benutzer>@<server>:23/<ordner>/<repository>`. Einen Netzwerkordner verbindest du auf dem Rechner und gibst restic den Pfad, zum Beispiel `restic -r <laufwerk oder mount>/<ordner>/<repository> restore latest --target <ordner>`. Den Schlüssel gibt es unter **Schlüssel** auf der Seite des Backups.
