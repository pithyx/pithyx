---
title: 'Einstellungen'
description: 'Die App Einstellungen: ihre Übersicht mit dem, was deine Aufmerksamkeit braucht, und jede Seite in einer Liste mit dem Link zu ihrer Anleitung.'
status: ready
audience: admin
sidebar:
  order: 20
---

In den **Einstellungen** richtet ein Administrator die Box ein: Platten, Benutzer, freigegebene Ordner, das Netzwerk, Updates und alles andere, was die ganze Box betrifft. Was nur dich betrifft, zum Beispiel Sprache oder Zwei-Faktor-Anmeldung, steht in den [Persönlichen Einstellungen](/de/docs/user/account/).

![Einstellungen auf der Seite Benutzer und Gruppen, mit der Navigation links](../../../../../assets/screenshots/settings.de.webp)

_Einstellungen: Die Seiten stehen links in der Navigation, sortiert nach System, Speicher, Netzwerk, Dienste und Zugriff._

## Übersicht

Die Einstellungen öffnen mit ihrer **Übersicht**:

- **Diese Box**: Name, Version, Prozessor, Arbeitsspeicher, wie lange sie läuft und ob ein Update bereit ist.
- **Braucht Aufmerksamkeit**: eine Zeile für jedes Problem, das die Box kennt, mit der Schaltfläche, die zur Lösung führt. Das ist ein Problem mit einem Pool oder einer Platte, ein wartendes Update von Pithyx oder einer App oder ein Gerät, das der Box noch nicht vertraut. Gibt es kein Problem, fehlt die Liste.
- **Alle Einstellungen**: jede Seite als Kachel.

Die Suche über der Navigation findet eine Seite nach ihrem Namen und nach dem, was sie enthält: `ntp` führt zu den regionalen Einstellungen, ebenso `Zeitzone`, und `Quota` zu den Home-Ordnern. Das Pithyx-Menü findet die Seiten genauso.

## Jede Seite

| Seite                             | Was du dort machst                                                         | Anleitung                                                                                               |
| --------------------------------- | -------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------- |
| **Info-Center**                   | Version, Hardware und Laufzeit nachsehen, zum Support-Paket kommen         | [Protokoll-Center](/de/docs/apps/log-center/#support-pakete)                                            |
| **Regionale Einstellungen**       | Sprache der Box, Formate, Zeitzone und Zeitserver einstellen               | [Erste Einrichtung](/de/docs/install/first-setup/)                                                      |
| **Sicherheit**                    | Apps mit Root-Zugriff sehen und ihn entziehen                              | [Sonderrechte](/de/docs/admin/apps-and-store/#sonderrechte)                                             |
| **Updates**                       | Updates installieren, den Kanal wählen, zu einer früheren Version zurück   | [Updates](/de/docs/install/updates/)                                                                    |
| **Benachrichtigungen**            | Den E-Mail-Server einstellen und wählen, welches Ereignis dich wo erreicht | [Benachrichtigungen](/de/docs/admin/notifications/)                                                     |
| **USV**                           | Die Box bei Stromausfall sauber herunterfahren                             | [USV](/de/docs/admin/ups/)                                                                              |
| **Backup und Wiederherstellung**  | Die Konfiguration der Box in eine Datei sichern und wiederherstellen       | [Konfigurations-Backup](/de/docs/admin/backup/)                                                         |
| **Pools**                         | Pools anlegen, erweitern, reparieren, sperren und entsperren               | [Speicher](/de/docs/admin/storage/)                                                                     |
| **Platten**                       | Jede Platte und ihren Zustand sehen                                        | [Speicher](/de/docs/admin/storage/)                                                                     |
| **Zustand und Wartung**           | Gefundene Probleme sehen, Scrubs und Selbsttests planen                    | [Speicher](/de/docs/admin/storage/)                                                                     |
| **Speicher für Fortgeschrittene** | Datasets und Volumes verwalten, Pools exportieren und importieren          | [Importieren und exportieren](/de/docs/admin/storage/#importieren-und-exportieren)                      |
| **Netzwerk**                      | Adressen, Bonds, VLANs und den Namen der Box einstellen                    | [Netzwerk](/de/docs/admin/network/)                                                                     |
| **Zertifikate**                   | Der Box auf deinen Geräten vertrauen, Zertifikate ausstellen               | [Zertifikate](/de/docs/admin/certificates/)                                                             |
| **Reverse Proxy**                 | Andere Dienste in deinem Netzwerk unter eigenen Domains erreichen          | [Reverse Proxy](/de/docs/admin/reverse-proxy/)                                                          |
| **Dateidienste**                  | SMB, SFTP, WebDAV und FTP ein- und ausschalten                             | [Dateidienste](/de/docs/admin/file-services/)                                                           |
| **Benutzer und Gruppen**          | Konten und Gruppen anlegen und festlegen, was sie dürfen                   | [Benutzer und Gruppen](/de/docs/admin/users-and-groups/), [Berechtigungen](/de/docs/admin/permissions/) |
| **Freigegebene Ordner**           | Ordner anlegen, wer sie nutzen darf, Wiederherstellungspunkte und Quotas   | [Freigegebene Ordner](/de/docs/admin/shared-folders/)                                                   |
| **Home-Ordner**                   | Pool und Quota für den eigenen Ordner jedes Benutzers wählen               | [Home-Ordner](/de/docs/admin/home-folders/)                                                             |

Die tägliche Kopie deiner Dateien auf ein anderes Gerät ist nicht in den Einstellungen; das macht die App [**Backup**](/de/docs/apps/backup/). **Backup und Wiederherstellung** in den Einstellungen sichert nur die Konfiguration.
