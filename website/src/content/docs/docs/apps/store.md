---
title: 'Store'
description: 'The Store app step by step: find and install an app, decide who may use it, keep it up to date, go back a version and remove it.'
status: ready
audience: admin
sidebar:
  order: 21
---

The **Store** is where an administrator finds, installs, updates and removes apps. An app that is installed appears in the Pithyx menu of everybody who may use it. This page shows the usual steps; how catalogs, special rights and the containers behind apps work is on [Apps and the Store](/docs/admin/apps-and-store/).

![The Store on the page Discover with a featured app and the newest apps below it](../../../../assets/screenshots/store.webp)

_Discover shows what is new in the catalogs that are switched on._

## Installing an app

1. Open **Store** from the Pithyx menu. Look through **Discover**, **All apps** or a category, or search by name.
2. Click the app to read about it: what it does, what it sends out of the box, which languages it speaks and what its developer says.
3. Choose **Install**. The dialog shows what the app wants to do on your box, and **Who may use it** decides who sees it.
4. At the first app the Store also asks for the **Pool for app data**. Every app keeps its data there, and it cannot change while an app is installed or a container project exists.
5. Some apps ask for folders, for example a photo app for your pictures. You pick them in the last step.
6. Choose **Open app**, or find it in the Pithyx menu.

An app with the badge **Not compatible** cannot run on your box; its page says why. An app that is not in a catalog comes from a file: **Installed** > **Install from file**. Install a file only when you trust who made it, because nobody checked it.

## Changing an installed app

Under **Installed**, click the app. Its page has everything about it:

- **Who may use it**: everybody, administrators only, or groups and users you pick.
- **Permissions**: switch off what the app should not do.
- **Folders**: the folders you gave it.
- **Users can open the app**: switch it off to pause the app without losing anything.
- **Logging**: more detailed messages in the [Log Center](/docs/apps/log-center/) while you look for a problem.

## Updates

**Updates** lists the apps with a newer version. The box looks once a day and tells administrators; **When a catalog has a newer version** can also install updates by itself. An update that asks for more rights than before always waits for you.

If an app misbehaves after an update, its page has **Back to** with the version before. The app's data goes back to that moment as well, so what it saved since the update is gone.

## Removing an app

**Uninstall** on the app's page asks what happens to its data. **Keep the data** leaves it on the pool, and installing the app again finds it. **Delete the data** removes it for good. Folders you gave the app stay in any case.

## Keeping the data of apps safe

An update keeps the state before it on the same disks, which does not help when the disks fail. Add your apps to a [box backup](/docs/apps/backup/box-backups/#apps), so their data is on another device too.
