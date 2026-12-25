---
title: 'Backup targets'
description: 'Set up servers reached over SSH as targets for backups in the Backup app, with their own key and a confirmed host key.'
status: ready
audience: admin
since: '1.4.0'
sidebar:
  order: 11
---

The **Backup** app, for administrators, sends copies of your files to other machines. Its first part is the **targets**: the servers backups go to. A target is any server you can sign in to over SSH with SFTP, for example a storage box you rent or another Linux server. [Box backups](/docs/admin/backup-jobs/) send folders to a target on a schedule.

## Adding a target

1. Open **Backup** from the Pithyx menu and choose **Add target**.
2. Enter a name, the server (host name or IP address), the SSH port (22 when left empty; some storage providers use 23), the user and the folder on the server. The folder is relative to the user's login folder, or starts with `/`; leave it empty for the login folder.
3. Enter the user's **Password** on the server. The box needs it only this once.
4. Choose **Next**. The box shows the fingerprint that identifies the server. If your provider shows one, compare them; on the server itself, `ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub` prints it. Choose **This is my server** only if you trust it: the password goes to this server.
5. The box signs in once, adds its own key to the file `.ssh/authorized_keys` of the user (keys already there stay) and tests the connection. A wrong password saves nothing and says so ([`backup.target.password_refused`](/docs/reference/errors/#backup.target.password_refused)).

Without a password, for a server that takes none, leave the field empty: the last step then shows the target's public key. Add that line to `.ssh/authorized_keys` on the server yourself and choose **Test connection**. A target whose key the server refuses offers **Set up with the password** on its card, for example after the server was reinstalled.

The box stores no password for a target: after the setup it signs in only with the target's key. Each target has a key of its own, so removing one line from a server's `authorized_keys` locks out exactly one target.

## A second Pithyx box

Another Pithyx box, at a friend's or in another room, is a target as well. On that box:

1. Under Settings > **Users and groups** add a user for the backups and give it the right for SFTP. The user needs no other rights.
2. Under Settings > **File services** switch on **Offer shared folders over SFTP**.

Then add the target on this box with that user and its password. The box finds the user's home folder by itself and puts the backups there; a quota on that home limits how much room they may take. If the two boxes are not in the same network, the SSH port of the other one has to be reachable, for example over a VPN. A [mirror](/docs/admin/backup-mirrors/) needs more: a user who may sign in over SSH with a shell.

## Testing the connection

**Test connection** signs in with the target's key, creates the folder if it is missing, writes a test file and removes it. The card shows the outcome as **Connected**, **Connection failed** or **Not tested**, with the time of the last test. A failed test names the reason:

- [`backup.target.unreachable`](/docs/reference/errors/#backup.target.unreachable): the name is unknown, the port is closed, there is no answer or no route.
- [`backup.target.auth_failed`](/docs/reference/errors/#backup.target.auth_failed): the server refused the key. Check that the public key is in the user's `authorized_keys` and that the user name is right.
- [`backup.target.not_writable`](/docs/reference/errors/#backup.target.not_writable): the box signed in, but the folder could not be made or no file could be written there.
- [`backup.target.host_key_changed`](/docs/reference/errors/#backup.target.host_key_changed): see below.

Changing the server, port, user, folder or host key clears the last test.

## When the host key changes

The box connects only to the server whose host key you confirmed. If the server answers with another key, every connection stops with `backup.target.host_key_changed`. When a backup's run or check meets it, the administrators get the event **Backup target's host key changed**. That is expected after the server was reinstalled or moved to other hardware; otherwise someone may be posing as it. **Check new host key** on the target's card shows the confirmed fingerprint next to the ones the server offers now. Accept the new one only after you compared it with the fingerprint your provider shows.

Changing the server or the port of a target also asks you to confirm the new server's host key.

## Deleting a target

**Delete** removes the target and its key from the box. A target that box backups still use cannot be deleted ([`backup.target.in_use`](/docs/reference/errors/#backup.target.in_use)); delete those backups first. Remove its public key from the server's `authorized_keys` as well; backups already on the server stay there.

## Configuration backup

Targets, their keys and their confirmed host keys are in the part **Backup app** of the [configuration backup](/docs/admin/backup/). The private keys never go into a [support bundle](/docs/admin/logs-and-monitoring/).
