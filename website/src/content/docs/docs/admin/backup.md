---
title: 'Backup and restore'
description: 'Save the configuration of the box in an encrypted file and restore it, and what the backup does not cover.'
status: ready
audience: admin
sidebar:
  order: 11
---

Settings > **Backup and restore** saves the configuration of the box (users, shared folders, file services, schedules and more) into one password-protected file and restores it later. It does not back up the files on your pools or the data of apps; the **Backup** app sends those to another device or rented storage on a schedule ([Box backups](/docs/apps/backup/box-backups/)). Configuration backups are manual: there is no schedule.

## Creating a backup

1. Open Settings > **Backup and restore** and choose "Create a backup".
2. Enter a backup password and repeat it. It must meet the normal password rules (at least 8 characters, not a well-known password).
3. Choose **Create and download**. The file is named `pithyx-config-<host>-<yyyyMMdd-HHmm>.pithyxbackup`.

:::caution[The password cannot be recovered]
Without the backup password the backup cannot be restored. Pithyx does not keep it and nobody can recover it. Keep it, and the file, somewhere other than this box.
:::

The file is encrypted with AES-256-GCM under a key derived from the password with Argon2id (64 MiB, 3 passes). The archive may be up to 16 MB and 256 MB unpacked ([`system.backup.too_large`](/docs/reference/errors/#system.backup.too_large)). It holds password hashes and keys, so protect it like a secret.

## What it holds

Categories you can choose when restoring:

- **Users and groups**: accounts, groups, passwords (also for SMB and SFTP), two-factor sign-in, passkeys, the recovery key, personal settings, desktop layouts, and the notification channels of the users and of the box.
- **Shared folders and file services**: shared folders with their rights and the SMB, SFTP, WebDAV and FTP settings.
- **Storage settings**: snapshot schedules (restore points), scrub and self-test schedules.
- **System settings**: language, formats, time zone, time servers, log retention, the UPS and the email server for notifications.
- **Certificates and keys**: the box's certificate authority and certificates, uploaded certificates of reverse proxy hosts, and the SSH host keys, when present.
- **Reverse proxy**: proxy hosts (with Basic Auth users as hashes), redirect hosts, streams, what unknown names get, the sign-in address and the Let's Encrypt account (its certificates come with **Certificates and keys**).
- **Apps**: the app registry, permissions, folder mappings, catalogs and the app pool, and the container projects with their rights and settings. The files and data of apps and projects stay on the pool, also a project's Compose file.
- **Backup app**: the [targets](/docs/apps/backup/targets/) of the Backup app with their SSH keys and confirmed host keys or, for network folders, their passwords, its [box backups](/docs/apps/backup/box-backups/) with their repository keys and runs, so a restored box reads its backups again, and its [servers and server backups](/docs/apps/backup/servers/) with their keys, host keys and versions. The data of server backups stays in their folders on the pool.

Not included: files on pools, app data, logs, Docker data, sessions, jobs, notifications and the kinds of app notifications users muted, the recycle bin index, and the network settings (cards are named differently on other hardware). The keys of encrypted pools in the key vault are never included either: after a reinstall, unlock each encrypted pool once with its key ([Encryption](/docs/admin/storage/#encryption)).

## Restoring

![Settings, Backup and restore, after Check backup: when and where the backup was made, its contents and the parts to restore](../../../../assets/screenshots/backup-checked.webp)

_Check backup shows what the file holds; nothing changes until you choose Restore._

1. Choose the file, enter its password and choose **Check backup**. Nothing changes yet.
2. The page shows "This backup holds": when it was created, from which host, the Pithyx version and counts of users, groups and shared folders.
3. Under "What to restore", tick the parts, then choose **Restore…** and **Restore now**.

A checked backup waits 15 minutes ([`system.backup.restore_expired`](/docs/reference/errors/#system.backup.restore_expired)). Each part you choose replaces the current one completely; files on your pools stay untouched; Pithyx restarts afterwards. When you restore only the backups or only the shared folders, each backup finds its shared folders by name; one that is not there fails the backup's next run as missing. Restoring users signs everybody out, including you; sign in with an account and password from the backup. Before the restore the database is copied to `pithyx.db.pre-restore-<time>.bak` next to it. If the restore fails, nothing is changed. Some steps (Linux accounts, passwords for SFTP, SSH and SMB, time zone, certificates, SSH host keys) can report problems; the Log Center has the details.

A backup made by a newer Pithyx cannot be restored ([`system.backup.too_new`](/docs/reference/errors/#system.backup.too_new)); a wrong password gives [`system.backup.password_wrong`](/docs/reference/errors/#system.backup.password_wrong). Restoring works from Settings on a box that finished first setup; it is not part of the setup itself.

After new disks the shared folders and homes are known again but empty pools do not have them. A box backup brings them back: [With the configuration backup](/docs/apps/backup/restore/#with-the-configuration-backup).
