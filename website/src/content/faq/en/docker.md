---
question: 'Do I have to set up Docker, and can I run my own containers?'
category: apps
tags: [docker, compose, containers, docker-compose, docker.sock, self-hosting]
order: 60
status: ready
---

No setup is needed: Pithyx runs Debian's Docker itself, and only while an app or a project needs it. Your own containers run with the app **Containers**: give it a Docker Compose file, and the box shows which ports, shared folders and rights the file wants before anything starts. Projects run isolated from the box; more, up to the Docker socket, is possible once you confirm it.

Details: [Containers](/docs/apps/containers/).
