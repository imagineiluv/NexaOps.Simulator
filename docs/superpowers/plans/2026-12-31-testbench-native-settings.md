# Native settings import implementation plan
Goal: connect native definitions to editable, checked TestBench profiles.
1. Add explicit HSMS identity option and runtime support; verify validation and paired native connections.
2. Add single protocol inspection and device selection from bounded YAML. Keep prior read-only preflight compatible.
3. Native catalog projection, safe source snapshot tracking, checked transfer to new profile; test bit and SMD import, collisions, stale sources.
4. Entry point and modal dialog with existing settings paths, direct file selection, catalog search and explicit preview/save; wire to selected profile/mode.
5. Validate all configured links before opening any, preserve run/caution guards; regression builds and native loopback tests; remote branch only after verified.