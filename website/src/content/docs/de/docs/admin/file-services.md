---
title: 'Dateidienste'
description: 'SMB, SFTP, WebDAV, FTP und SSH-Anmeldungen ein- oder ausschalten, mit ihren Ports, Standardwerten und Grenzen.'
status: ready
audience: admin
sidebar:
  order: 7
---

Dateidienste lassen andere Computer freigegebene Ordner über das Netzwerk öffnen. Einstellungen > **Dateidienste** hat einen Schalter pro Dienst: SMB, SFTP, WebDAV und FTP, und einen für [SSH-Anmeldungen](#ssh-anmeldungen). Benutzer melden sich mit ihrem Pithyx-Benutzernamen und Passwort an. Pithyx hat kein NFS und keinen Gastzugang. Bei einer frischen Installation ist SMB an und die anderen Dienste sind aus.

Welcher Benutzer welchen Dienst nutzen darf, wird pro Benutzer oder Gruppe festgelegt (siehe [Berechtigungen](/de/docs/admin/permissions/)); welche Ordner ein Dienst anbietet, wird pro Ordner festgelegt ([Freigegebene Ordner](/de/docs/admin/shared-folders/)). Ein Benutzer, dessen Passwort Pithyx für SMB und SFTP noch nicht kennt, muss sich einmal im Web anmelden, oder ein Administrator setzt ein neues Passwort.

## SMB

Schalte **Freigegebene Ordner über SMB anbieten** ein; die Standard-Arbeitsgruppe ist `WORKGROUP` (1 bis 15 Zeichen: Buchstaben, Ziffern, Punkt, Bindestrich, Unterstrich, beginnend mit einem Buchstaben oder einer Ziffer; wird in Großbuchstaben gespeichert), die wie die Schalter gilt, sobald du das Feld verlässt oder Enter drückst. SMB stellt Windows, macOS und Linux Netzlaufwerke auf Port 445 bereit. Es werden nur signierte Verbindungen aktueller Systeme (SMB 3) akzeptiert, verschlüsselt, wenn der Client es verlangt, und immer verschlüsselt bei freigegebenen Ordnern mit **Verschlüsselung über SMB verlangen** (siehe [Freigegebene Ordner](/de/docs/admin/shared-folders/#verschlüsselung-über-smb)); Gäste werden abgelehnt, und NetBIOS ist aus. Pithyx schreibt `/etc/samba/smb.conf` bei jeder Änderung selbst; eigene Samba-Einstellungen gehören in `/etc/samba/pithyx.local.conf`, die Pithyx einbindet und nie beschreibt. Die Datei wird mit `testparm` geprüft, bevor Samba neu lädt.

Verbinde dich im Windows-Explorer mit `\\<adresse>\<freigabe>`, unter macOS oder Linux mit `smb://<adresse>`. Die Box macht sich im Netzwerk nicht bekannt (kein WS-Discovery, kein mDNS), daher verbinden sich Clients über die Adresse. Gelöschtes geht in den Papierkorb, und die täglichen Wiederherstellungspunkte erscheinen in Windows als „Vorgängerversionen“.

Der Ordner [Apps](/de/docs/admin/shared-folders/#der-ordner-apps) mit den Daten aller Apps wird nur über SMB angeboten; Löschen ist dort endgültig, und ein Client kann nirgends Besitzer, Modi oder ACLs ändern, da Samba ohne NT-ACLs und ohne die UNIX-Erweiterungen läuft.

Ändert sich der Zugriff eines Benutzers (ein Recht auf einen freigegebenen Ordner, eine Gruppenmitgliedschaft), beendet Pithyx seine offenen SMB-Verbindungen. Der Computer verbindet sich innerhalb von Sekunden von selbst neu und hat sofort die neuen Rechte; Dateien, die der Benutzer über SMB offen hatte, werden geschlossen, wie nach einem kurzen Netzwerkausfall.

## SFTP

Schalte **Freigegebene Ordner über SFTP anbieten** ein. Es ist verschlüsselte Dateiübertragung über SSH, zum Beispiel mit FileZilla, WinSCP oder dem Befehl `sftp`: `sftp://<adresse>`. Benutzer sehen nur ihre freigegebenen Ordner und bekommen keine Shell. SFTP nutzt das `sshd` des Systems über eine Drop-in-Datei, mit dem Passwort des Benutzers oder einem Schlüssel. Ein Schlüssel kommt in die Datei `.ssh/authorized_keys` im Home-Ordner des Benutzers (über SFTP: `home/.ssh/authorized_keys`), einer pro Zeile; eine andere Pithyx-Box legt ihren dort selbst ab, wenn sie diese als [Backup-Ziel](/de/docs/apps/backup/targets/#eine-zweite-pithyx-box) nutzt. Ein Schlüssel gilt weiter, wenn sich das Passwort ändert; entferne seine Zeile, um ihn auszusperren. Das Ausschalten von SFTP hindert nur Pithyx-Benutzer daran, hereinzukommen; SSH für andere Konten wird nicht gestoppt. Das Einschalten führt `systemctl enable --now ssh.service` aus. Die sshd-Konfiguration wird mit `sshd -t` geprüft und zurückgesetzt, wenn sie abgelehnt wird. SSH mit einer Shell ist ein eigener Schalter, siehe [Sicherheit](/de/docs/admin/security/#ssh).

## SSH-Anmeldungen

**Benutzer mit dem Recht zur SSH-Anmeldung mit einer Shell anmelden lassen** öffnet eine Befehlszeile auf der Box über SSH, auf Port 22. Der Schalter ist standardmäßig aus und wirkt nur für Benutzer mit dem Recht „Über SSH mit einer Shell anmelden“; Administratoren haben es bereits. Für SFTP brauchst du ihn nicht. Alle Schritte, auch für einen Schlüssel: [SSH Schritt für Schritt](/de/docs/admin/security/#ssh-schritt-für-schritt).

## WebDAV

Wird vom Daemon selbst unter `/webdav/` auf der Webadresse der Box angeboten (`https://<box-adresse>:7484/webdav/`), mit Basic-Authentifizierung über Pithyx-Name und -Passwort. Die Wurzel listet die freigegebenen Ordner, die der Benutzer nutzen darf; Gelöschtes geht in den Papierkorb. Ein Benutzer braucht das WebDAV-Recht und den Ordnerschalter **Über WebDAV anbieten**.

:::note[Erst dem Zertifikat vertrauen]
WebDAV läuft über das HTTPS der Box. Programme, die Zertifikate prüfen (Windows, macOS), verbinden sich, sobald das Gerät dem Root-Zertifikat der Box vertraut; siehe [Zertifikate](/de/docs/admin/certificates/).
:::

## FTP

Für Geräte und Programme, die weder SFTP noch WebDAV kennen, etwa Scanner. **Freigegebene Ordner über FTP mit TLS anbieten** nutzt explizites FTPS (`AUTH TLS`); es zeigt das Zertifikat der Box (siehe [Zertifikate](/de/docs/admin/certificates/)), und die Seite zeigt dessen SHA-256-Fingerabdruck. **Auch unverschlüsseltes FTP erlauben** ist standardmäßig aus und trägt eine Warnung; wird es wieder ausgeschaltet, enden unverschlüsselte Sitzungen.

- Steuerport 21, passive Datenports 50000 bis 50099. Nur der passive Modus funktioniert (`PORT` und `EPRT` werden mit „502 Only passive mode“ beantwortet).
- Leerlauf-Zeitlimit 10 Minuten, Daten-Zeitlimit 30 Sekunden.
- Fehlgeschlagene Anmeldungen sind auf 5 pro Benutzer und 30 pro Adresse in 5 Minuten begrenzt.

## Grenzen

- Nur SMB 3; ältere Clients können sich nicht verbinden.
- Rechte lassen sich nicht von einem Client aus ändern (SMB-ACL-Änderungen werden ignoriert).
- Anmeldungen über Protokolle nutzen keine Zwei-Faktor-Anmeldung.
- Die Box wird im Netzwerk nicht bekannt gemacht (kein WS-Discovery, kein mDNS).
