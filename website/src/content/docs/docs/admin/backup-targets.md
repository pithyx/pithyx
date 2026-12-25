---
title: 'Backup targets'
description: 'Set up the places backups go to in the Backup app: servers reached over SSH, with their own key and a confirmed host key, and network folders (SMB) of another NAS or PC.'
status: ready
audience: admin
since: '1.4.0'
sidebar:
  order: 11
---

The **Backup** app, for administrators, sends copies of your files to other machines. The **targets** are the places backups go to. There are two kinds:

- a **server over SSH (SFTP)**, for example a storage box you rent, another Linux server or a second Pithyx box
- a **[network folder](#a-network-folder-smb) (SMB)** that another NAS, a PC or a router shares in your network

[Box backups](/docs/admin/backup-jobs/) send folders and apps to a target on a schedule. A server over SSH can do more: a [mirror](/docs/admin/backup-mirrors/) needs one, and the box stores no password for it.

## Adding a server

1. Open **Backup** from the Pithyx menu, choose **Add target** and leave **Server over SSH (SFTP)** selected.
2. Enter a name, the server (host name or IP address), the SSH port (22 when left empty; some storage providers use 23), the user and the folder on the server. The folder is relative to the user's login folder, or starts with `/`; leave it empty for the login folder.
3. Enter the user's **Password** on the server. The box needs it only this once.
4. Choose **Next**. The box shows the fingerprint that identifies the server. If your provider shows one, compare them; on the server itself, `ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub` prints it. Choose **This is my server** only if you trust it: the password goes to this server.
5. The box signs in once, adds its own key to the file `.ssh/authorized_keys` of the user (keys already there stay) and tests the connection. A wrong password saves nothing and says so ([`backup.target.password_refused`](/docs/reference/errors/#backup.target.password_refused)).

Without a password, for a server that takes none, leave the field empty: the last step then shows the target's public key. Add that line to `.ssh/authorized_keys` on the server yourself and choose **Test connection**. A target whose key the server refuses offers **Set up with the password** on its card, for example after the server was reinstalled.

The box stores no password for a server: after the setup it signs in only with the target's key. Each target has a key of its own, so removing one line from a server's `authorized_keys` locks out exactly one target.

## A second Pithyx box

Another Pithyx box, at a friend's or in another room, is a target as well. On that box:

1. Under Settings > **Users and groups** add a user for the backups and give it the right for SFTP. The user needs no other rights.
2. Under Settings > **File services** switch on **Offer shared folders over SFTP**.

Then add the target on this box with that user and its password. The box finds the user's home folder by itself and puts the backups there; a quota on that home limits how much room they may take. If the two boxes are not in the same network, the SSH port of the other one has to be reachable, for example over a VPN. A [mirror](/docs/admin/backup-mirrors/) needs more: a user who may sign in over SSH with a shell.

## A network folder (SMB)

A shared folder of another NAS, a PC or a router is a target too. On that device, share a folder and give a user the right to write to it, best a user of its own for the backups who can open nothing else. Then on the box:

1. Choose **Add target** and **Network folder (SMB)**.
2. Enter a name and the **Address of the network folder**, as you would type it into a file manager: `\\nas\backup`, or `\\nas\backup\pithyx` for a folder in it, which the box creates if it is missing. `smb://nas/backup` works as well, and `smb://nas:4450/backup` for another port than 445. If the box does not know the name of the device, use its IP address.
3. Enter the user (for a domain `DOMAIN\name`) and the **Password**, then choose **Connect**. The box opens the folder and writes a test file. It saves the target only when that works.

Good to know:

- **The box keeps the password**, because SMB needs it for every connection. It is never shown again, stays out of logs and support bundles, and is part of the [configuration backup](/docs/admin/backup/). The box sends it to no other server: a new address or user in **Edit** asks for it again. After you changed the password on the device, enter the new one in **Edit** or on the target's card.
- **Backups are encrypted** before they leave the box, so the other device sees only unreadable files. It can still delete them: whoever may write to the folder may destroy the backup.
- The device has to offer SMB 2.1 or newer; the box does not use the old SMB 1.
- Use it in your own network or over a VPN, never over the open internet. For a place outside, take a server over SSH.
- When the device restarts or the network drops for a short time, a running backup waits and goes on. When it stays away, the run fails with [`backup.target.unreachable`](/docs/reference/errors/#backup.target.unreachable).
- The box opens the network folder only while it works with it, and nobody else on the box can open it.
- [Mirrors](/docs/admin/backup-mirrors/) cannot use a network folder.

## Testing the connection

**Test connection** signs in, creates the folder if it is missing, writes a test file and removes it. The card shows the outcome as **Connected**, **Connection failed** or **Not tested**, with the time of the last test. A failed test names the reason:

- [`backup.target.unreachable`](/docs/reference/errors/#backup.target.unreachable): the name is unknown, the port is closed, there is no answer or no route.
- [`backup.target.auth_failed`](/docs/reference/errors/#backup.target.auth_failed): the server refused the key. Check that the public key is in the user's `authorized_keys` and that the user name is right.
- [`backup.target.password_refused`](/docs/reference/errors/#backup.target.password_refused): for a network folder, the user name or the password is wrong, or the user may not open the shared folder. Enter the right password on the card.
- [`backup.target.share_not_found`](/docs/reference/errors/#backup.target.share_not_found): the device shares no folder with this name.
- [`backup.target.not_writable`](/docs/reference/errors/#backup.target.not_writable): the box signed in, but the folder could not be made or no file could be written there.
- [`backup.target.host_key_changed`](/docs/reference/errors/#backup.target.host_key_changed): see below.

Changing the server, port, user, folder, password or host key clears the last test.

## When the host key changes

This is about servers over SSH; a network folder has no host key. The box connects only to the server whose host key you confirmed. If the server answers with another key, every connection stops with `backup.target.host_key_changed`. When a backup's run or check meets it, the administrators get the event **Backup target's host key changed**. That is expected after the server was reinstalled or moved to other hardware; otherwise someone may be posing as it. **Check new host key** on the target's card shows the confirmed fingerprint next to the ones the server offers now. Accept the new one only after you compared it with the fingerprint your provider shows.

Changing the server or the port of a target also asks you to confirm the new server's host key.

## Deleting a target

**Delete** removes the target and its key or password from the box. A target that box backups still use cannot be deleted ([`backup.target.in_use`](/docs/reference/errors/#backup.target.in_use)); delete those backups first. For a server over SSH, remove its public key from the server's `authorized_keys` as well; backups already on the server stay there.

## Configuration backup

Targets, their keys, their confirmed host keys and the passwords of network folders are in the part **Backup app** of the [configuration backup](/docs/admin/backup/). The private keys and passwords never go into a [support bundle](/docs/admin/logs-and-monitoring/).
