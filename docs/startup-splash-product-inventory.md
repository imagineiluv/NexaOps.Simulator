# Desktop product startup artwork (#181)

## Verified source mapping, 2027-01-02

Approved `Nexa-Splash-21.zip` SHA-256 `FF9CF2896D476811C84F1A066CEEC71A770F6BEF9CFBC5105A3EC18629076D88`. Only the exact product's finished 960 x 540 JPEG is embedded; CLI projects are excluded. The two existing desktop launchers already call StartupImage.Show; the default-build image mapping was missing unless an external directory was supplied. Explicit external image override remains supported and the package default is used when that directory has no product image. MSBuild evaluation of default, exact override, and missing override each checks one embedded resource and image digest. Native compiled resource and startup behavior remain separate release gates.

| Product image | Repository / application candidate | Status |
|---|---|---|
| NexaEmulator | NexaOps.Simulator / NexaEmulator.Desktop | WPF default mapping; native qualification pending |
| NexaOps.Simulator | NexaOps.Simulator / NexaSimulator.Desktop | WPF default mapping; native qualification pending |
| NexaTestBench (separate approved art) | NexaOps.Simulator / NexaTestBench.Desktop | Existing exact dedicated resource; previous package verification; wider startup gate pending |
| NexaCoder | NexaCoder / NexaCoder.Desktop (WinExe, .NET Framework 4.8) | Desktop integration pending; CLI excluded |
| NexaOps.Studio | NexaOps.Studio / LogicStudio.Wpf, MotionStudio.Wpf, VisionStudio.Wpf | Three WinExe candidates; confirm common branding and package IDs before activation |
| NexaOne.STK | NexaOne.STK / NexaOne.STK.WinForms | Desktop candidate; package test pending |
| NexaOne.CCS | NexaOne.CCS / NexaOne.CCS.WinForms | Desktop candidate; package test pending |
| NexaLink | NexaLink / NexaLink.Desktop | Multi-target desktop candidate; OS and app startup lifecycle require review |
| NexaLauncher | NexaLauncher / NexaLauncher.Agent | Agent Exe; no desktop project identified in inspected tree; verify service/CLI before excluding |
| NexaFramework, NexaUI | NexaFramework / component and design libraries | No standalone shipped GUI established; do not show splash for UI libraries |
| NexaLogic, NexaGEM, NexaDB, NexaVision, NexaMotion | Respective repositories / driver and library project trees | No production desktop executable established; inspect deployment before including |
| NexaSecs | NexaGEM and NexaOps.Simulator shared SECS code; no standalone repository in audited list | No separate deployed GUI established |
| NexaOne.MES, NexaGroupware, NexaCRM | Server/web module projects | Desktop splash not established; do not attach to server |
| NexaPulse, NexaOffice | No matching repo in audited account list | Unverified mapping; do not invent target |

The inventory is a candidate audit, not proof of release. WinForms, mixed-DPI multi-monitor, first-render vs heavy startup, duplicate execution, failure/cancel, and package/CLI tests remain required. Do not close umbrella #181 based on source mapping alone.
