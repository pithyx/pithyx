---
title: 'Restoring from a backup'
description: 'Browse the versions of a box backup or server backup, download files and folders from them, and restore them where they were or into another folder, with their owners, permissions and times.'
status: ready
audience: admin
since: '1.4.0'
sidebar:
  order: 6
---

**Restore** in the **Backup** app opens the versions of a [box backup](/docs/apps/backup/box-backups/) or a [server backup](/docs/apps/backup/servers/), shows their folders and files, and brings files and folders back onto the box: where they were, or into another folder. It is under **Overview** in the app's navigation; **Browse and restore** on a version of a backup's page opens the same page on that version. Restoring is for administrators.

![The Backup app, Restore: the backup Documents and one of its versions, a timeline of the versions, the folder Documents/Taxes/2025 with new and changed files marked, and the selected file's versions on the right](../../../../../assets/screenshots/backup-restore.webp)

_Restore shows a folder as it was in the chosen version; the file selected on the right shows its versions, and the bar at the bottom restores what is ticked._

## Choosing a version

The toolbar picks the backup and its version; **Older version** and **Newer version** step through the versions, and the timeline below shows each version at its time, protected ones marked. The versions are the ones the box stored after its last run ([Versions](/docs/apps/backup/box-backups/#versions)).

The box reads a version by mounting the backup's repository read-only. The first folder of a backup takes a moment, since restic reads the repository's index from the target; after that every folder opens from the mount. The mount ends ten minutes after the last read, and before a run, a check or a change of protection of that backup; the page then opens it again by itself. A version newer than the mount also opens it again.

## Browsing

At the top a version shows the folders it holds, named after the shared folder or home and the path below it, as they are named now. A double click or Enter opens a folder; **Up one folder** and the path go back. Entries that are new against the version before are marked **new**, changed ones (by size or time) **changed**; the oldest version has no marks.

Selecting one entry shows it in the pane on the right: its owner, permissions and time in the shown version, and its versions: the one on the box now and each version of the backup, with its size and time, or **not there**. A click on a version opens it. **Download this version** downloads a file, or a folder as a zip of its files and folders (symbolic links and devices are left out). **Put next to the current one** restores it with **Keep both** where it was.

An image, a PDF or a text file also shows a preview, read from the version. A text shows its first megabyte; an image or a PDF above 20 MB is not previewed, because the target may be slow, and neither is any other kind of file. Web pages show as their source text and never run.

## Searching all versions

**Search all versions** in the toolbar finds files and folders of a box backup by name, in every version at once: where a file was, in how many versions it is, and since when it is gone. Every word has to be in the name, whatever its case. A double click opens the folder in the newest version that has the file, with the file selected, ready to restore.

After each run the box adds the names of the new version to an index beside the backup's cache on the pool, so a search needs no connection to the target. A backup from before this feature is read in once at its next run; until then the page says that files may be missing. The index holds names only, leaves with the backup and is part of no support bundle. Server backups have no search; their newest state is in Files and its search.

## Restoring

Tick files and folders (the selection stays while you switch versions, for entries that are in the new one), then choose **Restore…** in the bar at the bottom:

- **Where to**: **Where it was** puts each entry back into its folder, and folders above it that are gone are made again. **Into another folder** puts each entry under its name into a folder of a shared folder or home you pick.
- **When a file is already there**: **Keep both** puts the restored file next to it as `<name> (version yyyy-MM-dd HH.mm UTC)<extension>`, the way [previous versions](/docs/apps/files/#previous-versions) in Files are restored, and leaves a file with the same size and time as the one there alone, since nothing changed, and so it does with a symbolic link that has the same target; **Replace it** puts the restored file in its place; **Leave it** keeps the file in place and leaves the restored one out. A folder that is already there is merged with the restored one, and a folder never replaces a file or the other way round: both are kept.

A file whose data is damaged in the backup never takes the place of a good one: what could be read of it goes beside the others as `<name> (damaged) (version ...)<extension>`, whatever you chose above, and the restore ends with [`backup.restore.failed`](/docs/reference/errors/#backup.restore.failed) and the names of the files. A file whose data is gone from the target altogether is left out and named the same way. The rest is restored. [Repair](/docs/apps/backup/box-backups/#damage-and-repair) the backup, or take the file from an older version.

Files come back with their owner, group, permissions, ACLs and times. What this box backed up itself and you restore to **Where it was** is exactly as it was, also a file that had the rights of another folder of the box, for example because it was moved there over SSH. When files go into another shared folder or home than the one they came from, come from another box, or have only the rights of a shared folder that no longer exists, they get the owner and the rights of the folder they go into instead, so its users can open them. The box counts a backup you opened with its key as one of another box, until it makes new versions in it itself. A file with several names (hard links) stays one file when all its names are restored together; when only some of them are, those become a file of their own, because a restore does not touch what you did not pick. A restore is a task of the box: its progress is in the task list and on the page, and at the end the page says how many entries it restored, replaced, kept next to one and left out. A restore waits while a run or check of the same backup goes on ([`backup.job.busy`](/docs/reference/errors/#backup.job.busy)).

The box restores into a hidden folder `.pithyx-restore-<number>` in the folder the entries go to (back where they were: in the shared folder) and moves them from there, so a restore needs space there for what it restores. A shared folder or home that was deleted in Pithyx cannot take the entries back where they were ([`backup.restore.failed`](/docs/reference/errors/#backup.restore.failed) with the reason place); restore them into another folder instead.

Every restore and download is recorded in the Log Center's source **audit**, and so is every previewed file, once for as long as you keep looking at it.

## Apps

At the top a version also shows the [apps](/docs/apps/backup/box-backups/#apps) it holds. Tick an app and restore it **Where it was**, and it has the state of that version again: its files, its databases and what it remembers for each user. What it saved since is replaced, since an app's files belong together; the question about files already there does not come up.

The app stops for the restore and starts again with the restored data. If it does not start with it, or a file of it is damaged in the backup, the app keeps or gets back the data it had, and the restore ends with [`backup.restore.failed`](/docs/reference/errors/#backup.restore.failed) and the reason. A power cut in the middle also leaves the app with the data from before.

A single file or folder of an app cannot go back into it ([`backup.app.partial`](/docs/reference/errors/#backup.app.partial)); restore it **into another folder** to look at it or take something out of it.

The app has to be installed, since the backup holds its data and not its program ([`backup.app.not_installed`](/docs/reference/errors/#backup.app.not_installed)). On a new box, install it in the Store first and then restore it. Install the version the backup was made with or a newer one: an older app may not understand newer data. Users are matched by their name, so what an app remembers for somebody comes back when that user exists.

## Server backups

The versions of a server backup are ZFS snapshots on this box, so they open at once, without a connection. At the top a version shows the backup's folder with the server's paths, and owners appear as the server's numbers.

The restore dialog offers three places:

- **Back onto the server** puts each entry where it came from. Enter a user who may write there and the password; the box uses it for this restore only and does not store it, since its own key can only read on the server. A file that is replaced stays beside the restored one with `.before-restore-<time>` behind its name, folders are merged and nothing is deleted. A file the user may not write is left as it is, and the page says how many there were ([`backup.restore.failed`](/docs/reference/errors/#backup.restore.failed)). System files such as those in `/etc` need `root`, which many servers do not let in with a password; restore those into another folder and copy them there yourself.
- **Into the backup's folder on this box** puts the entries back where the backup keeps them. The next run then brings back the server's version of a file that differs and, if the backup removes what the server removed, removes files the server does not have.
- **Into another folder** keeps restored files on this box for good. There, setuid and setgid bits and file capabilities a server set are left out, so nothing from the server runs with more rights on the box.

## Backups of another box

**Open an existing backup** opens a box backup that is on a target already: of a box that broke, of this one before you installed it again, or of your other box.

1. **Where?** Pick a target the box has, or set the place up with its user and password, as for a [new box backup](/docs/apps/backup/box-backups/).
2. **Which backup?** The box looks through the target's folder, two folders deep, and lists the backups it finds with their number of versions. Pick one and enter its key, the one the old box showed when it made the backup.

The page then shows its versions, and you restore as usual. Folders this box does not know appear with their path on the old box, such as `tank/photos`, and can only go **into another folder**; when a shared folder is at the same path again, **Where it was** works too. Opening a backup changes nothing in its versions, and it never runs by itself: under **Box backups** it says **Opened to restore from it**. To go on backing up into it, for example on the box you installed again, add folders to it under **Edit** and switch it on.

### With the configuration backup

If you also have a [configuration backup](/docs/admin/backup/) of the old box, you need no key:

1. Install Pithyx, and make a pool **with the same name** as before.
2. Restore the configuration backup. Users, rights, shared folders and the box's backups with their keys are back, but the folders say that their pool is not connected, because the new pool does not have them.
3. Under **Restore**, open the newest version, tick every folder and restore it **Where it was**. The box makes the missing folders on the new pool again, with their rights, and fills them.
4. Apps are listed in the Store with **Files gone**. Open each one and choose **Install again** (or **Update from file** for an app from a file); it keeps its rights and mapped folders. Then restore the apps **Where it was**, the same way.

Until a folder is restored, the runs of its backup fail with [`backup.source.unavailable`](/docs/reference/errors/#backup.source.unavailable), and its old versions stay. With a pool of another name, restore into a new shared folder instead ([`fs.share.unavailable`](/docs/reference/errors/#fs.share.unavailable) otherwise).

Mirrors hold plain files, so they need no opening: read them on the target.

## Without the box

Every repository is a plain restic repository. If the box is gone, restic opens it with its key from any machine that reaches the target over SFTP with an SSH key of its own, for example `restic -r sftp:<user>@<server>:<folder>/<repository> restore latest --target <folder>`. When the server uses another SSH port, such as 23 for some rented storage, write `sftp://<user>@<server>:23/<folder>/<repository>` instead. For a network folder, connect it on that machine and give restic its path, for example `restic -r <drive or mount>/<folder>/<repository> restore latest --target <folder>`. The key is under **Key** on the backup's page.
