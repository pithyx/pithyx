---
title: 'Ressourcenmonitor'
description: 'Die App Ressourcenmonitor: Prozessor, Arbeitsspeicher, Netzwerk, Festplatten, Temperaturen und Prozesse live, und was der Speicher des ZFS-Caches bedeutet.'
status: ready
audience: admin
sidebar:
  order: 24
---

Der **Ressourcenmonitor** zeigt live, womit die Box beschäftigt ist: Prozessor, Arbeitsspeicher, Netzwerk, Festplatten, Temperaturen und die laufenden Programme. Er hilft, wenn die Box langsam, laut oder warm ist. Er ist für Administratoren.

## Was er zeigt

![Der Ressourcenmonitor, Übersicht, mit CPU und ihren Kernen, Arbeitsspeicher mit dem ZFS-Cache, Netzwerk und den Platten während eines Scrubs und den Temperaturen](../../../../../assets/screenshots/monitor-performance.de.webp)

_Die Diagramme der letzten Stunde, hier mit einem Scrub in der letzten Viertelstunde._

Die Navigation des Ressourcenmonitors hat **Übersicht**, **CPU**, **Arbeitsspeicher**, **Platten**, **Netzwerk**, **Temperaturen** und **Prozesse**; die Werkzeugleiste stellt den Zeitraum der Diagramme ein (eine Minute, 10 Minuten oder eine Stunde), und die Statusleiste zeigt Laufzeit und Last. Die Übersicht zeigt CPU und Arbeitsspeicher, Netzwerk und Platten als Summe über alle Schnittstellen und Platten, die Temperaturen und die sechs Prozesse, die gerade am meisten CPU brauchen; die anderen Seiten zeigen ihren Teil, Netzwerk und Platten pro Gerät. Er misst jede Sekunde, und nur, solange jemand zuschaut, Prozesse nur, solange die Übersicht oder **Prozesse** gezeigt wird; der Verlauf wird eine Stunde lang im Arbeitsspeicher gehalten. Der Verlauf deckt also nur die Zeit ab, in der der Monitor irgendwo geöffnet war: Solange niemand zuschaut, wird nichts gemessen, und einen längeren Verlauf (einen Tag oder eine Woche) gibt es nicht.

Er zeigt die CPU insgesamt und pro Kern sowie den Arbeitsspeicher aufgeteilt in Programme, ZFS-Cache (ARC), Seiten-Cache und Frei, dazu Swap. Der ZFS-Cache gibt Speicher sofort ab, sobald Programme ihn brauchen. Der Netzwerkverkehr wird pro Schnittstelle gezeigt, Lesen, Schreiben und Auslastung pro Platte (aus den Zählern des Kernels, sodass eine schlafende Platte weiterschläft) und Temperaturen von den Sensoren; Plattentemperaturen werden hier nicht gelesen. Die Prozessliste zeigt Name, PID, Benutzer, CPU (Anteil aller Kerne zusammen) und Speicher, mit einem Filter. Einstellungen > **Info-Center** zeigt Version, Hostname, Kernel, CPU, Arbeitsspeicher und Laufzeit.
