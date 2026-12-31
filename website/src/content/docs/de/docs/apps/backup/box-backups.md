---
title: 'Box-Backups'
description: 'Freigegebene Ordner, Home-Ordner und die Daten von Apps dieser Box nach Zeitplan auf ein Backup-Ziel sichern, mit Versionen, Aufbewahrung und Prüfung, mit restic über SFTP oder in einen Netzwerkordner.'
status: ready
audience: admin
since: '1.4.0'
sidebar:
  order: 5
---

Ein **Box-Backup** in der App **Backup** sichert Ordner aus freigegebenen Ordnern und Home-Ordnern und die Daten von [Apps](#apps) dieser Box nach Zeitplan auf ein [Backup-Ziel](/de/docs/apps/backup/targets/). Jeder Lauf nimmt zuerst einen ZFS-Snapshot, damit ein Backup einen einzigen Moment zeigt, auch wenn weitergearbeitet wird, und speichert mit [restic](https://restic.net/) über SFTP oder in einem Netzwerkordner (SMB) eine neue Version in das eigene Repository des Backups auf dem Ziel. Ältere Versionen dünnt die Aufbewahrung aus, und eine Prüfung liest das Repository nach einem eigenen Zeitplan zurück. Box-Backups sind für Administratoren; die Box meldet ihnen fehlgeschlagene, unvollständige und überfällige Backups.

Die App öffnet mit ihrer [Übersicht](/de/docs/apps/backup/overview/). Ihre Navigation ordnet Backups nach ihrer Richtung: **Von der Box weg** enthält die Box-Backups und ihre Ziele, und jedes Box-Backup trägt die Markierung **Von der Box**. Ein [Spiegel](/de/docs/apps/backup/mirrors/) hält statt Versionen eine einfache Kopie auf dem Ziel. Backups von Linux-Servern auf diese Box stehen unter **Auf die Box**: [Server-Backups](/de/docs/apps/backup/servers/). Was gerade läuft und jeder bisherige Lauf stehen unter [Aktivität](/de/docs/apps/backup/activity/).

![Die App Backup, Box-Backups: eine Tabelle mit drei Backups mit ihrem Weg, letztem und nächstem Lauf, Größe und den letzten 14 Tagen, eines ausgewählt mit seinen Details und letzten Läufen](../../../../../../assets/screenshots/backup-jobs.de.webp)

_Box-Backups listet jedes Backup mit seinem Ziel, dem letzten und nächsten Lauf, der Größe seiner letzten Version und einem Balken pro Tag; das ausgewählte zeigt rechts seine Details._

## Die Liste

**Box-Backups** ist eine Tabelle mit einer Zeile pro Backup:

- **Name**, darunter die Art: **Versioniert** oder **Spiegel** für einen [Spiegel](/de/docs/apps/backup/mirrors/).
- **Von → Nach**: die Ordner und Apps, oder die ersten davon, und das Ziel.
- **Letzter Lauf**: sein Zustand (**Gesichert**, **Mit Warnungen gesichert**, **Fehlgeschlagen**, **Überfällig**, **Sichert** und weitere) und wann er begann.
- **Nächster Lauf**, darunter der Zeitplan, oder **Läuft nur von Hand**.
- **Größe**: die Größe der letzten Version.
- **Letzte 14 Tage**: ein Balken pro Tag, grün für ein Backup ohne Probleme, orange für Warnungen, rot für einen Fehlschlag und grau für einen Tag ohne Backup. Ein Screenreader liest stattdessen die Anzahlen vor.

Eine ausgewählte Zeile öffnet rechts ihre Details: den Fortschritt eines laufenden Backups, den Fehler eines fehlgeschlagenen Laufs oder einer Prüfung, den Zeitplan, den nächsten Lauf, das letzte erfolgreiche Backup, die Integritätsprüfung, das Repository, die Ordner und Apps und **Letzte Läufe**. Die Werkzeugleiste wirkt auf das ausgewählte Backup: **Öffnen**, **Jetzt sichern** (oder **Abbrechen**, während es läuft), **Wiederherstellen**, **Bearbeiten** und **Löschen**. **Wiederherstellen** öffnet die neueste Version auf der Seite [Wiederherstellen](/de/docs/apps/backup/restore/). **Öffnen**, ein Doppelklick oder Enter auf einer Zeile öffnet die eigene Seite des Backups.

## Die Seite eines Backups

Die Seite eines Backups zeigt im Titel seinen Namen, die Markierung **Von der Box** und seinen Zustand, darunter den Weg zurück zu **Box-Backups** und seinen Weg von den Ordnern zum Ziel. Die Werkzeugleiste hat **Jetzt sichern** (oder **Abbrechen**), **Jetzt prüfen**, **Wiederherstellung testen**, **Wiederherstellen**, **Bearbeiten**, **Löschen** und **Schlüssel**, und die Seite hat diese Reiter:

- **Übersicht**: den Fortschritt eines laufenden Backups, den Fehler eines fehlgeschlagenen Laufs oder einer Prüfung, Zeitplan, nächsten Lauf, letztes Backup, Integritätsprüfung, Repository, Ordner und Apps und die letzten Läufe.
- **Versionen**: jede Version im Repository (siehe unten).
- **Zeitplan und Aufbewahrung**: wann es sichert, den nächsten Lauf, die Versionen, die es behält, die Integritätsprüfung und wann es als überfällig gilt.
- **Ordner und Apps**: die Ordner und Apps, die es sichert, und seine Ausschlüsse.
- **Einstellungen**: Ziel, Repository, ob es nach Zeitplan läuft, und die Grenzen der Bandbreite.
- **Läufe**: seine Läufe und Prüfungen.

**Bearbeiten** auf den Reitern öffnet denselben Dialog wie in der Liste.

![Die Seite des Backups Documents auf dem Reiter Versionen: ein Diagramm der Größe und der hinzugefügten Daten je Version, die Versionen mit dem Grund, warum sie bleiben, und die neueste ausgewählt mit ihren Änderungen](../../../../../../assets/screenshots/backup-job-versions.de.webp)

_Der Reiter Versionen: was jede Version hinzugefügt hat und wie groß sie ist, warum die Aufbewahrung sie behält, und was sich in der neuesten geändert hat._

### Versionen

**Versionen** listet jede Version im Repository des Backups, die neueste zuerst, mit Zeit, Dateien, Größe, den Daten, die sie dem Repository hinzugefügt hat, und **Behalten als**: warum die Aufbewahrung sie behält (**Neueste**, **Stündlich**, **Täglich**, **Wöchentlich**, **Monatlich**, **Jährlich**), **Geschützt** und **Wiederherstellung getestet**, sobald ein [Wiederherstellungstest](#wiederherstellungstest) die ganze Version zurückgeholt hat. Das Diagramm darüber zeigt die hinzugefügten Daten jeder Version als Balken und ihre Größe als Linie. Eine ausgewählte Version zeigt rechts ihre Zahlen; die neueste auch, wie viele Dateien gegenüber der Version davor neu, geändert und gelöscht sind, mit bis zu 100 von ihnen.

Die Box speichert die Versionen nach jedem Lauf und nach jeder Änderung einer Version, die Liste zeigt das Repository also so, wie die Box es zuletzt gesehen hat, und das Lesen fragt nie beim Ziel nach. Eine außerhalb der Box gelöschte Version verschwindet nach dem nächsten Lauf.

**Vor Löschen schützen** behält eine Version, egal was die Aufbewahrung sagt, zum Beispiel den Stand vor einem großen Aufräumen; **Schutz aufheben** gibt sie der Aufbewahrung zurück. Der Schutz setzt restics Markierung `pithyx-protected` an die Version, die jede spätere Aufbewahrung behält (`--keep-tag`). Er wird abgelehnt, während ein Lauf oder eine Prüfung läuft ([`backup.job.busy`](/de/docs/reference/errors/#backup.job.busy)), und eine Version, die die Aufbewahrung inzwischen entfernt hat, antwortet mit [`backup.version.not_found`](/de/docs/reference/errors/#backup.version.not_found). Beides steht im Log Center in der Quelle **audit**.

**Durchsuchen und wiederherstellen** an einer Version öffnet sie unter [Wiederherstellen](/de/docs/apps/backup/restore/).

## Ein Box-Backup hinzufügen

**Box-Backup hinzufügen** unter **Box-Backups**, oder **Backup hinzufügen** in der Übersicht mit **Ordner und Apps dieser Box sichern**, stellt bis zu vier Fragen:

![Der Assistent für ein neues Box-Backup, erste Frage: ein vorhandenes Ziel, ein Netzwerkordner, gemieteter Speicher, eine zweite Pithyx-Box oder ein eigener Server, mit Adresse, Benutzer und Passwort](../../../../../../assets/screenshots/backup-guide.de.webp)

1. **Wohin?** Wähle ein Ziel, das die Box schon hat, oder einen neuen Ort: einen [Netzwerkordner](/de/docs/apps/backup/targets/#ein-netzwerkordner-smb) auf einem anderen NAS oder PC, gemieteten Speicher, eine zweite Pithyx-Box oder einen eigenen Server. Für einen neuen Ort gibst du Adresse, Benutzer und das Passwort dort ein und wählst **Verbinden**. Ein Netzwerkordner ist damit fertig. Bei einem Server zeigt die Box seinen Fingerabdruck; bestätige ihn mit **Das ist mein Server**. Dann meldet sich die Box einmal an, richtet ihren eigenen Zugang ein und testet ihn ([Ziele](/de/docs/apps/backup/targets/)). Das Passwort eines Netzwerkordners behält die Box, weil sie es für jeden Lauf braucht; das Passwort eines Servers speichert sie nicht.
2. **Was?** Hake freigegebene Ordner und Home-Ordner an. Bei jedem steht, wie viel seine Dateien belegen.
3. **Apps?** Hake die [Apps](#apps) an, deren Daten mitkommen. Die Frage kommt nur, wenn Apps installiert sind.
4. **Wann?** Jede Nacht, jede Woche, jede Stunde oder **Andere Zeit**: zu einer Uhrzeit am Tag, in der Woche oder im Monat, oder ein Cron-Ausdruck mit fünf Feldern (Minute, Stunde, Tag des Monats, Monat, Wochentag), in der Zeitzone der Box. Ändere den Namen, wenn du magst, sieh dir die Zusammenfassung an und wähle **Backup erstellen und starten**.

Die Box legt an dem Ort ein verschlüsseltes Repository an, startet das erste Backup und zeigt den Schlüssel des Repositorys (siehe unten). Bei gemietetem Speicher versucht die Box zuerst Port 23 und dann 22. Für jeden anderen Port füge zuerst das [Ziel](/de/docs/apps/backup/targets/) hinzu und wähle es hier aus.

**Weitere Einstellungen** im letzten Schritt öffnet den vollen Dialog mit deinen Antworten, für alles andere: einen Ordner in einem freigegebenen Ordner, einen [Spiegel](/de/docs/apps/backup/mirrors/) statt Versionen, die **Aufzubewahrenden Versionen** und die Einstellungen weiter unten.

Ein neues Box-Backup sichert jeden Tag um 02:00, behält 7 tägliche, 4 wöchentliche und 12 monatliche Versionen, prüft das Repository jeden Sonntag um 05:00, wobei es 5 Prozent der Daten liest, und testet am Ersten jedes Monats um 06:00 mit bis zu 50 GB, [ob es sich wiederherstellen lässt](#wiederherstellungstest).

Sichern lassen sich nur Ordner auf einem Pool, denn jeder Lauf beginnt mit einem Snapshot ([`backup.source.unsupported`](/de/docs/reference/errors/#backup.source.unsupported)). Ein Ordner, dessen Pool fehlt oder gesperrt ist, lässt den Lauf mit [`backup.source.unavailable`](/de/docs/reference/errors/#backup.source.unavailable) fehlschlagen. Das gilt auch für einen gelöschten freigegebenen Ordner; ein neuer mit demselben Namen tritt nicht an seine Stelle, wähle ihn also unter **Ordner** neu aus.

Ziel und Repository eines Box-Backups bleiben, wie sie sind; für ein anderes Ziel oder Repository fügst du ein neues Box-Backup hinzu. Alles andere lässt sich mit **Bearbeiten** ändern.

## Apps

Ein Box-Backup mit Versionen kann die Daten installierter Apps enthalten, neben Ordnern oder allein. Pro App sichert es:

- die Dateien und Datenbanken der App (ihren Ordner in [Apps](/de/docs/admin/shared-folders/#der-ordner-apps)),
- was sich die App für jeden Benutzer merkt, zum Beispiel Einstellungen.

Das Programm selbst wird nicht gesichert, denn der Store installiert es wieder, und auch nicht, was der Entwickler der App als neu erzeugbar markiert hat, etwa Vorschaubilder. Ordner aus freigegebenen Ordnern, die eine App benutzt, gehören zu diesen freigegebenen Ordnern: Hake sie unter **Was?** an.

Ein Lauf sichert einen einzigen Moment der App, während sie weiterläuft. Eine App, deren Entwickler das so will, hält für den Snapshot ein paar Sekunden an und startet dann wieder. Ein Lauf wartet bis zu 30 Minuten, bis eine Installation, ein Update oder eine Wiederherstellung der App fertig ist.

**Ausnahmen** gelten für die Ordner, nie für die Apps, ein Muster wie `*.db` kann den Daten einer App also nicht schaden. Eine App, die du mit ihren Daten deinstallierst, fehlt ab dann in den Läufen; ihre älteren Versionen bleiben. [Spiegel](/de/docs/apps/backup/mirrors/) enthalten keine Apps, weil auf eine einfache Kopie einer laufenden Datenbank kein Verlass ist.

[Eine App wiederherstellen](/de/docs/apps/backup/restore/#apps) bringt ihren ganzen Stand zurück.

## Der Schlüssel des Repositorys

:::caution[Bewahre den Schlüssel außerhalb der Box auf]
Jedes Repository ist mit einem zufälligen Schlüssel verschlüsselt. Die Box zeigt ihn einmal, direkt nach **Erstellen**: Kopiere ihn oder lade ihn als Textdatei herunter und bewahre ihn an einem anderen Ort als dieser Box auf. Ohne den Schlüssel kann niemand die Backups lesen, auch nicht nach einer Neuinstallation. Der Dialog schließt sich erst, wenn du **Ich habe den Schlüssel außerhalb der Box aufbewahrt** ankreuzt.
:::

**Schlüssel** auf der Seite des Backups zeigt den Schlüssel noch einmal, zum Beispiel wenn die Kopie verloren ging. Er fragt nach deinem Passwort und, mit eingeschalteter Zwei-Faktor-Anmeldung, nach einem Code aus deiner Authenticator-App; falsche Antworten zählen wie fehlgeschlagene Anmeldungen. Jedes Anzeigen steht im Log Center in der Quelle **audit**, ohne den Schlüssel.

Die Box behält den Schlüssel selbst, um das Backup auszuführen, und er kommt in den Teil **App Backup** des [Konfigurations-Backups](/de/docs/admin/backup/), nie in ein [Support-Paket](/de/docs/apps/log-center/).

Um aus einem Repository wiederherzustellen, das es schon gibt, zum Beispiel nach einer Neuinstallation, nimm [**Vorhandenes Backup öffnen**](/de/docs/apps/backup/restore/#backups-einer-anderen-box) unter **Wiederherstellen**. Um eins zu verbinden und gleich darin weiterzusichern, öffne im Assistenten **Weitere Einstellungen**, kreuze **Vorhandenes Repository verwenden** an und füge seinen Schlüssel ein. Die Box prüft dann, dass in diesem Ordner ein Repository liegt ([`backup.repository.not_found`](/de/docs/reference/errors/#backup.repository.not_found)) und dass der Schlüssel es öffnet ([`backup.repository.wrong_key`](/de/docs/reference/errors/#backup.repository.wrong_key)). Ein neues Box-Backup lehnt einen Ordner ab, in dem schon ein Repository liegt ([`backup.repository.exists`](/de/docs/reference/errors/#backup.repository.exists)).

## Was ein Lauf sichert

Ein Lauf nimmt einen ZFS-Snapshot von jedem Dataset, auf dem die Ordner liegen, und lässt restic den Snapshot an Stelle des laufenden Ordners lesen. Das Repository speichert die Ordner und Apps unter ihren Pfaden auf der Box, mit Eigentümern, Rechten, ACLs und Änderungszeiten. Datasets unterhalb der Ordner, etwa der Ordner eines [Server-Backups](/de/docs/apps/backup/servers/) in einem freigegebenen Ordner, werden mitgesichert; ist eins davon nicht eingehängt, obwohl es das sein sollte, zum Beispiel weil es gesperrt ist, schlägt der Lauf fehl, statt einen leeren Ordner zu sichern ([`backup.source.unavailable`](/de/docs/reference/errors/#backup.source.unavailable)). Die Snapshots gibt es nur, solange der Lauf dauert; danach werden sie gelöscht. Jeder Lauf sichert als neue Version in das Repository des Backups; restic speichert nur, was sich seit der letzten geändert hat.

Läufe und Prüfungen sind Aufgaben der Box: Sie zeigen ihren Fortschritt in den Details des Backups, unter [Aktivität](/de/docs/apps/backup/activity/) und in der Aufgabenliste der Box, laufen pro Backup einzeln und lassen sich mit **Abbrechen** abbrechen. **Jetzt sichern** und **Jetzt prüfen** starten sofort einen.

## Wenn ein Lauf ausfällt oder fehlschlägt

- **Die Box war aus**, als das Backup dran war: Das verpasste Backup, die Prüfung oder der Wiederherstellungstest läuft etwa zehn Minuten nach dem Start, damit verschlüsselte Pools und das Netzwerk bis dahin bereit sind. Egal wie viele Zeiten verpasst wurden, es läuft einmal.
- **Das Ziel hat nicht geantwortet**, die Verbindung ist abgerissen, ein anderes Programm hatte das Repository gesperrt oder der Pool mit den Ordnern war nicht da: Die Box versucht das geplante Backup nach 15 Minuten noch einmal, dann nach 30 Minuten, 1 Stunde, 2 Stunden und danach alle 4 Stunden, bis es klappt oder die nächste geplante Zeit kommt. Das gilt auch für einen Lauf, den ein Neustart der Box abgebrochen hat. Das Backup zeigt den nächsten Versuch als nächsten Lauf, und du erfährst von dem Fehler einmal pro geplanter Zeit, nicht bei jedem Versuch.
- **Alles andere**, zum Beispiel ein abgelehntes Passwort, ein geänderter Host-Schlüssel oder ein volles Ziel, braucht dich. Die Box meldet es und wartet auf die nächste geplante Zeit. Auch ein Lauf, den du mit **Jetzt sichern** gestartet hast, wird nicht noch einmal versucht.

[Server-Backups](/de/docs/apps/backup/servers/) und [Spiegel](/de/docs/apps/backup/mirrors/) verhalten sich genauso.

Der Zustand eines Laufs:

- **Erfolgreich**: Jede Datei wurde gesichert.
- **Warnungen**: Eine neue Version wurde gesichert, aber einige Dateien ließen sich nicht lesen (restic-Exit-Code 3), das Entfernen alter Versionen schlug fehl, oder das Backup ist [auf dem Ziel beschädigt](#schäden-und-reparatur). Die Details des Laufs unter [Aktivität](/de/docs/apps/backup/activity/#nicht-gesicherte-dateien) nennen die Dateien.
- **Fehlgeschlagen**: Es wurde keine neue Version gesichert. Die Details nennen den Grund, zum Beispiel [`backup.target.unreachable`](/de/docs/reference/errors/#backup.target.unreachable), [`backup.repository.locked`](/de/docs/reference/errors/#backup.repository.locked) oder [`backup.run.failed`](/de/docs/reference/errors/#backup.run.failed). Eine Sperre, die ein unterbrochener Lauf im Repository hinterlassen hat, entfernt die Box selbst; `backup.repository.locked` heißt, dass ein anderes Programm das Repository gerade benutzt.
- **Abgebrochen**: Ein Administrator hat ihn abgebrochen.
- **Unterbrochen**: Die Box wurde während des Laufs neu gestartet.

**Letzte Läufe** in den Details listet die letzten Läufe und Prüfungen mit Zustand, Art und Dauer; [Aktivität](/de/docs/apps/backup/activity/) hat jeden Lauf mit seinen Zahlen.

## Aufzubewahrende Versionen

Nach jedem erfolgreichen Backup wendet die Box die Aufbewahrung an: Sie behält die neuesten Versionen, dann je eine Version pro Stunde, Tag, Woche, Monat und Jahr, so viele, wie du jeweils einträgst, und entfernt die anderen aus dem Repository, um ihren Platz freizugeben (`restic forget --prune`). Alle Werte auf 0 behalten jede Version. Eine geschützte Version bleibt immer (siehe [Versionen](#versionen)). In einem Repository, das es schon gab, zählen nur die Versionen, die diese App angelegt hat; Versionen eines anderen Computers oder Programms bleiben, bis du sie dort entfernst.

## Wiederherstellungstest

Ein Backup ist nur etwas wert, wenn es sich wiederherstellen lässt. **Wiederherstellung testen** auf der Seite eines Backups beweist es, und neue Backups tun das auch nach Zeitplan: Die Box lädt die neueste Version vom Ziel herunter, stellt sie in einem privaten Ordner auf dem Pool wieder her, vergleicht sie Byte für Byte mit den Originalen und löscht sie wieder. Sie beginnt nur mit dem Schlüssel und dem Ziel, wie du es nach dem Verlust der Box tätest, und verlässt sich nie auf das, was die Box vom Backup noch weiß.

Danach sagt die Seite des Backups, wie viele Dateien zurückkamen und wie viele davon gleich wie die Originale waren; die anderen haben sich auf der Box seit dem Backup geändert und werden deshalb nur wiederhergestellt. Kam die ganze Version zurück, trägt sie unter **Versionen** das Zeichen **Wiederherstellung getestet**. Kommt eine Datei nicht so zurück, wie sie war, schlägt der Test mit [`backup.test.failed`](/de/docs/reference/errors/#backup.test.failed) fehl, nennt die Dateien unter **Läufe** und in der [Aktivität](/de/docs/apps/backup/activity/), und die Administratoren bekommen das Ereignis **Wiederherstellungstest fehlgeschlagen**.

- **Höchstens pro Test, in GB** begrenzt, was ein Test herunterlädt. Der nächste macht weiter, wo er aufgehört hat, ein großes Backup wird also Stück für Stück getestet. Eine einzelne Datei über der Grenze wird ausgelassen, und das Ergebnis sagt es; 0 testet jedes Mal das ganze Backup.
- Der Test braucht etwas freien Platz auf dem Pool des ersten Ordners des Backups. Er stellt in Portionen von höchstens einem Viertel des freien Platzes wieder her; eine einzelne größere Datei wird gelesen und verglichen, ohne sie zu speichern.
- Deine Dateien werden nur gelesen. Der Ordner des Tests liegt auf dem Dataset `<pool>/pithyx/backup-test` und ist danach weg.

## Prüfung

**Repository nach Zeitplan prüfen** führt `restic check` nach einem eigenen Zeitplan aus. Das geht schneller als ein Wiederherstellungstest, weil nichts wiederhergestellt wird. **Zurückzulesende Daten in Prozent** liest jedes Mal diesen Anteil der Daten vom Ziel, bei jeder Prüfung einen anderen Teil; 0 prüft nur die Struktur des Repositorys. Eine fehlgeschlagene Prüfung ist ein eigenes Ereignis ([`backup.check.failed`](/de/docs/reference/errors/#backup.check.failed)).

## Schäden und Reparatur

Auch auf der anderen Seite kann Speicher kaputtgehen: Ein Bit kippt, eine Datei wird abgeschnitten oder gelöscht. Die Box merkt es, wenn eine Prüfung, ein Wiederherstellungstest, eine Wiederherstellung oder ein Backup darauf trifft. Das Backup ist dann **Beschädigt**, die [Übersicht](/de/docs/apps/backup/overview/) nennt es unter **Braucht Aufmerksamkeit**, und jedes weitere Backup endet mit der Warnung [`backup.repository.damaged`](/de/docs/reference/errors/#backup.repository.damaged), denn neue Versionen bauen auf den Daten der alten auf.

**Reparieren** heilt es, soweit das geht:

1. Ist die Konfigurations- oder Schlüsseldatei des Repositorys beschädigt oder weg, legt die Box sie zurück. Nach dem ersten Backup behält sie eine Kopie von beiden; ohne sie könnte niemand das Repository öffnen, auch nicht mit dem Schlüssel.
2. Sie liest das ganze Backup einmal vom Ziel, was bei einem großen dauert, und entfernt, was beschädigt ist.
3. Sie sichert noch einmal. Die Box schickt die fehlenden Daten aus den Originalen, und das heilt auch die älteren Versionen, weil sich Versionen die Daten unveränderter Dateien teilen.

Eine Datei, die sich auf der Box seitdem geändert hat oder gelöscht wurde, lässt sich in den älteren Versionen nicht heilen. Die Reparatur nimmt solche Dateien aus den Versionen heraus, denen sie fehlen, denn schon ein einziges fehlendes Stück hindert `restic` daran, die ganze Version wiederherzustellen und das Ziel aufzuräumen. Sie endet dann mit der Warnung [`backup.repair.incomplete`](/de/docs/reference/errors/#backup.repair.incomplete), und **Aktivität** nennt die Dateien in den Details des Laufs. Das Backup ist wieder in Ordnung: Die neueste Version ist vollständig, und alles andere in den älteren lässt sich wiederherstellen. Die Box nimmt nur dann Dateien heraus, wenn sie das ganze Backup lesen konnte; bricht die Verbindung ab, bleiben die Versionen, wie sie sind, und du kannst noch einmal reparieren.

## Weitere Einstellungen

- **Ordner des Repositorys**, bei einem neuen Backup: der Ordner unterhalb des Ordners des Ziels, der das Repository dieses Backups enthält; er folgt dem Namen, bis du ihn änderst. **Vorhandenes Repository verwenden** verbindet das Backup mit einem, das schon dort liegt.
- **Prüfung**: wann das Repository geprüft wird und wie viel der Daten dabei zurückgelesen wird (siehe oben).
- **Wiederherstellungstest**: wann das Backup zum Test wiederhergestellt wird und höchstens wie viel davon jedes Mal (siehe oben).
- **Upload-Grenze in KiB/s** und **Download-Grenze in KiB/s**: begrenzen die Bandbreite, die restic zum Ziel nutzt; 0 für keine Grenze.
- **Als überfällig melden nach Stunden**: wie lange das Backup ohne erfolgreichen Lauf bleiben darf, bevor es gemeldet wird. Leer heißt das Dreifache der Zeit zwischen zwei geplanten Läufen, mindestens zwei Tage.
- **Ausnahmen**: ein restic-Muster pro Zeile, zum Beispiel `*.tmp` oder `**/cache`, bis zu 100. Sie gelten für die Ordner, nicht für die Apps.

restic hält einen Cache des Index des Repositorys auf dem Pool des ersten Ordners des Backups, im Dataset `<pool>/pithyx/backup-cache`, damit nichts davon auf der Systemplatte landet.

## Ereignisse

Diese meldet die Box ihren Administratoren, auf dem Desktop und über die Kanäle, die unter Einstellungen > **Benachrichtigungen** > **Ereignisse** gewählt sind (Gruppe **Backups**):

- **Backup fehlgeschlagen**: Ein Lauf hat nichts gesichert.
- **Backup hat Dateien ausgelassen**: Ein Lauf endete mit Warnungen.
- **Backup überfällig**: Kein erfolgreiches Backup innerhalb der Zeit bis überfällig.
- **Prüfung eines Backups fehlgeschlagen**: Eine Prüfung ist fehlgeschlagen.
- **Wiederherstellungstest fehlgeschlagen**: Eine Datei kam nicht so zurück, wie sie war, oder der Test konnte nicht zu Ende laufen.
- **Host-Schlüssel eines Backup-Ziels geändert**: Der Server des Ziels hat mit einem anderen Host-Schlüssel geantwortet ([Backup-Ziele](/de/docs/apps/backup/targets/#wenn-sich-der-host-schlüssel-ändert)).

## Ein Box-Backup löschen

**Löschen** entfernt das Backup, seine Läufe, seine Versionen, seinen Schlüssel und restics Cache seines Repositorys von der Box. Das Repository bleibt auf dem Ziel; ohne den Schlüssel kann niemand es lesen. Ein laufendes Backup lässt sich nicht löschen ([`backup.job.busy`](/de/docs/reference/errors/#backup.job.busy)); brich den Lauf zuerst ab.

## Wiederherstellen

Dateien, Ordner und Apps kommen aus jeder Version unter [Wiederherstellen](/de/docs/apps/backup/restore/) zurück; dort steht auch, wie restic allein ein Repository öffnet, wenn die Box weg ist.
