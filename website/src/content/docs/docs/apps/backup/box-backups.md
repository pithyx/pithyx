---
title: 'Box backups'
description: 'Back up shared folders, homes and the data of apps from this box on a schedule to a backup target, with versions, retention and integrity checks, with restic over SFTP or into a network folder.'
status: ready
audience: admin
since: '1.4.0'
sidebar:
  order: 5
---

A **box backup** in the **Backup** app sends folders of shared folders and homes, and the data of [apps](#apps), from this box to a [backup target](/docs/apps/backup/targets/) on a schedule. Each run first takes a ZFS snapshot, so a backup shows one moment even while people keep working, and saves a new version into the backup's own repository on the target with [restic](https://restic.net/), over SFTP or into a network folder (SMB). Older versions are thinned out by the retention, and an integrity check reads the repository back on a schedule of its own. Box backups are for administrators; the box reports failed, incomplete and overdue backups to them.

The app opens on its [Overview](/docs/apps/backup/overview/). Its navigation sorts backups by their direction: **From this box** holds the box backups and their targets, and every box backup carries the tag **From this box**. A [mirror](/docs/apps/backup/mirrors/) keeps one plain copy on the target instead of versions. Backups of Linux servers onto this box are under **Onto this box**: [Server backups](/docs/apps/backup/servers/). What runs now and every run so far are in [Activity](/docs/apps/backup/activity/).

![The Backup app, Box backups: a table of three backups with their route, last and next run, size and the last 14 days, one selected with its details and recent runs](../../../../../assets/screenshots/backup-jobs.webp)

_Box backups lists every backup with where it goes, its last and next run, the size of its last version and a bar per day; the selected one shows its details on the right._

## The list

**Box backups** is a table with one row per backup:

- **Name**, with the kind below: **Versioned**, or **Mirror** for a [mirror](/docs/apps/backup/mirrors/).
- **From → to**: the folders and apps, or the first of them, and the target.
- **Last run**: its state (**Backed up**, **Backed up with warnings**, **Failed**, **Overdue**, **Backing up** and others) and when it started.
- **Next run**, with the schedule below, or **Runs only by hand**.
- **Size**: the size of the last version.
- **Last 14 days**: a bar per day, green for a backup without problems, orange for warnings, red for a failure and grey for a day without a backup. A screen reader reads the counts instead.

Selecting a row opens its details on the right: the progress of a running backup, the error of a failed run or check, the schedule, the next run, the last successful backup, the integrity check, the repository, the folders and apps, and **Recent runs**. The toolbar acts on the selected backup: **Open**, **Back up now** (or **Cancel** while it runs), **Restore**, **Edit** and **Delete**. **Restore** opens the newest version on the [Restore](/docs/apps/backup/restore/) page. **Open**, a double click or Enter on a row opens the backup's own page.

## The page of a backup

A backup's page shows its name, the tag **From this box** and its state in the title, the path back to **Box backups** and its route. The toolbar has **Back up now** (or **Cancel**), **Check now**, **Test restore**, **Restore**, **Edit**, **Delete** and **Key**, and the page has these tabs:

- **Overview**: the progress of a running backup, the error of a failed run or check, schedule, next run, last backup, integrity check, repository, folders and apps, and the recent runs.
- **Versions**: every version in the repository (see below).
- **Schedule and retention**: when it backs up, the next run, the versions it keeps, the integrity check and when it counts as overdue.
- **Folders and apps**: the folders and apps it backs up and its excludes.
- **Settings**: target, repository, whether it runs on schedule and the bandwidth limits.
- **Runs**: its runs and checks.

**Edit** on the tabs opens the same dialog as in the list.

![The page of the backup Documents on its Versions tab: a chart of the size and the added data per version, the versions with the reasons they are kept, and the newest selected with its changes](../../../../../assets/screenshots/backup-job-versions.webp)

_The Versions tab: what each version added and its size, why the retention keeps it, and what changed in the newest one._

### Versions

**Versions** lists every version in the backup's repository, newest first, with its time, files, size, the data it added to the repository and **Kept as**: why the retention keeps it (**Latest**, **Hourly**, **Daily**, **Weekly**, **Monthly**, **Yearly**), **Protected**, and **Restore tested** once a [restore test](#restore-test) brought the whole version back. The chart above shows the data each version added as bars and its size as a line. Selecting a version shows its numbers on the right; for the newest one also how many files are new, changed and deleted against the version before, with up to 100 of them.

The box stores the versions after every run and after every change of a version, so the list shows the repository as the box last saw it and reading it never contacts the target. A version deleted outside the box disappears after the next run.

**Protect from deletion** keeps a version whatever the retention says, for example the state before a large clean-up; **Release protection** hands it back to the retention. Protecting adds restic's tag `pithyx-protected` to the version, which every later retention keeps (`--keep-tag`). It is refused while a run or check goes on ([`backup.job.busy`](/docs/reference/errors/#backup.job.busy)), and a version the retention removed meanwhile answers [`backup.version.not_found`](/docs/reference/errors/#backup.version.not_found). Both are recorded in the Log Center's source **audit**.

**Browse and restore** on a version opens it in [Restore](/docs/apps/backup/restore/).

## Adding a box backup

**Add box backup** on **Box backups**, or **Add backup** on the Overview with **Back up folders and apps of this box**, asks up to four questions:

![The guide of a new box backup, first question: a target the box has, a network folder, rented storage, a second Pithyx box or your own server, with the address, user and password](../../../../../assets/screenshots/backup-guide.webp)

1. **Where to?** Pick a target the box has, or a new place: a [network folder](/docs/apps/backup/targets/#a-network-folder-smb) of another NAS or PC, rented storage, a second Pithyx box or your own server. For a new place, enter its address, the user and the password there and choose **Connect**. A network folder is ready then. For a server the box shows its fingerprint; confirm it with **This is my server**. The box then signs in once, sets up its own access and tests it ([Targets](/docs/apps/backup/targets/)). The box keeps the password of a network folder, because it needs it for every run; the password of a server it does not store.
2. **What?** Tick shared folders and home folders. Each shows what its files take.
3. **Apps?** Tick the [apps](#apps) whose data comes along. The box asks this only when apps are installed.
4. **When?** Every night, every week, every hour, or **Another time**: at a time of the day, week or month, or a cron expression with five fields (minute, hour, day of the month, month, day of the week), in the box's time zone. Change the name if you like, check the summary and choose **Create and start the backup**.

The box makes an encrypted repository at the place, starts the first backup and shows the repository's key (see below). For rented storage the box tries port 23 first and then 22. For any other port, add the [target](/docs/apps/backup/targets/) first and pick it here.

**More settings** in the last step opens the full dialog with your answers, for everything else: a folder inside a shared folder, [Mirror](/docs/apps/backup/mirrors/) instead of versions, the **Versions to keep** and the settings below.

A new box backup backs up every day at 02:00, keeps 7 daily, 4 weekly and 12 monthly versions, checks the repository every Sunday at 05:00, reading 5 percent of the data, and tests on the first of every month at 06:00 with up to 50 GB [whether it can be restored](#restore-test).

Only folders on a pool can be backed up, since every run starts from a snapshot ([`backup.source.unsupported`](/docs/reference/errors/#backup.source.unsupported)). A folder whose pool is missing or locked fails the run with [`backup.source.unavailable`](/docs/reference/errors/#backup.source.unavailable). So does a shared folder that was deleted; a new one with the same name does not take its place, so choose it again under **Folders**.

The target and the repository of a box backup stay as they are; for another target or repository, add a new box backup. Everything else can be changed with **Edit**.

## Apps

A box backup with versions can hold the data of installed apps, next to folders or alone. Per app it saves:

- the app's files and databases (its folder in [Apps](/docs/admin/shared-folders/#the-apps-folder)),
- what the app remembers for each user, such as settings.

The program itself is not saved, since the Store installs it again, and neither is what the app's developer marked as rebuildable, such as thumbnails. Folders of shared folders that an app uses belong to those shared folders: tick them under **What?**.

A run saves the app at one moment, while it keeps running. An app whose developer asked for it stops while the snapshot is taken, for a few seconds, and then starts again. A run waits up to 30 minutes for an install, update or restore of the app to end.

**Excludes** apply to the folders, never to the apps, so a pattern such as `*.db` cannot damage an app's data. An app you uninstall with its data leaves the runs; its older versions stay. [Mirrors](/docs/apps/backup/mirrors/) hold no apps, because a plain copy of a running database cannot be trusted.

[Restoring an app](/docs/apps/backup/restore/#apps) puts its whole state back.

## The repository key

:::caution[Store the key outside the box]
Each repository is encrypted with a random key. The box shows it once, right after **Create**: copy it or download it as a text file and keep it somewhere other than this box. Without the key nobody can read the backups, also not after a reinstall. The dialog closes only after you tick **I stored the key outside the box**.
:::

**Key** on the backup's page shows the key again, for example when the copy got lost. It asks for your password and, with two-factor sign-in on, a code from your authenticator app; wrong answers count like failed sign-ins. Every time the key is shown is recorded in the Log Center's source **audit**, without the key.

The box keeps the key itself to run the backup, and it goes into the part **Backup app** of the [configuration backup](/docs/admin/backup/), never into a [support bundle](/docs/apps/log-center/).

To restore from a repository that already exists, for example after a reinstall, use [**Open an existing backup**](/docs/apps/backup/restore/#backups-of-another-box) on **Restore**. To connect one and go on backing up into it at once, open **More settings** in the guide, tick **Use an existing repository** and paste its key. The box then checks that a repository is in that folder ([`backup.repository.not_found`](/docs/reference/errors/#backup.repository.not_found)) and that the key opens it ([`backup.repository.wrong_key`](/docs/reference/errors/#backup.repository.wrong_key)). A new box backup refuses a folder that already holds a repository ([`backup.repository.exists`](/docs/reference/errors/#backup.repository.exists)).

## What a run saves

A run takes a ZFS snapshot of every dataset the folders are on and lets restic read the snapshot in place of the live folder. The repository stores the folders and apps under their paths on the box, with owners, permissions, ACLs and modification times. Datasets below the folders, such as the folder of a [server backup](/docs/apps/backup/servers/) in a shared folder, are saved with them; if one of them should be mounted and is not, for example because it is locked, the run fails instead of saving an empty folder ([`backup.source.unavailable`](/docs/reference/errors/#backup.source.unavailable)). The snapshots exist only while the run lasts and are dropped when it ends. Each run backs up into the backup's repository as a new version; restic saves only what changed since the last one.

Runs and checks are tasks of the box: they show their progress in the backup's details, in [Activity](/docs/apps/backup/activity/) and in the box's task list, run one at a time per backup and can be cancelled with **Cancel**. **Back up now** and **Check now** start one at once.

## When a run is missed or fails

- **The box was off** at the scheduled time: the missed backup, check or restore test runs about ten minutes after the start, so encrypted pools and the network have time to come up. However many times were missed, it runs once.
- **The target did not answer**, the connection broke off, another program held the repository, or the pool with the folders was not there: the box tries the scheduled backup again after 15 minutes, then after 30 minutes, 1 hour, 2 hours and from then on every 4 hours, until it succeeds or the next scheduled time comes. The same goes for a run a restart of the box cut off. The backup shows the time of the next try as its next run, and you are told about the failure once per scheduled time, not for every try.
- **Anything else**, such as a refused password, a changed host key or a full target, needs you, so the box reports it and waits for the next scheduled time. A run you started with **Back up now** is not tried again either.

[Server backups](/docs/apps/backup/servers/) and [mirrors](/docs/apps/backup/mirrors/) work the same way.

The run's state:

- **Succeeded**: every file was saved.
- **Warnings**: a new version was saved, but some files could not be read (restic's exit code 3), removing old versions failed, or the backup is [damaged on the target](#damage-and-repair). The run's details in [Activity](/docs/apps/backup/activity/#files-not-backed-up) name the files.
- **Failed**: no new version was saved. The details name the reason, for example [`backup.target.unreachable`](/docs/reference/errors/#backup.target.unreachable), [`backup.repository.locked`](/docs/reference/errors/#backup.repository.locked) or [`backup.run.failed`](/docs/reference/errors/#backup.run.failed). A lock that an interrupted run left in the repository is removed by the box itself; `backup.repository.locked` means that another program is using the repository.
- **Cancelled**: an administrator cancelled it.
- **Interrupted**: the box restarted during the run.

**Recent runs** in the details lists the last runs and checks with their state, kind and duration; [Activity](/docs/apps/backup/activity/) has every run with its numbers.

## Versions to keep

After every successful backup the box applies the retention: it keeps the latest versions, then one version per hour, day, week, month and year for as many of each as you set, and removes the others from the repository to free their space (`restic forget --prune`). All values at 0 keep every version. A protected version is always kept (see [Versions](#versions)). In a repository that already existed, only the versions this app made count; versions of another computer or program stay until you remove them there.

## Restore test

A backup is only worth something when it can be restored. **Test restore** on a backup's page proves it, and new backups do it on a schedule as well: the box downloads the newest version from the target, restores it into a private folder on the pool, compares it byte by byte with the originals and removes it again. It starts with nothing but the key and the target, as you would after losing the box, and never uses what the box still remembers of the backup.

The backup's page then says how many files came back and how many were the same as the originals; the others changed on the box since the backup, so they are only restored. When the whole version came back, it carries **Restore tested** under **Versions**. When a file does not come back as it was, the test fails with [`backup.test.failed`](/docs/reference/errors/#backup.test.failed), names the files under **Runs** and in [Activity](/docs/apps/backup/activity/), and the administrators get the event **Restore test failed**.

- **At most per test, in GB** limits what one test downloads. The next one goes on where it stopped, so a large backup is tested bit by bit. A single file larger than the limit is left out, and the result says so; 0 tests the whole backup every time.
- The test needs some free room on the pool of the backup's first folder. It restores in portions of at most a quarter of what is free; a single file larger than that is read and compared without storing it.
- Your files are only read. The test's folder is on the dataset `<pool>/pithyx/backup-test` and gone afterwards.

## Integrity check

**Check the repository on a schedule** runs `restic check` on its own schedule. It is quicker than a restore test, because it does not restore anything. **Data to read back, in percent** reads that share of the data from the target each time, a different part on every check; 0 checks only the structure of the repository. A failed check is its own event ([`backup.check.failed`](/docs/reference/errors/#backup.check.failed)).

## Damage and repair

Storage can fail on the other side as well: a bit flips, a file is cut off or deleted. The box notices when a check, a restore test, a restore or a backup meets it. The backup is then **Damaged**, the [Overview](/docs/apps/backup/overview/) lists it under **Needs attention**, and every further backup ends with the warning [`backup.repository.damaged`](/docs/reference/errors/#backup.repository.damaged), since new versions build on the data of the old ones.

**Repair** heals it as far as possible:

1. If the repository's configuration or key file is damaged or gone, the box puts them back. It keeps a copy of both after the first backup; without them nobody could open the repository, not even with the key.
2. It reads the whole backup from the target once, which takes a while for a large one, and removes what is damaged.
3. It backs up again. The box sends the missing data from the originals, and that heals the older versions too, because versions share the data of unchanged files.

A file that changed or was deleted on the box since cannot be healed in the older versions. The repair takes such files out of the versions that miss them, because a single missing piece would keep `restic` from restoring the whole version and from cleaning up the target. It then ends with the warning [`backup.repair.incomplete`](/docs/reference/errors/#backup.repair.incomplete), and **Activity** lists the files in the details of the run. The backup is intact again: the newest version is complete, and everything else in the older ones can be restored. The box only takes files out when it could read the whole backup; if the connection breaks off, the versions stay as they are and you can repair again.

## More settings

- **Repository folder**, for a new backup: the folder below the target's folder that holds this backup's repository; it follows the name until you change it. **Use an existing repository** connects to one that is already there.
- **Integrity check**: when the repository is checked and how much of the data is read back (see above).
- **Restore test**: when the backup is restored for a test, and at most how much each time (see above).
- **Upload limit in KiB/s** and **Download limit in KiB/s**: limit the bandwidth restic uses towards the target; 0 for no limit.
- **Report as overdue after hours**: how long the backup may go without a successful backup before it is reported. Empty means three times the time between two scheduled runs, at least two days.
- **Excludes**: one restic pattern per line, for example `*.tmp` or `**/cache`, up to 100. They apply to the folders, not to the apps.

restic keeps a cache of the repository's index on the pool of the backup's first folder, in the dataset `<pool>/pithyx/backup-cache`, so nothing of it lands on the system disk.

## Events

The box reports these to its administrators, on the desktop and on the channels chosen in Settings > **Notifications** > **Events** (group **Backups**):

- **Backup failed**: a run saved nothing.
- **Backup skipped files**: a run ended with warnings.
- **Backup overdue**: no successful backup within the overdue time.
- **Backup check failed**: an integrity check failed.
- **Restore test failed**: a file did not come back as it was, or the test could not finish.
- **Backup target's host key changed**: the target's server answered with another host key ([Backup targets](/docs/apps/backup/targets/#when-the-host-key-changes)).

## Deleting a box backup

**Delete** removes the backup, its runs, its versions, its key and restic's cache of its repository from the box. The repository stays on the target; without the key nobody can read it. A running backup cannot be deleted ([`backup.job.busy`](/docs/reference/errors/#backup.job.busy)); cancel the run first.

## Restoring

Files, folders and apps come back from any version in [Restore](/docs/apps/backup/restore/), which also says how to open a repository with plain restic when the box is gone.
