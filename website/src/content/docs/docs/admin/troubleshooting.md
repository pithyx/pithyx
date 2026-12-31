---
title: 'Troubleshooting'
description: 'Error messages word for word, with the cause and the way out: busy disks, busy pools, refused SSH and file service sign-ins, certificates and backups.'
status: ready
audience: admin
sidebar:
  order: 15
---

This page lists messages you may see word for word, what causes them and what to do. Every error of the interface has a code such as `storage.command.failed`; the [error reference](/docs/reference/errors/) lists all of them. More detail is in the [Log Center](/docs/apps/log-center/): open it right after the error and look at the newest entries.

## Storage

### wipefs: Device or resource busy

```
wipefs: error: /dev/disk/by-id/...-part1: probing initialization failed: Device or resource busy
```

Creating a pool on used disks stops with this message when the disks were in a software RAID of another system, such as a NAS. The box starts such an old RAID by itself, and the RAID holds the disk.

- **On 1.4.1 and newer**: Pithyx stops the old RAID itself once you confirmed the disk with its serial number. Update and create the pool again.
- **On 1.4.0 and older**: stop the RAID by hand as root over [SSH](/docs/admin/security/#ssh-step-by-step). `lsblk` shows which `md` devices are on the data disk.

  ```sh
  lsblk -o NAME,SIZE,TYPE,SERIAL,MOUNTPOINTS
  sudo mdadm --stop /dev/md<number>
  ```

  Then create the pool again; Pithyx clears the rest of the disk.

:::danger[Not the system's own RAID]
The system disk is a software RAID too. Never stop a device that `lsblk` shows below the system disk or with the mount point `/` or `[SWAP]`. Everything on the data disk is lost when the pool is created.
:::

### cannot export: pool is busy

```
cannot export '<pool>': pool is busy
```

A program still has a file or folder on the pool open, often a shell somebody left in a folder of the pool. Close it (over SSH, `cd /` or sign out), stop programs you started by hand, and export again. Pithyx closes its own file services and apps on the pool itself.

### A disk is "Not available"

Settings > **Disks** shows the reason next to the disk. The rules are under [Disk verdicts](/docs/admin/storage/#disk-verdicts).

### storage.plan.stale

A disk or pool changed between the moment the commands were shown and the click that starts them. Nothing was changed. Close the dialog and start again.

## Signing in

### Permission denied over SSH

```
Permission denied (publickey,password).
```

Two things have to be on: the switch **SSH logins** in Settings > **File services** and the user's right **Sign in over SSH with a shell**, which is easily missed (administrators have it already). After an installation, sign in to the web desktop once, so the system knows your password. The whole way is under [SSH step by step](/docs/admin/security/#ssh-step-by-step).

### ssh: connect to host ... port 22: Connection timed out

SSH logins and SFTP are both off, so the firewall drops everything on port 22. With **Only private networks may use the file services** on, computers outside the private networks get no answer either.

### The password is refused over SMB, SFTP, WebDAV or FTP

The user lacks the right for that service, the account is deactivated, or the service does not know the password yet: sign in on the web desktop once or set a new password. See [Permissions](/docs/admin/permissions/).

### NET::ERR_CERT_AUTHORITY_INVALID

The browser does not know the box's own certificate yet. The connection is encrypted; continue to the page, and use **Trust this device** to end the warning. See [Certificates](/docs/admin/certificates/).

### The password or the recovery key is lost

See [Forgotten password](/docs/install/recovery/#forgotten-password).

## The box cannot be reached

- The box announces no name on the network. Its screen shows the address; in a virtual machine that is the machine's console.
- The address is `https://<box-address>:7484`, with the port.
- After a wrong network setting, wait 60 seconds: a change nobody confirmed goes back by itself. Otherwise the console menu sets an address or DHCP. See [Network](/docs/admin/network/#the-confirmation-timer).

## Backups

- [`backup.target.auth_failed`](/docs/reference/errors/#backup.target.auth_failed): the server does not accept the box's key. **Set up with the password** on the target puts it there again.
- [`backup.target.host_key_changed`](/docs/reference/errors/#backup.target.host_key_changed): the server answers with another host key than the one you confirmed. If you installed the server anew, confirm the new one; if not, find out why first.
- [`backup.repository.damaged`](/docs/reference/errors/#backup.repository.damaged): run **Repair** on the backup's page. See [Box backups](/docs/apps/backup/box-backups/).

## Still stuck

Create a [support bundle](/docs/apps/log-center/#support-bundles) in the Log Center. It holds logs and settings without passwords and keys, stays on the box and is sent by nobody but you. Report bugs as an [issue on GitHub](https://github.com/pithyx/pithyx/issues), with the message word for word and the version of Pithyx.
