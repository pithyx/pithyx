---
question: 'Muss ich Docker einrichten, und kann ich eigene Container betreiben?'
category: apps
tags: [docker, compose, container, docker-compose, docker.sock, selbst hosten]
order: 60
status: ready
---

Einrichten musst du nichts: Pithyx betreibt das Docker von Debian selbst, und nur solange eine App oder ein Projekt es braucht. Eigene Container betreibst du mit der App **Container**: Gib ihr eine Docker-Compose-Datei, und die Box zeigt, welche Ports, freigegebenen Ordner und Rechte die Datei will, bevor etwas startet. Projekte laufen abgeschottet von der Box; mehr, bis zum Docker-Socket, geht, sobald du es bestätigst.

Details: [Container](/de/docs/apps/containers/).
