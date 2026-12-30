# TestBench native simulator compatibility preflight

In the WPF **PLC / SECS settings** page, choose the local emulator and
simulator YAML paths. Explicitly read both files (or save your changes in
their respective tabs) before opening **호환성 사전 점검** (Compatibility preflight).

Enter the exact PLC device name (`devices[].name`) and HSMS link name
(`secs[].name`). The existing SECS tab link name can be copied explicitly.
Click **호환성 사전 점검**. This is an offline inspection of the already-loaded,
unchanged YAML snapshots. Dirty, unread or externally changed files require
a new explicit read or save. The preflight does not automatically read a new
configuration, persist preferences, change an existing profile, run a
validator process, open a simulator editor or connect a socket.

The typed transport candidate shows literal loopback endpoint, protocol,
Listen/Dial role, Device ID and supported HSMS timer options where representable.
The mapping table distinguishes explicit/default settings and MappedTransport,
ReferenceOnly, Unsupported, ReadOnly and Invalid status. The diagnostic table
shows errors, blockers and warnings. `CanMapTransport=true` does **not**
indicate complete behavioral compatibility or a successful connection.
Native MAP/IOConfig/SMD references, runtime workflows, native automatic replies,
link-test scheduling, startup memory, snapshots, fault injection and other
unsupported settings remain outside the TestBench subset.

The display deliberately does not show arbitrary YAML scalars, raw invalid
values, unknown key names, unselected addresses, credential values or native
file reference contents. Referenced artifacts are not opened or applied.
Review their details in the original YAML/native configuration editor.
Results describe the inspected snapshots, and edits/path changes invalidate
the displayed result. No secret material is exported, logged or copied by
this panel.
