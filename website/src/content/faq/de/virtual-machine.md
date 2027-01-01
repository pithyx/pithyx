---
question: 'Kann ich Pithyx in einer virtuellen Maschine betreiben?'
category: hardware
tags: [vm, proxmox, virtuelle maschine, qemu, kvm, hypervisor, virtualisierung]
order: 60
status: ready
---

Ja. Getestet ist es mit QEMU und KVM, darunter Proxmox VE; andere Hypervisoren sind nicht getestet. Die virtuelle Maschine braucht UEFI-Firmware mit ausgeschaltetem Secure Boot, mindestens 2 GB Arbeitsspeicher, eine Systemplatte ab 32 GB und eigene Platten für Pools, am besten ganze Platten, die du durchreichst. Das Image startet als virtuelle CD.

Details: [Pithyx in einer virtuellen Maschine](/de/docs/install/virtual-machine/).
