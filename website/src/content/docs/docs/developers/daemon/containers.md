---
title: 'Container projects'
description: 'How the daemon runs Compose projects next to the store apps: isolation, rights, shared folders, storage and the API.'
status: ready
audience: developer
since: '1.5.0'
sidebar:
  order: 3
---

A project is a Docker Compose file with its `.env` and folder that an administrator adds to the box. The daemon keeps projects next to the store apps but apart from them: a project may use the whole Compose format, runs isolated by default, and everything it asks for beyond the isolation is shown and granted instead of refused. This page describes the module `Containers`; how to use it from the desktop is on [Containers](/docs/apps/containers/).

## From the file to the containers

1. **Read.** `ComposeConfig` runs `docker compose config --format json` on the file, so variables, anchors, `extends`, `include` and `env_file` work as in Compose. It runs as the remapped root of the containers, not as root: a file that names `/etc/shadow` as its `env_file` fails instead of pulling the secret into itself.
2. **Judge.** `ProjectFile` lists the services, the rights the file asks for, where each mount leads and the variables without a value. A service with `build` is refused with [`containers.project.build_unsupported`](/docs/reference/errors/#containers.project.build_unsupported); it needs a finished image.
3. **Rewrite.** `ProjectRewriter` turns the file into the one the box runs, always the same one for the same input, so Compose makes only those containers again that changed. It is in the project's folder `run/compose.json`.
4. **Run.** `ProjectRuntime` downloads missing images, mounts the shared folders and runs `docker compose up`.

What the rewritten file changes:

- It adds the labels `com.pithyx.project` and `com.pithyx.service` and drops other labels that start with `com.pithyx.`.
- Named volumes become folders in the project's dataset. Volumes with another driver, with options or marked `external` stay as they are.
- Networks get bridges named `pp-<project>-<number>`, which the firewall rules know. `network_mode: bridge` means the project's default network, since the box has no `docker0`.
- `restart: always` becomes `unless-stopped`, so a stopped project stays stopped when Docker starts.
- Containers that say nothing about logging keep as much output as the project or the box allows (50 MB by default), in three files of Docker's driver `json-file`. A changed size makes the containers again at the next start.

## Isolation

Containers run in a user namespace: root in a container is the user 1000000000 on the box. They reach the internet and the local network, but not the box's own services (desktop, SSH, SMB), unless the project's setting `boxAccess` is on. Published ports are open to the local network and bypass the box's [firewall](/docs/admin/network/).

## Rights

What reaches beyond the isolation is a right with one of the [risk tiers](/docs/admin/apps-and-store/#special-rights) of the store apps.

| Right                                                                                                      | Asked for by                                                  | Tier                                                      |
| ---------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------- | --------------------------------------------------------- |
| `host.full`                                                                                                | `privileged`                                                  | critical                                                  |
| `docker.socket.raw`                                                                                        | a mount of the Docker socket                                  | critical                                                  |
| `host.devices`                                                                                             | `device_cgroup_rules`                                         | critical                                                  |
| `device:<path>`                                                                                            | `devices`                                                     | critical for disks and memory, otherwise as for apps      |
| `path:<path>`                                                                                              | a mount outside the project's folder and the shared folders   | high, critical when the service runs as the box's users   |
| `mount:<type> <device> <options>` | a volume whose `driver_opts` mount a disk or another file system of the box; `tmpfs`, `nfs` and `cifs` need no right | critical |
| `capability:<NAME>`                                                                                        | `cap_add`                                                     | elevated to critical                                      |
| `host.network`, `host.pid`, `host.ipc`, `host.uts`, `host.cgroup`, `host.users`                            | the mode `host`, for the network also Docker's network `host`                                               | high                                                      |
| `host.interface`                                                                                           | a `macvlan` or `ipvlan` network                               | high                                                      |
| `container:<name>`                                                                                         | joining a container outside the project                       | high                                                      |
| `app.network:<name>`                                                                                       | joining the network of a store app                            | high                                                      |
| `project.files` | a writable mount of the project's folder itself, its `compose.yaml` or its `.env` | high |
| `security:<option>`                                                                                        | `security_opt`                                                | high                                                      |

A service with `privileged`, the box's network or processes, or the Docker socket runs as the box's users, because Docker refuses these inside a user namespace. So does a service that joins its network or processes.

Every right has to be named in the request. High and critical ones need a step-up, critical ones also the project's name typed in. Rights are stored with their tier: when a later version of the file raises the tier, for example because the service with a mounted path becomes privileged, the box asks again. A file that was changed in its folder starts only with the rights the project holds ([`containers.project.rights_required`](/docs/reference/errors/#containers.project.rights_required)). Each grant is in the audit log.

Shared folders are not rights, so a container that can write the project's own files could give itself every shared folder at the next start. That is what `project.files` asks about; a folder next to them, such as `./data`, needs nothing.

## Shared folders

A mount inside a shared folder needs no right. Each service sees the shared folder's group as the group of its own process: the box makes a bind mount with mapped ids (`X-mount.idmap`) below `/run/pithyx/projects/<id>/`, and files the container writes keep the shared folder's group on the disk. Datasets inside the folder, such as the folder of a server backup, are included; one that is created later shows up after the next start of the project. The container's group is, in this order: the one set for the service in `groups`, the group in `user`, the variable `PGID` (or `GROUP_ID`, `GID`, `USERMAP_GID`, `USER_GID`, `APP_GID`), the group of the image's `USER`, or 0.

Home folders are not shared folders here; mounting one is a `path:` right. Links that lead a mount, the `compose.yaml` or the `.env` out of their folder are refused with [`containers.project.folder_outside`](/docs/reference/errors/#containers.project.folder_outside).

## Storage

Projects live on the app pool, the same one as the store apps; the first app or project chooses it. Each project has the dataset `<pool>/pithyx/projects/<name>`, mounted at `/<pool>/.pithyx/projects/<name>`:

| Folder     | Content                                                                        |
| ---------- | ------------------------------------------------------------------------------ |
| `files/`   | `compose.yaml`, `.env` and what lies next to them; relative paths start here   |
| `volumes/` | One folder per named volume                                                    |
| `run/`     | The rewritten file and the list of its mounts, readable for root only          |

The table `container_projects` holds only what the box has to know without the pool: name, rights, groups, the shared folders in use, and whether the project should run. Removing a project keeps its dataset or destroys it with its snapshots; shared folders are never touched.

## Running

`ProjectSupervisor` decides whenever projects or pools change; nothing polls.

- After a restart of the box it mounts the shared folders, starts Docker and then every project that should run. After a restart of only the daemon it takes over the running ones.
- When a shared folder's pool is locked or gone, the projects that use it stop and start again once it is back. A storage action that destroys, renames or exports a shared folder holds them off until it is done.
- A start that failed for a reason that may pass, such as a registry out of reach, is tried again after 1, 5 and 15 minutes. Later ends of a container are up to the `restart` of its service.
- Docker runs while a backend app is installed or any project exists, also a stopped one, whose containers keep their output.

## Output

Docker keeps the output of the containers; the box stores none of it. `ContainerOutputs` reads it through the Engine's log API, `ContainerOutput` turns it into lines with a time and a level. The level is the one a line names (`level` of a JSON object, `level=`, or a level word near its start); stdout or stderr says nothing about it, since many programs write everything to stderr.

- `GET /api/containers/{id}/output` is a page of the newest lines before a time, filtered by level and text. `GET .../output/file` is everything as text.
- The topic `containers/output/<id>` brings new lines in batches of at most 500; `skipped` counts those left out when a container writes faster. Its snapshot has no lines, so a client subscribes first, then reads a page, and drops live lines up to the newest time it has. The box follows a container only while someone is subscribed.
- `DELETE .../output` sets a mark in `container_output_marks`; lines before it are no longer shown or downloaded. Docker has no way to delete output, so they leave the disk only when newer ones need the space or the container is made again.
- With `outputToLogs` the box follows the project's containers all the time and writes their lines into the Log Center as source `project/<name>`, at most 100 per batch.

## Terminals

`POST /api/containers/{id}/terminals` checks the right, asks for a step-up where the container belongs to a store app or a project with a high or critical right, and answers with a ticket. The ticket opens one WebSocket at `/ws/containers/terminal?pithyx-ticket=<ticket>`, once, within 30 seconds and from the same session. Binary messages are keys and output. Text messages are JSON: the client sends `{"type":"resize","columns":120,"rows":40}`; the box sends `{"type":"exit","exitCode":0}` or `{"type":"error","message":"..."}` before it closes.

The terminal ends with the socket, the session or the administrator's right. Docker would leave its shell running, so the box then hangs up on it and kills it two seconds later. At most 32 terminals are open at once, and the audit log has each of them (`containers.terminal.opened`).

## Use and icons

`ContainerUsageMonitor` publishes CPU, memory, network and the number of processes of every running container on the topic `containers/usage`, every 2 seconds and only while someone is subscribed. It reads the control groups and the network counters of the kernel, so no process starts and Docker is not asked.

`ProjectIcons` keeps a project's icon in the database: the name of a symbol of the desktop, or a picture of at most 512 KB (PNG, JPEG, WebP, GIF, ICO or SVG). `POST /api/containers/projects/{id}/icon/fetch` takes the picture from the project's web interface. The box asks only the ports the project publishes, over HTTP and HTTPS, and follows no link and no redirect to another place. Pictures are served so that a script in an SVG does not run.

## API

All endpoints are for administrators; see [Containers](/docs/reference/api/containers/) for the details.

- `POST /api/containers/projects/check` reads a file without saving anything: services, rights, shared folders and missing variables.
- `POST /api/containers/projects` and `PUT /api/containers/projects/{id}` create and change a project, `DELETE` with `data=keep` or `data=delete` removes it.
- `start`, `stop` and `restart` exist for a project and for a single container.
- Every change runs as a [job](/docs/developers/daemon/api/). A project takes one job at a time ([`containers.project.busy`](/docs/reference/errors/#containers.project.busy)).
- `PUT /api/containers/settings` sets whether the app lists the containers of store apps and how much output a container keeps; both hold for the whole box.
- `GET` and `PUT /api/containers/projects/{id}/icon` read and replace the picture, `PUT .../icon/symbol` sets a symbol or the default.
- The topic `containers` and `GET /api/containers` carry every project with its state and every container, also those of store apps (`appId`).

In simulation `SimulatedCompose` reads the common forms of a file, without anchors, `extends`, `include` and `env_file`, and the containers are made up.
