---
title: 'Log Center'
description: 'The Log Center app: messages of Pithyx, the system and apps in one place, how long they are kept, exporting them, and support bundles for someone who helps you.'
status: ready
audience: admin
sidebar:
  order: 23
---

The **Log Center** shows what the box and its apps report: messages of Pithyx itself, of the system and of every app, in one list you can filter and search. It is the place to look when something does not work. It is for administrators.

## Finding a message

![The Log Center in the dark theme with the sources grouped into System and Apps and their counts, the levels with the numbers of warnings and errors, the time range Last 24 hours, the entries grouped by day and the details pane of a warning](../../../../assets/screenshots/logs-center.webp)

_The Log Center with its sources, level and time filters and the details of the selected entry._

The navigation on the left lists **All sources**, then the sources under **System** ("Pithyx daemon", "Audit log" with the step-ups and special rights of apps, see [Apps and Store](/docs/admin/apps-and-store/#special-rights), "Reverse proxy · {host}" for a proxy host's access log, and the journal units such as kernel, smbd, ssh, ZFS, systemd-networkd, timesyncd, Docker and smartmontools), under **Apps** and, for projects that write here, under **Projects**; each shows how many warnings and errors it logged in the chosen time range. The toolbar filters the level (**All** without debug, **Warnings**, **Errors**, or **Debug** for every level, with their counts) and the time range (last hour, 24 hours, 7 days, 30 days, all time), and searches the messages and their fields (an exact request id finds its entries too). The Log Center is live: new entries appear as the daemon writes them, about once a second, until you choose **Pause**; **Live** catches up and follows again. The entries are grouped by day; the chosen entry's message and fields show on the right, without its request id. The status bar says how many entries are loaded and how long the logs are kept. Pages hold 200 entries by default, at most 1000. **Export** offers **Export as text** (`.log`) and **Export as JSON lines** (`.jsonl`), up to 1 000 000 entries each.

Logs are stored in a database on the system disk under `/var/log/pithyx/`, so they work without a pool. Retention is set with **Retention**: keep 30 days by default (1 to 365) and at most 4 GB (64 MB to 4 GB); the oldest entries go first. The optional archive on a pool is off by default. When on, entries are copied to the pool once a day and before the current logs drop any, which wakes the pool's disks about once a day. Archive days: 1 to 3650 (default 365); size 0.25 to 1024 GB (default 10 GB). If the pool is unavailable, entries wait on the system disk.

The daemon also writes JSON files `/var/log/pithyx/daemon.json*`, rolling at 20 MB with 10 files. Secrets are masked in logs.

App messages arrive through the SDK: `info`, `warn` and `error` always, `debug` only while an administrator turned it on in the app's detail. A message is at most 4000 characters, with at most 20 data fields; an app may log 20 messages per second (burst 200). Backend container output lands in the source `app/<id>`. The output of your own projects stays in the [Containers](/docs/apps/containers/#logs) app unless you switch on **Also write into the Log Center** for a project; then it is the source `project/<name>`, with the level each line names. A line on stdout is info, a line on stderr a warning, and a line that is a JSON object with a string `level` (`debug` or `trace`, `info`, `warn` or `warning`, `error`, `fatal` or `critical`) keeps that level. Such a JSON line shows its `message` (or `msg`) as the message and its other fields (at most 32, each cut to 1024 characters) as data; a W3C `traceparent` field ties it to the request, so searching the request id finds it next to the daemon's lines. A `debug` line is kept only while an administrator turned debug messages on for the app.

## Support bundles

When you ask someone for help with a problem, a support bundle gives them what they need to find it. **Support bundle** in the Log Center's toolbar opens the dialog; Settings > **Info Center** > **Support** leads there too. Administrators only.

Choose the parts that go in (all but the memory dump are on by default):

- **System**: version, operating system, hardware, installed packages and failed services.
- **Storage**: pools, datasets, snapshots, disks and their SMART data (read with `smartctl -n standby`, so sleeping disks stay asleep).
- **Network**: addresses, routes, firewall rules and name servers.
- **Settings**: the box's database (settings, users, groups, shared folders, apps, jobs, the audit log) and the configuration files it writes, such as `smb.conf`.
- **Logs**: the Log Center's entries of the last 7 days (at most 200 000) and the kernel's last 5000 messages since the last start.
- **App containers**: which containers of the apps exist and their state.
- **Memory dump of the server**: only when a developer asks for it.

Passwords, password hashes, two-factor secrets, passkeys, sessions, private keys, tokens, the configuration of notification channels and passwords in URLs never go in; neither do app data, desktop layouts, notifications, the recycle bin or recent files. A setting the bundle does not know is kept with its value replaced by `(omitted)`, and lines with a password, key or token in the configuration files lose their value. User names, folder names, IP addresses and host names stay readable, because finding a problem usually needs them: look at the file before you share it.

The memory dump is the exception: it holds everything the daemon had in memory, including passwords, keys and other users' sign-ins, and can be as large as the daemon's memory. The dialog warns about it and asks for your password (and the two-factor code, if you sign in with one) before it makes one. Share a dump only with someone you trust, and delete it afterwards.

The box makes the bundle as a job (in the jobs list too) and writes it under `/var/cache/pithyx/support/` on the system disk; it refuses to start without enough free space (`system.support.no_space`). The box keeps one bundle: making a new one replaces the old one, and a second job while one runs is refused (`system.support.busy`). **Download** saves the zip file `pithyx-support-<host>-<date>-<time>.zip`; it stays on the box for one hour or until **Delete from the box**, and is gone after a restart. The box never sends it anywhere: you share the file yourself. Every bundle is recorded in the audit log with its parts.

The zip holds `manifest.json` (time, host, version, the parts and the files that did not exist) and `failures.json` (what could not be read and why, for example a command missing on the box, or `standby` for a disk that sleeps: it is not woken for its SMART data), then one folder per part: `system/`, `storage/`, `network/`, `configuration/` (with `database/<table>.json`), `logs/` (`log-center.jsonl`, `kernel.txt`), `apps/` and `memory/`.
