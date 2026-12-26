---
title: 'Moving from another NAS'
description: 'Move your files from an old NAS to a Pithyx box step by step: what comes along, two ways to copy, what to check and what to do with the old device.'
status: ready
audience: admin
sidebar:
  order: 8
---

Pithyx does not import another system. You set up the new box, copy the files over the network and use the old NAS on until everything is there and checked. This page shows how to do that without a moment in which your files exist only once.

:::danger[Do not move the disks]
The disks of another NAS system usually cannot be read by Pithyx, and creating a pool on them erases them. Build the box with other disks and leave the old NAS as it is until you are done. The one exception are disks with a ZFS pool: those can be [imported](/docs/admin/storage/#importing-and-exporting), first read-only.
:::

## What comes along

| From the old NAS                      | On the Pithyx box                                                      |
| ------------------------------------- | ---------------------------------------------------------------------- |
| Files and folders with their dates    | Copied over the network                                                |
| Users, passwords, groups and rights   | Created anew, since passwords cannot be read from another system       |
| Snapshots and older versions of files | Stay on the old NAS                                                    |
| Apps, containers and their data       | Installed anew; move the data with the app's own export, if it has one |
| Backups made by the old NAS           | Can only be opened by the program that made them                       |

## 1. Set up the box

1. [Install Pithyx](/docs/install/installer/) and go through the [first setup](/docs/install/first-setup/).
2. Create a [pool](/docs/admin/storage/) with room for everything and some more. A mirror or RAID-Z keeps running when a disk fails.
3. Create the [users and groups](/docs/admin/users-and-groups/) and the [shared folders](/docs/admin/shared-folders/). Set the rights now, so the copied files get them.
4. Switch on SMB under [File services](/docs/admin/file-services/).

## 2. Copy the files

Start with one small folder and look at the result before you copy the rest. While you copy, nobody should change files on the old NAS, or run the copy a second time at the end.

### With a computer, over network drives

This works with every NAS. Connect the shared folder of the old NAS and the one of the Pithyx box as network drives ([Access files from other devices](/docs/user/file-access/)) and copy from one to the other. Sign in to the box as the user who should own the files. All data passes through the computer, so use a cable instead of Wi-Fi and keep the computer awake.

### Without a computer, with a server backup

If the old NAS offers SSH and has rsync with its helper `rrsync`, the box fetches the files itself: a [server backup](/docs/apps/backup/servers/) in the **Backup** app. It can run for days, goes on after an interruption, and the next run fetches only what changed since, so the last run before the switch is short.

1. Add the old NAS under **Servers** and create a server backup of its folders with **Owned by the box**.
2. When the last run is done, open the backup's folder in [Files](/docs/apps/files/) and copy the contents into your shared folders. That needs the room twice until you delete the server backup with **Also delete the folder and all its versions**.

If the test ends with [`backup.server.rsync_missing`](/docs/reference/errors/#backup.server.rsync_missing), the old NAS lacks one of the two; copy over network drives then.

## 3. Check

- Compare the number of files and the size of each folder on both sides.
- Open some files of every kind, also large and old ones.
- Sign in as another user and see whether they reach what they should and nothing else.
- Connect your computers and phones to the new box and use it for a while.

## 4. Back up, then retire the old NAS

Make a [box backup](/docs/apps/backup/) of the new box before you change anything on the old one. The old NAS is a good place for it: share an empty folder there and add it as a **Network folder**. Then the files are on two devices again, now with versions and tests, and the old NAS has a new job. Delete its old files only when the first backup succeeded and you no longer miss anything.

Pithyx is young. Until you know the box from everyday use, keep a second copy of what you cannot replace.
