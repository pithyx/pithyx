---
question: 'Can I run Pithyx in a virtual machine?'
category: hardware
tags: [vm, proxmox, virtual machine, qemu, kvm, hypervisor, virtualization]
order: 60
status: ready
---

Yes. It is tested with QEMU and KVM, Proxmox VE among them; other hypervisors have not been tested. The virtual machine needs UEFI firmware with Secure Boot off, at least 2 GB of memory, a system disk of at least 32 GB and disks of its own for pools, best whole disks passed through. The image starts as a virtual CD.

Details: [Pithyx in a virtual machine](/docs/install/virtual-machine/).
