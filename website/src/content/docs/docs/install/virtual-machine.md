---
title: 'Pithyx in a virtual machine'
description: 'Set up a virtual machine for Pithyx, with Proxmox VE as the example: UEFI without Secure Boot, the ISO as a CD drive, the system disk and whole data disks passed through.'
status: ready
audience: admin
sidebar:
  order: 9
---

Pithyx runs in a virtual machine with UEFI firmware, Secure Boot off, at least 2 GB of memory (4 GB or more recommended) and a system disk of at least 32 GB. The installation image starts as a virtual CD, so no USB stick is needed. This page uses Proxmox VE as the example; other hosts based on QEMU and KVM have the same settings under their own names.

## The settings

| Setting      | Value                                   | Why                                                                        |
| ------------ | --------------------------------------- | -------------------------------------------------------------------------- |
| Firmware     | OVMF (UEFI)                             | Pithyx has no legacy BIOS boot                                             |
| Secure Boot  | Off: EFI disk without pre-enrolled keys | The ZFS module is not signed                                               |
| Machine      | q35                                     | The machine type the installer is tested with                              |
| Processor    | Type `host`                             | The default type of many hosts lacks instructions Pithyx needs (x86-64-v2) |
| Memory       | 2 GB at least, 4 GB or more recommended | ZFS uses free memory as its cache                                          |
| System disk  | 32 GB at least, 40 GB or more is better | See [Disks and pools](/docs/getting-started/requirements/#disks-and-pools) |
| Data disks   | Whole disks passed through              | Pools want disks of their own, see below                                   |
| CD drive     | The Pithyx ISO                          | Start order: the system disk first, then the CD                            |
| Network card | VirtIO on a bridge into your network    | The box asks for an address by DHCP and is reached by it                   |

## Proxmox VE step by step

1. Download the image from the [releases on GitHub](https://github.com/pithyx/pithyx/releases), [check it](/docs/install/usb-stick/#check-the-download) and upload it to a storage of the host for ISO images.
2. Create the virtual machine. In the web interface choose **OVMF (UEFI)** as the BIOS, untick **Pre-Enroll keys**, and choose **q35** and the processor type **host**. Or on the host's command line, with your own number, storage and bridge:

   ```sh
   qm create 120 --name pithyx --ostype l26 --machine q35 --bios ovmf \
     --cpu host --cores 4 --memory 8192 \
     --efidisk0 local-lvm:1,efitype=4m,pre-enrolled-keys=0 \
     --scsihw virtio-scsi-single --scsi0 local-lvm:40 \
     --ide2 local:iso/pithyx-<version>-amd64.iso,media=cdrom \
     --net0 virtio,bridge=vmbr0 --boot 'order=scsi0;ide2' --agent enabled=1
   ```

3. Add the data disks (next section), or do that after the installation.
4. Start the machine and open its console. The empty system disk has nothing to start, so the image starts and shows the address of the installer. Open it in a browser and follow [The installer](/docs/install/installer/).
5. After the installation the machine starts from the system disk by itself. Remove the image from the CD drive when it suits you; the note to pull the USB stick means the same here.

The console of the machine shows the address of the installed box, and with the guest agent switched on so does the host's own page of the machine.

## Guest agent

Pithyx includes the QEMU guest agent since version 1.4.1. It runs only in a virtual machine that offers the agent's channel (**Options** > **QEMU Guest Agent** in Proxmox VE, `--agent enabled=1` on the command line); on real hardware it stays off. After switching it on, shut the machine down and start it again.

- The host shows the addresses of the box and shuts it down cleanly.
- For a snapshot or backup the host freezes the system disk for a moment, so its copy is consistent. Writes to it wait meanwhile. The pools are not frozen and need no freezing: ZFS is always consistent on the disk, but a copy of a pool made by the host may miss the last seconds of writes.
- The host can run commands as root in the box through the agent. Whoever controls the host controls the box in any case; switch the option off if you do not want this way in.

## Passing whole disks through

Give Pithyx whole disks for its pools instead of disk images on a storage of the host. ZFS then writes to the disk itself, and the pool can move to another computer with its disks.

Find the disk's permanent name on the host, and give the serial number along: Pithyx asks you to type it before it erases a disk with data, and refuses a disk that holds data but has no serial number.

```sh
ls -l /dev/disk/by-id/ | grep -v part
qm set 120 --scsi1 /dev/disk/by-id/<name of the disk>,backup=0,serial=<its serial number>
```

`backup=0` leaves the disk out of the host's own backups. Back up its data with the [Backup app](/docs/apps/backup/) instead.

:::danger[One disk, one system]
Never use a disk that is passed through on the host or in another machine at the same time, and never import its pool on the host while the virtual machine runs. Two systems that write to one pool destroy it.
:::

## What is different from real hardware

- **Disk health**: a disk passed through like this shows the box no SMART values, so Settings > **Health and maintenance** says that a virtual disk has no SMART data and cannot warn you. Watch the disks' health on the host. Passing through the whole disk controller as a PCI device gives the box the real disks; that has not been tested.
- **Temperatures and sleeping disks** are the host's business for the same reason.
- **Starting and stopping**: shut the box down from its desktop, or with the host's shutdown command, before you restart the host.
- **Snapshots of the host** do not include disks passed through. Rolling the system disk back while the pools stay as they are is not tested; use the rollback in [System updates](/docs/install/updates/) and a [configuration backup](/docs/admin/backup/).
