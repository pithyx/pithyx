---
question: 'My box broke. How do I get my files back from the backup?'
category: storage
tags: [backup, restore, disaster, new box, key, reinstall]
order: 72
status: ready
---

Install Pithyx on the new box, make a pool and a shared folder, then choose **Open an existing backup** under **Restore** in the **Backup** app. Tell the box where the backup is, and it finds it there by itself. Enter the key the old box showed when it made the backup, tick what you want back and restore it. Without that key nobody can read the backup, so keep it somewhere other than the box.

If you also have a configuration backup of the old box, it is even easier: make a pool with the same name, restore the configuration, then restore every folder where it was. Users, rights and keys come back with it. Apps are installed again in the Store first, then their data goes back the same way.

Details: [Backups of another box](/docs/admin/backup-restore/#backups-of-another-box).
