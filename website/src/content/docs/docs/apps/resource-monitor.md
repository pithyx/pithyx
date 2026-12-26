---
title: 'Resource Monitor'
description: 'The Resource Monitor app: processor, memory, network, disks, temperatures and processes live, and what the memory of the ZFS cache means.'
status: ready
audience: admin
sidebar:
  order: 24
---

The **Resource Monitor** shows live what the box is busy with: processor, memory, network, disks, temperatures and the running programs. It helps when the box is slow, loud or warm. It is for administrators.

## What it shows

![The Resource Monitor, Overview, with CPU and its cores, memory with the ZFS cache, network and the disks during a scrub, and the temperatures](../../../../assets/screenshots/monitor-performance.webp)

_The charts of the last hour, here with a scrub in its last quarter._

The Resource Monitor's navigation has **Overview**, **CPU**, **Memory**, **Disks**, **Network**, **Temperatures** and **Processes**; the toolbar sets the time range of the charts (a minute, 10 minutes or an hour) and the status bar shows the uptime and the load. The overview shows CPU and memory, network and disks as totals over every interface and disk, the temperatures and the six processes that use the most CPU now; the other pages show their part, network and disks per device. It samples every second, and only while someone watches it, processes only while the overview or **Processes** is shown; the history is kept in memory for one hour. So the history covers only the time the monitor was open somewhere: nothing is measured while nobody watches, and there is no longer history (a day or a week).

It shows CPU in total and per core, and memory split into Programs, ZFS cache (ARC), Page cache and Free, plus swap. The ZFS cache gives memory back as soon as programs need it. Network traffic is shown per interface, disk reads, writes and busy time per disk (from the kernel's counters, so a sleeping disk stays asleep), and temperatures from the sensors; disk temperatures are not read here. The process list shows name, PID, user, CPU (share of all cores together) and memory, with a filter. Settings > **Info Center** shows version, host name, kernel, CPU, memory and uptime.
