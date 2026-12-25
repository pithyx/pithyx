---
title: 'Backup-Ziele'
description: 'Die Orte für deine Backups in der App Backup einrichten: Server über SSH, mit eigenem Schlüssel und bestätigtem Host-Schlüssel, und Netzwerkordner (SMB) eines anderen NAS oder PCs.'
status: ready
audience: admin
since: '1.4.0'
sidebar:
  order: 11
---

Die App **Backup** für Administratoren schickt Kopien deiner Dateien auf andere Rechner. Die **Ziele** sind die Orte, an die Backups gehen. Es gibt zwei Arten:

- einen **Server über SSH (SFTP)**, zum Beispiel eine gemietete Storage-Box, einen anderen Linux-Server oder eine zweite Pithyx-Box
- einen **[Netzwerkordner](#ein-netzwerkordner-smb) (SMB)**, den ein anderes NAS, ein PC oder ein Router in deinem Netzwerk freigibt

[Box-Backups](/de/docs/admin/backup-jobs/) schicken Ordner und Apps nach Zeitplan an ein Ziel. Ein Server über SSH kann mehr: Ein [Spiegel](/de/docs/admin/backup-mirrors/) braucht einen, und die Box speichert für ihn kein Passwort.

## Einen Server hinzufügen

1. Öffne **Backup** im Pithyx-Menü, wähle **Ziel hinzufügen** und lass **Server über SSH (SFTP)** ausgewählt.
2. Gib einen Namen ein, den Server (Hostname oder IP-Adresse), den SSH-Port (22, wenn leer; manche Speicheranbieter nutzen 23), den Benutzer und den Ordner auf dem Server. Der Ordner ist relativ zum Anmeldeordner des Benutzers oder beginnt mit `/`; lass ihn leer für den Anmeldeordner.
3. Gib das **Passwort** des Benutzers auf dem Server ein. Die Box braucht es nur dieses eine Mal.
4. Wähle **Weiter**. Die Box zeigt den Fingerabdruck, der den Server ausweist. Zeigt dein Anbieter einen, vergleich die beiden; auf dem Server selbst gibt `ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub` ihn aus. Wähle **Das ist mein Server** nur, wenn du ihm vertraust: Das Passwort geht an diesen Server.
5. Die Box meldet sich einmal an, trägt ihren eigenen Schlüssel in die Datei `.ssh/authorized_keys` des Benutzers ein (vorhandene Schlüssel bleiben) und testet die Verbindung. Bei einem falschen Passwort speichert sie nichts und sagt es dir ([`backup.target.password_refused`](/de/docs/reference/errors/#backup.target.password_refused)).

Nimmt ein Server keine Passwörter an, lass das Feld leer: Der letzte Schritt zeigt dann den öffentlichen Schlüssel des Ziels. Trag diese Zeile selbst in `.ssh/authorized_keys` auf dem Server ein und wähle **Verbindung testen**. Ein Ziel, dessen Schlüssel der Server ablehnt, bietet auf seiner Karte **Mit dem Passwort einrichten** an, zum Beispiel nachdem der Server neu installiert wurde.

Die Box speichert für einen Server kein Passwort: Nach dem Einrichten meldet sie sich nur mit dem Schlüssel des Ziels an. Jedes Ziel hat einen eigenen Schlüssel, eine Zeile weniger in den `authorized_keys` eines Servers sperrt also genau ein Ziel aus.

## Eine zweite Pithyx-Box

Auch eine andere Pithyx-Box ist ein Ziel, bei Freunden oder in einem anderen Raum. Auf der anderen Box:

1. Leg unter Einstellungen > **Benutzer und Gruppen** einen Benutzer für die Backups an und gib ihm das Recht für SFTP. Andere Rechte braucht er nicht.
2. Schalte unter Einstellungen > **Dateidienste** **Freigegebene Ordner über SFTP anbieten** ein.

Leg das Ziel dann auf dieser Box mit diesem Benutzer und seinem Passwort an. Die Box findet den Home-Ordner des Benutzers selbst und legt die Backups dort ab; ein Kontingent auf diesem Home-Ordner begrenzt, wie viel Platz sie nehmen dürfen. Sind die Boxen nicht im selben Netz, muss der SSH-Port der anderen erreichbar sein, zum Beispiel über ein VPN. Ein [Spiegel](/de/docs/admin/backup-mirrors/) braucht mehr: einen Benutzer, der sich über SSH mit einer Shell anmelden darf.

## Ein Netzwerkordner (SMB)

Auch ein freigegebener Ordner eines anderen NAS, eines PCs oder Routers ist ein Ziel. Gib auf dem anderen Gerät einen Ordner frei und erlaube einem Benutzer, dort zu schreiben, am besten einem eigenen für die Backups, der sonst nichts öffnen kann. Dann auf der Box:

1. Wähle **Ziel hinzufügen** und **Netzwerkordner (SMB)**.
2. Gib einen Namen ein und die **Adresse des Netzwerkordners**, so, wie du sie in einen Dateimanager tippst: `\\nas\backup` oder `\\nas\backup\pithyx` für einen Ordner darin, den die Box anlegt, wenn er fehlt. Auch `smb://nas/backup` geht, und `smb://nas:4450/backup` für einen anderen Port als 445. Kennt die Box den Namen des Geräts nicht, nimm seine IP-Adresse.
3. Gib den Benutzer (in einer Domäne `DOMÄNE\name`) und das **Passwort** ein und wähle **Verbinden**. Die Box öffnet den Ordner und schreibt eine Testdatei. Nur wenn das klappt, speichert sie das Ziel.

Gut zu wissen:

- **Die Box behält das Passwort**, weil SMB es für jede Verbindung braucht. Sie zeigt es nie wieder an, hält es aus Logs und Support-Paketen heraus und nimmt es in das [Konfigurations-Backup](/de/docs/admin/backup/) auf. An einen anderen Server schickt sie es nicht: Eine neue Adresse oder ein neuer Benutzer unter **Bearbeiten** fragt noch einmal danach. Hast du das Passwort auf dem Gerät geändert, gib das neue unter **Bearbeiten** oder auf der Karte des Ziels ein.
- **Backups sind verschlüsselt**, bevor sie die Box verlassen, das andere Gerät sieht also nur unlesbare Dateien. Löschen kann es sie trotzdem: Wer in den Ordner schreiben darf, kann das Backup zerstören.
- Das Gerät muss SMB 2.1 oder neuer anbieten; das alte SMB 1 nutzt die Box nicht.
- Nimm es in deinem eigenen Netzwerk oder über ein VPN, nie über das offene Internet. Für einen Ort außerhalb nimmst du einen Server über SSH.
- Startet das Gerät neu oder ist das Netzwerk kurz weg, wartet ein laufendes Backup und macht dann weiter. Bleibt es weg, schlägt der Lauf mit [`backup.target.unreachable`](/de/docs/reference/errors/#backup.target.unreachable) fehl.
- Die Box öffnet den Netzwerkordner nur, solange sie mit ihm arbeitet, und niemand sonst auf der Box kann ihn öffnen.
- [Spiegel](/de/docs/admin/backup-mirrors/) können keinen Netzwerkordner nutzen.

## Die Verbindung testen

**Verbindung testen** meldet sich an, legt den Ordner an, wenn er fehlt, schreibt eine Testdatei und entfernt sie wieder. Die Karte zeigt das Ergebnis als **Verbunden**, **Verbindung fehlgeschlagen** oder **Nicht getestet**, mit der Zeit des letzten Tests. Ein fehlgeschlagener Test nennt den Grund:

- [`backup.target.unreachable`](/de/docs/reference/errors/#backup.target.unreachable): Der Name ist unbekannt, der Port ist zu, es kommt keine Antwort oder es gibt keinen Weg dorthin.
- [`backup.target.auth_failed`](/de/docs/reference/errors/#backup.target.auth_failed): Der Server hat den Schlüssel abgelehnt. Prüf, ob der öffentliche Schlüssel in den `authorized_keys` des Benutzers steht und der Benutzername stimmt.
- [`backup.target.password_refused`](/de/docs/reference/errors/#backup.target.password_refused): Bei einem Netzwerkordner stimmt der Benutzername oder das Passwort nicht, oder der Benutzer darf die Freigabe nicht öffnen. Gib das richtige Passwort auf der Karte ein.
- [`backup.target.share_not_found`](/de/docs/reference/errors/#backup.target.share_not_found): Das Gerät hat keine Freigabe mit diesem Namen.
- [`backup.target.not_writable`](/de/docs/reference/errors/#backup.target.not_writable): Die Box hat sich angemeldet, konnte den Ordner aber nicht anlegen oder dort keine Datei schreiben.
- [`backup.target.host_key_changed`](/de/docs/reference/errors/#backup.target.host_key_changed): siehe unten.

Wenn du Server, Port, Benutzer, Ordner, Passwort oder Host-Schlüssel änderst, gilt der letzte Test nicht mehr.

## Wenn sich der Host-Schlüssel ändert

Das betrifft Server über SSH; ein Netzwerkordner hat keinen Host-Schlüssel. Die Box verbindet sich nur mit dem Server, dessen Host-Schlüssel du bestätigt hast. Antwortet der Server mit einem anderen Schlüssel, bricht jede Verbindung mit `backup.target.host_key_changed` ab. Trifft ein Lauf oder eine Prüfung eines Backups darauf, bekommen die Administratoren das Ereignis **Host-Schlüssel eines Backup-Ziels geändert**. Das ist normal, wenn der Server neu installiert oder auf andere Hardware umgezogen wurde; sonst gibt sich vielleicht jemand als er aus. **Neuen Host-Schlüssel prüfen** auf der Karte des Ziels zeigt den bestätigten Fingerabdruck neben denen, die der Server jetzt anbietet. Nimm den neuen erst an, wenn du ihn mit dem Fingerabdruck verglichen hast, den dein Anbieter zeigt.

Auch wenn du Server oder Port eines Ziels änderst, musst du den Host-Schlüssel des neuen Servers bestätigen.

## Ein Ziel löschen

**Löschen** entfernt das Ziel und seinen Schlüssel oder sein Passwort von der Box. Ein Ziel, das noch Box-Backups nutzen, lässt sich nicht löschen ([`backup.target.in_use`](/de/docs/reference/errors/#backup.target.in_use)); lösche zuerst diese Backups. Bei einem Server über SSH entferne seinen öffentlichen Schlüssel auch aus den `authorized_keys` auf dem Server; Backups, die schon dort liegen, bleiben erhalten.

## Konfigurations-Backup

Ziele, ihre Schlüssel, ihre bestätigten Host-Schlüssel und die Passwörter von Netzwerkordnern sind im Teil **App Backup** des [Konfigurations-Backups](/de/docs/admin/backup/). Die privaten Schlüssel und Passwörter kommen nie in ein [Support-Paket](/de/docs/admin/logs-and-monitoring/).
