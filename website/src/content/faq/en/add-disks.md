---
question: 'Can I add disks to a pool later?'
category: storage
tags: [add disk, expand pool, grow pool, raid-z expansion, vdev, single to mirror]
order: 40
status: ready
---

Yes, in three ways: **Add a mirror disk…** turns a single disk into a mirror, so the data survives a failed disk, **Add disks…** adds a new group of disks to the pool, and **Expand with a disk…** widens a RAID-Z group by one disk. The last two make the pool larger and cannot be undone.

Details: [Growing a pool](/docs/admin/storage/#growing-a-pool).
