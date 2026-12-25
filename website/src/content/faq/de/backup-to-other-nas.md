---
question: 'Kann ich auf ein anderes NAS oder einen PC sichern?'
category: storage
tags: [backup, netzwerkordner, smb, nas, pc, freigabe]
order: 72
status: ready
---

Ja, über einen Netzwerkordner (SMB). Gib dort einen Ordner frei, erlaube einem Benutzer, hineinzuschreiben, und füge ihn in der App **Backup** unter **Netzwerkordner** hinzu, mit seiner Adresse, zum Beispiel `\\nas\backup`, dem Benutzer und dem Passwort. Das Backup ist verschlüsselt, bevor es die Box verlässt. Ein NAS, das du nicht mehr jeden Tag brauchst, ist ein guter Platz dafür.

Details: [Ein Netzwerkordner](/de/docs/admin/backup-targets/#ein-netzwerkordner-smb).
