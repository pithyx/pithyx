---
title: 'Pithyx in einer virtuellen Maschine'
description: 'Eine virtuelle Maschine für Pithyx einrichten, am Beispiel von Proxmox VE: UEFI ohne Secure Boot, die ISO als CD-Laufwerk, die Systemplatte und durchgereichte ganze Datenplatten.'
status: ready
audience: admin
sidebar:
  order: 9
---

Pithyx läuft in einer virtuellen Maschine mit UEFI-Firmware, ausgeschaltetem Secure Boot, mindestens 2 GB Arbeitsspeicher (empfohlen 4 GB oder mehr) und einer Systemplatte ab 32 GB. Das Installations-Image startet als virtuelle CD, du brauchst also keinen USB-Stick. Diese Seite zeigt es an Proxmox VE; andere Systeme auf Basis von QEMU und KVM haben dieselben Einstellungen unter eigenen Namen.

## Die Einstellungen

| Einstellung     | Wert                                           | Warum                                                                                       |
| --------------- | ---------------------------------------------- | ------------------------------------------------------------------------------------------- |
| Firmware        | OVMF (UEFI)                                    | Pithyx startet nicht mit altem BIOS                                                         |
| Secure Boot     | Aus: EFI-Platte ohne vorinstallierte Schlüssel | Das ZFS-Modul ist nicht signiert                                                            |
| Maschine        | q35                                            | Mit diesem Maschinentyp wird der Installer getestet                                         |
| Prozessor       | Typ `host`                                     | Dem Standardtyp vieler Systeme fehlen Befehle, die Pithyx braucht (x86-64-v2)               |
| Arbeitsspeicher | Mindestens 2 GB, empfohlen 4 GB oder mehr      | ZFS nutzt freien Speicher als Cache                                                         |
| Systemplatte    | Mindestens 32 GB, besser 40 GB oder mehr       | Siehe [Festplatten und Pools](/de/docs/getting-started/requirements/#festplatten-und-pools) |
| Datenplatten    | Ganze Platten durchgereicht                    | Pools wollen eigene Platten, siehe unten                                                    |
| CD-Laufwerk     | Die Pithyx-ISO                                 | Startreihenfolge: erst die Systemplatte, dann die CD                                        |
| Netzwerkkarte   | VirtIO an einer Bridge in dein Netzwerk        | Die Box holt sich eine Adresse per DHCP und ist darüber erreichbar                          |

## Proxmox VE Schritt für Schritt

1. Lade das Image von den [Releases auf GitHub](https://github.com/pithyx/pithyx/releases) herunter, [prüf es](/de/docs/install/usb-stick/#den-download-prüfen) und lade es auf einen Speicher des Hosts für ISO-Images hoch.
2. Leg die virtuelle Maschine an. Wähl in der Weboberfläche **OVMF (UEFI)** als BIOS, nimm den Haken bei **Pre-Enroll keys** heraus und wähl **q35** und den Prozessortyp **host**. Oder auf der Befehlszeile des Hosts, mit deiner Nummer, deinem Speicher und deiner Bridge:

   ```sh
   qm create 120 --name pithyx --ostype l26 --machine q35 --bios ovmf \
     --cpu host --cores 4 --memory 8192 \
     --efidisk0 local-lvm:1,efitype=4m,pre-enrolled-keys=0 \
     --scsihw virtio-scsi-single --scsi0 local-lvm:40 \
     --ide2 local:iso/pithyx-<version>-amd64.iso,media=cdrom \
     --net0 virtio,bridge=vmbr0 --boot 'order=scsi0;ide2' --agent enabled=1
   ```

3. Füg die Datenplatten hinzu (nächster Abschnitt), oder mach das nach der Installation.
4. Starte die Maschine und öffne ihre Konsole. Auf der leeren Systemplatte gibt es nichts zu starten, also startet das Image und zeigt die Adresse des Installers. Öffne sie in einem Browser und folge [Der Installer](/de/docs/install/installer/).
5. Nach der Installation startet die Maschine von selbst von der Systemplatte. Nimm das Image aus dem CD-Laufwerk, wann es dir passt; der Hinweis, den USB-Stick abzuziehen, meint hier dasselbe.

Die Konsole der Maschine zeigt die Adresse der installierten Box. Mit eingeschaltetem Gast-Agenten zeigt sie auch die Übersicht der Maschine im Host.

## Gast-Agent

Seit Version 1.4.1 enthält Pithyx den QEMU-Gast-Agenten. Er läuft nur in einer virtuellen Maschine, die ihm seinen Kanal anbietet (**Optionen** > **QEMU Guest Agent** in Proxmox VE, `--agent enabled=1` auf der Kommandozeile); auf echter Hardware bleibt er aus. Fahre die Maschine nach dem Einschalten herunter und starte sie neu.

- Der Host zeigt die Adressen der Box und fährt sie sauber herunter.
- Für einen Snapshot oder ein Backup friert der Host die Systemplatte kurz ein, damit die Kopie in sich stimmig ist. Schreibzugriffe darauf warten so lange. Die Pools werden nicht eingefroren und brauchen es nicht: ZFS ist auf der Platte immer in sich stimmig, aber einer Kopie des Pools durch den Host können die letzten Sekunden fehlen.
- Der Host kann über den Agenten Befehle als root in der Box ausführen. Wer den Host kontrolliert, kontrolliert die Box ohnehin; schalte die Option aus, wenn du diesen Weg nicht willst.

## Ganze Platten durchreichen

Gib Pithyx für seine Pools ganze Platten statt Plattenabbilder auf einem Speicher des Hosts. Dann schreibt ZFS auf die Platte selbst, und der Pool kann mit seinen Platten in einen anderen Computer umziehen.

Such auf dem Host den dauerhaften Namen der Platte und gib die Seriennummer mit: Pithyx fragt danach, bevor es eine Platte mit Daten löscht, und lehnt eine Platte mit Daten ohne Seriennummer ab.

```sh
ls -l /dev/disk/by-id/ | grep -v part
qm set 120 --scsi1 /dev/disk/by-id/<name der platte>,backup=0,serial=<ihre seriennummer>
```

`backup=0` nimmt die Platte aus den Backups des Hosts heraus. Sichere ihre Daten stattdessen mit der [App Backup](/de/docs/apps/backup/).

:::danger[Eine Platte, ein System]
Nutze eine durchgereichte Platte nie gleichzeitig auf dem Host oder in einer anderen Maschine, und importiere ihren Pool nie auf dem Host, solange die virtuelle Maschine läuft. Zwei Systeme, die auf einen Pool schreiben, zerstören ihn.
:::

## Was anders ist als auf echter Hardware

- **Zustand der Platten**: Eine so durchgereichte Platte zeigt der Box keine SMART-Werte. Einstellungen > **Zustand und Wartung** sagt dann, dass eine virtuelle Platte keine SMART-Daten hat, und kann dich nicht warnen. Behalte den Zustand der Platten auf dem Host im Blick. Reichst du den ganzen Platten-Controller als PCI-Gerät durch, bekommt die Box die echten Platten; das ist nicht getestet.
- **Temperaturen und schlafende Platten** sind aus demselben Grund Sache des Hosts.
- **Starten und Ausschalten**: Fahr die Box über ihren Desktop oder mit dem Befehl des Hosts zum Herunterfahren herunter, bevor du den Host neu startest.
- **Snapshots des Hosts** enthalten durchgereichte Platten nicht. Die Systemplatte zurückzudrehen, während die Pools bleiben, wie sie sind, ist nicht getestet; nimm dafür das Zurückrollen in den [Systemupdates](/de/docs/install/updates/) und ein [Konfigurationsbackup](/de/docs/admin/backup/).
