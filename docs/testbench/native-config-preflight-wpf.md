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

## Import into a TestBench profile

Use **Connection → MAP / SMD 가져오기**. Choose PLC or SECS, the target TestBench
link in the current test mode, then a local emulator/simulator YAML. The native
device/link names are listed; one selected source resolves its MAP XML, optional
IOConfig, or SMD XML relative to that YAML. You may instead select a standalone
MAP/SMD and uncheck YAML connection settings. The source files are not modified.

Verify the address and port and select whether TestBench replaces the source
device or connects to it. The profile connection topology must match the chosen
relationship. Host/Equipment identity is independent of Active/Passive and is
stored as the optional HSMS option SECS role (host or equipment); old profiles
retain their inferred identity until explicitly changed. The compatibility panel
still limits its comparison to local endpoints; import is a draft, not a network
probe or an authorization to start an external connection.

Search the native catalog and select definitions. MAP block/item addresses and
IO aliases use the native Emulator parser. Currently TestBench can import only
single unscaled bit signals with supported addresses; word data and word-bit
fields (including typical LOT_ID/CARR_ID) are shown but not converted into
boolean signals. SMD uses the native Simulator parser and imports unambiguous
simple message shapes; direction and W-bit are shown in the definition title
for review, not forced into workflow execution or auto-reply. Arrays, dynamic
lists, ambiguous SxFy, unsupported fixed-length ASCII and other unrepresentable
shapes are displayed as reference only. Existing definitions are never silently
overwritten. Importing an SMD does not set default automatic response behavior.

Preview validates the complete new copy, then explicitly save to a new local
profile file outside the installed sample folder. The original profile,
source files, safety flags and scenarios are retained. New profile IDs avoid
stale per-profile local overrides; review other link addresses before running.
Source snapshots are rechecked before preview and save. If a file changes,
read the definition again. Provenance records basenames and SHA-256 content
hashes in the link note (no absolute file paths or raw contents).
Connections are not started by importing. Connect All validates candidate
settings before starting any link. HSMS shows Select and communication
establishment separately; a live customer connection still requires actual
endpoint validation by the operator.