---
title: 'Fehlerhilfe'
description: 'Fehlermeldungen im Wortlaut, mit Ursache und Ausweg: belegte Platten, belegte Pools, abgelehnte Anmeldungen über SSH und Dateidienste, Zertifikate und Backups.'
status: ready
audience: admin
sidebar:
  order: 15
---

Diese Seite zeigt Meldungen im Wortlaut, ihre Ursache und was du tun kannst. Jeder Fehler der Oberfläche hat einen Code wie `storage.command.failed`; die [Fehlerreferenz](/de/docs/reference/errors/) listet alle. Mehr steht im [Log Center](/de/docs/apps/log-center/): Öffne es direkt nach dem Fehler und sieh dir die neuesten Einträge an.

## Speicher

### wipefs: Device or resource busy

```
wipefs: error: /dev/disk/by-id/...-part1: probing initialization failed: Device or resource busy
```

Mit dieser Meldung bricht das Anlegen eines Pools auf gebrauchten Platten ab, wenn sie in einem Software-RAID eines anderen Systems waren, etwa eines NAS. Die Box startet so ein altes RAID von selbst, und das RAID hält die Platte fest.

- **Nach 1.4.0**: Pithyx stoppt das alte RAID selbst, sobald du die Platte mit ihrer Seriennummer bestätigt hast. Aktualisiere die Box und leg den Pool noch einmal an.
- **Mit 1.4.0 und älter**: Stoppe das RAID von Hand als root über [SSH](/de/docs/admin/security/#ssh-schritt-für-schritt). `lsblk` zeigt, welche `md`-Geräte auf der Datenplatte liegen.

  ```sh
  lsblk -o NAME,SIZE,TYPE,SERIAL,MOUNTPOINTS
  sudo mdadm --stop /dev/md<nummer>
  ```

  Leg dann den Pool noch einmal an; Pithyx räumt den Rest der Platte frei.

:::danger[Nicht das RAID des Systems]
Auch die Systemplatte ist ein Software-RAID. Stoppe nie ein Gerät, das `lsblk` unter der Systemplatte oder mit dem Einhängepunkt `/` oder `[SWAP]` zeigt. Mit dem Anlegen des Pools ist alles auf der Datenplatte verloren.
:::

### cannot export: pool is busy

```
cannot export '<pool>': pool is busy
```

Ein Programm hat noch eine Datei oder einen Ordner auf dem Pool offen, oft eine Shell, die jemand in einem Ordner des Pools offen gelassen hat. Schließ sie (über SSH `cd /` oder abmelden), beende Programme, die du von Hand gestartet hast, und exportiere noch einmal. Seine eigenen Dateidienste und Apps auf dem Pool schließt Pithyx selbst.

### Eine Platte ist „Nicht verfügbar“

Einstellungen > **Platten** zeigt den Grund neben der Platte. Die Regeln stehen unter [Bewertung der Platten](/de/docs/admin/storage/#bewertung-der-platten).

### storage.plan.stale

Eine Platte oder ein Pool hat sich geändert, nachdem die Befehle angezeigt wurden und bevor du sie gestartet hast. Es wurde nichts verändert. Schließ den Dialog und fang noch einmal an.

## Anmelden

### Permission denied über SSH

```
Permission denied (publickey,password).
```

Zwei Dinge müssen an sein: der Schalter **SSH-Anmeldungen** unter Einstellungen > **Dateidienste** und das Recht des Benutzers **Über SSH mit einer Shell anmelden**, das leicht vergessen wird (Administratoren haben es bereits). Melde dich nach einer Installation einmal am Web-Desktop an, damit das System dein Passwort kennt. Der ganze Weg steht unter [SSH Schritt für Schritt](/de/docs/admin/security/#ssh-schritt-für-schritt).

### ssh: connect to host ... port 22: Connection timed out

SSH-Anmeldungen und SFTP sind beide aus, deshalb verwirft die Firewall alles auf Port 22. Mit **Nur private Netze dürfen die Dateidienste nutzen** bekommen auch Computer außerhalb der privaten Netze keine Antwort.

### Das Passwort wird über SMB, SFTP, WebDAV oder FTP abgelehnt

Dem Benutzer fehlt das Recht für diesen Dienst, das Konto ist deaktiviert, oder der Dienst kennt das Passwort noch nicht: Melde dich einmal am Web-Desktop an oder setz ein neues Passwort. Siehe [Berechtigungen](/de/docs/admin/permissions/).

### NET::ERR_CERT_AUTHORITY_INVALID

Der Browser kennt das eigene Zertifikat der Box noch nicht. Die Verbindung ist verschlüsselt; geh weiter zur Seite und nutze **Diesem Gerät vertrauen**, damit die Warnung verschwindet. Siehe [Zertifikate](/de/docs/admin/certificates/).

### Das Passwort oder der Wiederherstellungsschlüssel ist weg

Siehe [Passwort vergessen](/de/docs/install/recovery/#passwort-vergessen).

## Die Box ist nicht erreichbar

- Die Box macht keinen Namen im Netzwerk bekannt. Ihr Bildschirm zeigt die Adresse; in einer virtuellen Maschine ist das die Konsole der Maschine.
- Die Adresse ist `https://<box-adresse>:7484`, mit dem Port.
- Warte nach einer falschen Netzwerkeinstellung 60 Sekunden: Eine Änderung, die niemand bestätigt, geht von selbst zurück. Sonst stellst du im Konsolenmenü eine Adresse oder DHCP ein. Siehe [Netzwerk](/de/docs/admin/network/#der-bestätigungs-timer).

## Backups

- [`backup.target.auth_failed`](/de/docs/reference/errors/#backup.target.auth_failed): Der Server nimmt den Schlüssel der Box nicht an. **Mit dem Passwort einrichten** am Ziel legt ihn dort wieder ab.
- [`backup.target.host_key_changed`](/de/docs/reference/errors/#backup.target.host_key_changed): Der Server antwortet mit einem anderen Host-Schlüssel als dem, den du bestätigt hast. Hast du den Server neu installiert, bestätige den neuen; wenn nicht, finde erst heraus, warum.
- [`backup.repository.damaged`](/de/docs/reference/errors/#backup.repository.damaged): Starte **Reparieren** auf der Seite des Backups. Siehe [Box-Backups](/de/docs/apps/backup/box-backups/).

## Immer noch ratlos

Erstelle im Log Center ein [Support-Paket](/de/docs/apps/log-center/#support-pakete). Es enthält Logs und Einstellungen ohne Passwörter und Schlüssel, bleibt auf der Box, und nur du gibst es weiter. Melde Fehler als [Issue auf GitHub](https://github.com/pithyx/pithyx/issues), mit der Meldung im Wortlaut und der Version von Pithyx.
