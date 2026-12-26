---
title: 'Settings'
description: 'The Settings app: its overview with Needs attention, every page in one list with a link to its guide, and when a change applies.'
status: ready
audience: admin
sidebar:
  order: 20
---

**Settings** is where an administrator sets up the box: disks, users, shared folders, the network, updates and everything else that concerns the whole box. What concerns only you, such as language or two-factor sign-in, is in [Personal settings](/docs/user/account/).

![Settings on the page Users and groups, with the navigation on the left](../../../../assets/screenshots/settings.webp)

_Settings: the pages are in the navigation on the left, sorted into System, Storage, Network, Services and Access._

## Overview

Settings opens on its **Overview**:

- **This box**: name, version, processor, memory, how long it has been running, and whether an update is ready.
- **Needs attention**: one row for each problem the box knows about, with the button that leads to the fix. That is a problem with a pool or a disk, an update of Pithyx or an app that waits, or a device that does not trust the box yet. When there is no problem, the list is not there.
- **All settings**: every page as a tile.

The search above the navigation finds a page by its name and by what it holds: `ntp` leads to Regional settings, `time zone` too, and `quota` to Home folders. The Pithyx menu finds the pages the same way.

## Every page

| Page                       | What you do there                                                  | Guide                                                                                      |
| -------------------------- | ------------------------------------------------------------------ | ------------------------------------------------------------------------------------------ |
| **Info Center**            | Look up version, hardware and uptime, get to the support bundle    | [Log Center](/docs/apps/log-center/#support-bundles)                                       |
| **Regional settings**      | Set the language of the box, formats, time zone and time servers   | [First setup](/docs/install/first-setup/)                                                  |
| **Security**               | See apps with root access and take it from them                    | [Special rights](/docs/admin/apps-and-store/#special-rights)                               |
| **Updates**                | Install updates, choose the channel, go back to an earlier version | [Updates](/docs/install/updates/)                                                          |
| **Notifications**          | Set the email server and choose which events reach you where       | [Notifications](/docs/admin/notifications/)                                                |
| **UPS**                    | Shut the box down cleanly when the power fails                     | [UPS](/docs/admin/ups/)                                                                    |
| **Backup and restore**     | Save the configuration of the box into a file and restore it       | [Configuration backup](/docs/admin/backup/)                                                |
| **Pools**                  | Create, expand, repair, lock and unlock pools                      | [Storage](/docs/admin/storage/)                                                            |
| **Disks**                  | See every disk and its health                                      | [Storage](/docs/admin/storage/)                                                            |
| **Health and maintenance** | See problems found, schedule scrubs and disk self-tests            | [Storage](/docs/admin/storage/)                                                            |
| **Advanced storage**       | Manage datasets and volumes, export and import pools               | [Importing and exporting](/docs/admin/storage/#importing-and-exporting)                    |
| **Network**                | Set addresses, bonds, VLANs and the name of the box                | [Network](/docs/admin/network/)                                                            |
| **Certificates**           | Trust the box on your devices, issue certificates                  | [Certificates](/docs/admin/certificates/)                                                  |
| **Reverse proxy**          | Reach other services in your network under your own domains        | [Reverse proxy](/docs/admin/reverse-proxy/)                                                |
| **File services**          | Switch SMB, SFTP, WebDAV and FTP on and off                        | [File services](/docs/admin/file-services/)                                                |
| **Users and groups**       | Create accounts and groups and decide what they may do             | [Users and groups](/docs/admin/users-and-groups/), [Permissions](/docs/admin/permissions/) |
| **Shared folders**         | Create folders, choose who may use them, restore points and quotas | [Shared folders](/docs/admin/shared-folders/)                                              |
| **Home folders**           | Choose the pool and the quota of everybody's own folder            | [Home folders](/docs/admin/home-folders/)                                                  |

The daily copy of your files to another device is not in Settings; the [**Backup**](/docs/apps/backup/) app does that. **Backup and restore** in Settings saves only the configuration.
