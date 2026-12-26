---
title: 'The Backup app'
description: 'What the Backup app does, which kind of backup you need, the first backup in a few minutes, and how to know that it works.'
status: ready
audience: admin
since: '1.4.0'
sidebar:
  order: 3
---

The **Backup** app copies your files and apps to a place outside the box and brings them back when something goes wrong. Disks break, people delete the wrong folder, and malware encrypts files: a mirror of disks or a snapshot inside the box does not help against all of that, a backup on another device does. The app is for administrators.

![The Backup app on its Overview: four tiles, a calendar of the runs, what runs now, what needs attention and a chart of the data](../../../../../assets/screenshots/backup-overview.webp)

_The Overview shows whether everything is fine._

## The first backup

1. Open **Backup** from the Pithyx menu and choose **Add backup**, then **Back up folders and apps of this box**.
2. **Where should your backup go?** A folder on another NAS or a PC, storage you rent, a second Pithyx box, or your own server. Enter the address, the user and the password.
3. **What do you want to back up?** Tick what you do not want to lose, then the apps.
4. **When should the box back up?** Every night is a good choice.
5. Choose **Create and start the backup**. The box shows a **key**. Save it outside the box, for example in a password manager or printed on paper: the backup is encrypted, and without the key nobody can read it, not even you.

From now on the box does it by itself and tells you only when something is wrong. More about each step: [Box backups](/docs/apps/backup/box-backups/).

## Which kind of backup?

| You want to                                                       | Use                                                                                           |
| ----------------------------------------------------------------- | --------------------------------------------------------------------------------------------- |
| keep the folders and apps of this box safe, with earlier versions | a [box backup](/docs/apps/backup/box-backups/), the usual choice                              |
| have a plain copy on a server that you can open without Pithyx    | a [mirror](/docs/apps/backup/mirrors/), best next to a box backup, because it has no versions |
| collect the files of a Linux server on this box                   | a [server backup](/docs/apps/backup/servers/)                                                 |
| save users, rights and settings of the box                        | the [configuration backup](/docs/admin/backup/) in Settings                                   |

A good setup for a home: one box backup to a device in the house, because it is fast, a second one to a place outside, because it survives a fire or a theft, and a configuration backup after you changed something. Each box backup has its own place, schedule and key.

## Getting something back

**Restore** in the app opens a version as folders you browse. Tick what you need and put it back where it was or next to it. It also searches all versions by name when you do not know when a file disappeared. If the whole box is gone, install Pithyx on a new one and open the backup there with its key. All of this is on [Restore](/docs/apps/backup/restore/).

## How you know that it works

- The [Overview](/docs/apps/backup/overview/) shows every day in a calendar, and **Needs attention** lists each problem with the button that helps.
- The box tells administrators when a backup fails, skips files or has not succeeded for too long, also by email or push if you set that up under [Notifications](/docs/admin/notifications/).
- Once a month the box restores a new box backup for a test and compares it with your files ([Restore test](/docs/apps/backup/box-backups/#restore-test)).
- When a backup is damaged where it is stored, **Repair** heals it from the files on the box ([Damage and repair](/docs/apps/backup/box-backups/#damage-and-repair)).
- When the other device is off or the connection breaks, the box [tries again](/docs/apps/backup/box-backups/#when-a-run-is-missed-or-fails).

## What it does not do yet

- Disks you plug in over USB and object storage (S3) are not targets yet.
- A backup is one copy. When the device that holds it is lost, so is the backup, so keep a second one of what matters most.
- Whoever takes over the box as an administrator can also reach the places it backs up to. A device that makes its own snapshots or copies of the backup folder protects against that.

## Every page of the app

- [Overview](/docs/apps/backup/overview/) and [Activity](/docs/apps/backup/activity/): what happened, what runs and what needs you.
- [Box backups](/docs/apps/backup/box-backups/), [Targets](/docs/apps/backup/targets/) and [Mirrors](/docs/apps/backup/mirrors/): from this box to another place.
- [Server backups](/docs/apps/backup/servers/): from a Linux server onto this box.
- [Restore](/docs/apps/backup/restore/): getting files, folders and apps back.
