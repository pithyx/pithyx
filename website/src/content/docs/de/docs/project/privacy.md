---
title: 'Datenschutz'
description: 'Pithyx und diese Webseite sammeln nichts: keine Telemetrie, keine Konten, keine Tracker.'
status: ready
sidebar:
  order: 2
---

Pithyx ist dafür gebaut, vollständig auf deinem eigenen Rechner zu laufen: Es hat keine Telemetrie, ruft nicht nach Hause, braucht kein Cloud-Konto und hängt von keinem Dienst ab, den das Projekt betreibt. Logs bleiben auf der Box. Diese Webseite hat keine Analyse und lädt nichts von Dritten.

## Die Box

- Keine Telemetrie, keine Nutzungsstatistiken und kein Konto beim Projekt. Logs werden nur auf die Box geschrieben (siehe [Protokoll-Center](/de/docs/apps/log-center/)). Der Dienst des Daemons schaltet die Telemetrie der .NET-Kommandozeile aus.
- Pithyx wird frisch installiert; es importiert keine Daten aus anderen Systemen.
- Pithyx selbst baut diese ausgehenden Verbindungen auf:
  - **Systemupdates.** Einmal am Tag liest die Box die Kanaldatei ihrer Update-Quelle (standardmäßig die Releases des Projekts auf GitHub) und die Paketlisten von Debian; ein Update, das du installierst, lädt seine Datei von dort.
  - **Kataloge.** Der Store holt jeden aktivierten Katalog mit Git (standardmäßig den offiziellen Katalog des Projekts auf GitHub, täglich geprüft) und lädt App-Images aus der Registry, die im Katalog genannt ist.
  - **Zeitserver.** Ist die Liste der Zeitserver unter Einstellungen > **Regionale Einstellungen** leer, nutzt der Zeitdienst des Systems (systemd-timesyncd) seine Debian-Standardwerte, das sind öffentliche Server.
  - **Benachrichtigungen.** Nur wenn ein Administrator oder Benutzer sie einrichtet: der E-Mail-Server und die Webhook-Adressen der [Benachrichtigungskanäle](/de/docs/admin/notifications/).
  - **Backups.** Nur wenn ein Administrator sie einrichtet: die [Ziele und Server](/de/docs/apps/backup/) der App Backup. Box-Backups mit Versionen sind verschlüsselt, bevor sie die Box verlassen.
  - **Let's Encrypt.** Nur für einen Reverse-Proxy-Host mit einem Zertifikat von Let's Encrypt (oder einer anderen ACME-Zertifizierungsstelle, die du nennst): Die Box spricht mit der Zertifizierungsstelle, um es zu holen und zu erneuern.
  - **USV.** Nur mit einer USV eines anderen NUT-Servers: Die Box liest sie von diesem Server.
  - **Apps.** Eine App mit der Berechtigung `network.internet` kann das Internet erreichen; Apps ohne sie nicht. Andere Geräte in deinem Netzwerk erreicht nur eine App mit der Berechtigung `network.lan`.
- Ein Administrator kann die tägliche Update-Prüfung und Kataloge ausschalten und eigene Zeitserver setzen. Siehe [Was die Box verlässt](/de/docs/admin/security/#was-die-box-verlässt) und [Apps und Store](/de/docs/admin/apps-and-store/).

## Diese Webseite

Die Webseite hat keine Analyse und keine Tracking-Skripte und lädt ihre Schriften und alle anderen Dateien von ihrem eigenen Host: Es gibt weder einen externen Schriftdienst noch ein CDN.

## Support-Pakete

Ein Administrator kann im Protokoll-Center ein Support-Paket für jemanden erstellen, der bei einem Problem hilft. Es bleibt eine Stunde auf der Box und verlässt sie nur, wenn der Administrator die Datei herunterlädt und weitergibt. Es enthält nie Passwörter, Schlüssel oder Tokens, wohl aber Benutzernamen, Ordnernamen, Adressen und Hostnamen; ein optionales Speicherabbild enthält alles, was der Daemon im Speicher hatte, und braucht das Passwort. Siehe [Support-Pakete](/de/docs/apps/log-center/#support-pakete).
