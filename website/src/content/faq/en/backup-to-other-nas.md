---
question: 'Can I back up to another NAS or a PC?'
category: storage
tags: [backup, network folder, smb, nas, pc, share]
order: 72
status: ready
---

Yes, over a network folder (SMB). Share a folder there, give a user the right to write to it, and add it in the **Backup** app under **Network folder** with its address, for example `\\nas\backup`, the user and the password. The backup is encrypted before it leaves the box. A NAS you no longer use every day is a good place for it.

Details: [A network folder](/docs/admin/backup-targets/#a-network-folder-smb).
