---
title: 'Containers'
description: 'The Containers app: run your own Docker Compose projects next to the Store apps, read their logs, open a terminal, give them rights and shared folders, and remove them again.'
status: ready
audience: admin
since: '1.5.0'
sidebar:
  order: 22
---

With **Containers** you run your own Docker containers on the box, next to the apps from the [Store](/docs/apps/store/). You give it a Compose file, the box shows what the file wants, and you decide. It is for administrators.

Use a Store app when there is one: it is set up for the box and updates itself. Containers is for everything else that comes as a Docker image.

## Projects

![The Containers app with the list of projects, their status, address, CPU and memory, and the details of the selected project on the right](../../../../assets/screenshots/containers.webp)

_The projects of a box. The address opens the web interface of a project._

A project is a Compose file with one or more containers that belong together, for example a photo app with its database. **Projects** lists them with their status, their address, and the CPU and memory they use now; **Cards** and **List** switch the view. The address is made of the name you opened the desktop with and the port the project publishes. Ports that are known not to be web pages, such as those of databases, are left out.

**Open project**, a double click or Enter shows the project's own page with its containers, its logs, a terminal, its Compose file and its settings.

**Containers** in the navigation lists the containers of all projects together, with image, ports, network traffic and restarts. CPU and memory are measured only while the app is open.

## Add a project

1. Choose **Add project**.
2. Paste the Compose file or choose **Open a file**. If the file uses variables, put them under **Variables (.env, optional)**. They are also what a line `env_file: .env` reads. Give the project a name; it cannot be changed later.
3. Choose **Check**. Nothing starts yet: the box reads the file and shows the containers, their ports, the shared folders they use and the rights they ask for.
4. Choose the pool if this is the first project or app on the box, and then **Create and start**.

The box then downloads the images and starts the containers. This runs in the background, so you can close the window. Later **Edit** opens the file again, and only containers that changed are made again.

A service that builds its own image (`build:`) does not work; name a finished image instead.

### Shared folders

Write a shared folder into the Compose file with its path on the box. [Settings > Shared folders](/docs/admin/shared-folders/) shows it below the folder's name:

```yaml
services:
  web:
    image: nginx:stable
    ports:
      - '8080:80'
    volumes:
      - /tank/shares/documents:/usr/share/nginx/html:ro
      - ./config:/config
```

The container can read and write there without any change to the folder's rights, and what it writes stays usable for everybody who may use the folder. Add `:ro` if it should only read.

Paths that start with `./` are in the project's own folder on the box, which the project's page shows under **Compose file**.

### Reaching the box itself

Containers reach the internet and your network, but not the box's own services. **Let it reach the box's own services** allows that, for a container that uses a shared folder over SMB or the box's web interface. Mounting a shared folder as above does not need it.

:::caution
The ports a project publishes are open to your whole network, also when the box's [firewall](/docs/admin/network/) is on. Publish only ports you need, and give a web interface a password.
:::

## Logs

![A project's page with the tab Logs: lines of its containers with their times, one warning marked, and the toolbar with container, level, search and Pause](../../../../assets/screenshots/containers-logs.webp)

_The logs of a project, with the lines of all its containers in one list._

**Logs** on a project's page shows what its containers write, live and in order of time. Choose a single container or a level, or search for a text; **Load older lines** goes further back. **Pause** stops the list while you read, **Live** goes back to the newest line. The level comes from what the line says about itself, so a program that names none shows without one.

- **Download** saves everything the box still has of a container as a text file.
- **Clear** stops showing what was written so far, for every administrator. This cannot be undone.
- **Own window** opens the logs next to the rest, so you can watch them while you work on something else. If the page shows several containers, you pick one of them.

Each container keeps at most 50 MB, and the oldest lines go first. **Settings** of the app changes that for all projects, **Settings** on a project's page for one project. A file that sets up its `logging` itself keeps its own limits.

The logs stay out of the [Log Center](/docs/apps/log-center/), which would fill up quickly. **Also write into the Log Center** in the settings of a project adds them from then on, for searching them together with the rest of the box. A container that ends with an error or keeps restarting is always reported there.

## Terminal

**Terminal** opens a command line in a running container, on a project's page or from the list of containers. You are in the container, not on the box. Use it to look around or to run a command its instructions ask for; what you change outside of volumes and shared folders is gone when the container is made again.

The terminal starts as root in the container, with bash if the image has it and sh otherwise. Choose the image's own user when files should belong to it. An image without any shell has no terminal.

If a project has a right marked **High risk** or **Root access**, the box asks for your password first, because the terminal can do what the container can. The same goes for the containers of the system. Every terminal you open is in the audit log. Closing the window or signing out ends it.

**Ctrl+F6** leaves the terminal with the keyboard, **Ctrl+Shift+C** copies and **Ctrl+Shift+V** pastes.

## Special rights

![The second step of adding a project, with the rights the Compose file asks for, each with its risk, and the fields to confirm them](../../../../assets/screenshots/containers-rights.webp)

_What a file wants beyond the isolation is listed with its risk before anything starts._

Projects run isolated from the box. Some need more, such as a graphics card, the box's own network or a folder that is not shared. Containers does not refuse that; it shows each right with its risk and asks you:

| Mark            | Examples                                               | What you confirm                                          |
| --------------- | ------------------------------------------------------ | --------------------------------------------------------- |
| **Elevated**    | a graphics card                                        | a checkbox                                                |
| **High risk**   | the box's network, a folder outside the shared folders | a checkbox and your password                              |
| **Root access** | `privileged`, the Docker socket, a whole disk          | a checkbox, your password and the project's name typed in |

If a later version of the file wants more, the box asks again. To take a right away, remove its line from the file. Every right you give is in the audit log of the [Log Center](/docs/apps/log-center/). The full list is on [Container projects](/docs/developers/daemon/containers/#rights).

## Icon

A project's page has **Change icon** under **Settings**. Choose a symbol, your own picture, or **Take it from the web interface**: then the box asks the running project for the small picture a browser shows in its tab. It asks only the project itself, never the internet.

## Stop and remove

**Stop** ends the containers of a project; it stays stopped until you start it, also after a restart of the box. Projects that run come back by themselves after a restart.

**Remove** asks what happens to the project's files and volumes:

- **Keep**: they stay on the pool. A new project with the same name takes them over.
- **Delete**: they are deleted for good with their snapshots, databases included.

Shared folders are never touched.

:::note
The [Backup](/docs/apps/backup/) app does not save the volumes of projects yet. Keep data you cannot lose in a shared folder, and let the project export its database there.
:::

## Containers of the system

Some Store apps run containers too. The box starts and stops them by itself, so the app hides them. **Show containers of the system** in the settings of Containers lists them as well. Stopping one stops its app until the box brings it back, so control these apps in the Store.

## When something does not work

- **The status is "Not running" or "Partly running"**: the project shows the reason the box got from Docker. A start that failed because an image could not be downloaded is tried again after 1, 5 and 15 minutes.
- **"Keeps restarting"**: the container ends right after its start, often because a variable or a folder is missing. Its **Logs** usually name the reason.
- **The project waits for a pool**: a shared folder it uses is on a pool that is locked or missing. It starts once the pool is back.
- **No address**: the project publishes no port, or only ports that are not web pages.
- **The address does not open**: wait until the status is **Running**, and check that the container's web server listens on the port the file names.
