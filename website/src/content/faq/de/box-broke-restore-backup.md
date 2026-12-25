---
question: 'Meine Box ist kaputt. Wie bekomme ich meine Dateien aus dem Backup zurück?'
category: storage
tags: [backup, wiederherstellen, notfall, neue box, schlüssel, neuinstallation]
order: 72
status: ready
---

Installiere Pithyx auf der neuen Box, lege einen Pool und einen freigegebenen Ordner an und wähle dann in der App **Backup** unter **Wiederherstellen** den Punkt **Vorhandenes Backup öffnen**. Sag der Box, wo das Backup liegt, sie findet es dort selbst. Gib den Schlüssel ein, den die alte Box beim Anlegen des Backups gezeigt hat, hake an, was du zurückhaben willst, und stelle es wieder her. Ohne diesen Schlüssel kann niemand das Backup lesen, bewahre ihn also nicht nur auf der Box auf.

Hast du auch ein Konfigurations-Backup der alten Box, geht es noch einfacher: Lege einen Pool mit demselben Namen an, stelle die Konfiguration wieder her und danach alle Ordner an den ursprünglichen Ort. Benutzer, Rechte und Schlüssel sind dann auch wieder da. Apps installierst du zuerst im Store neu, dann kommen ihre Daten genauso zurück.

Details: [Backups einer anderen Box](/de/docs/admin/backup-restore/#backups-einer-anderen-box).
