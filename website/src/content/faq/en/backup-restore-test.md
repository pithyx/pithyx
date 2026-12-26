---
question: 'Can I trust that my backup can be restored?'
category: storage
tags: [backup, restore, test, damaged, bit rot, repair]
order: 71
status: ready
---

Yes, because the box tests it. A new box backup is restored for a test once a month: the box downloads it from the target, restores it, compares it with the originals and deletes the test copy again. **Test restore** on the backup's page does it at once. If a file does not come back, you get a notification, and **Repair** heals the backup from the originals on the box.

Details: [Restore test](/docs/apps/backup/box-backups/#restore-test).
