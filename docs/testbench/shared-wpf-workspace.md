# TestBench shared WPF workspace (linear-controller phase)

## Shared rendering and theme
The .NET 10 TestBench WPF project compiles the actual `NexaEmulator.Desktop/Controls/WorkflowCanvas.cs` and `NexaEmulator.Core/Workflows/EdgeRoute.cs` used by the existing desktop Emulator and Simulator. `TESTBENCH_CANVAS` only selects a TestBench adapter namespace and icon implementation. The existing Emulator and `SECS_CANVAS` branches remain independent .NET Framework 4.8/VS2019-compatible source. There is no copied renderer or new execution engine.

The actual common `NexaOps.Common.Wpf/Themes/Light.xaml`, `Dark.xaml`, and `Controls.xaml` plus accessibility helpers are compiled into the modern WPF application. Existing TestBench resource names alias the shared palette; its specialized data grids and charts retain their own templates. The bundled `NexaFramework.Design.Wpf.dll` targets .NET Framework 4.8 and the pinned modern Framework source has no WPF Design project. The modern canvas uses native vector icons with equivalent semantics, not that incompatible binary or inferred verdicts.

## Work surfaces
- Upper run toolbar still calls the original explicit start/repeat/group/stop/residual-off guards; actual current link state is shown, with a shortcut to the complete connection screen.
- Left group filter, search within current group and explicit scenario skip settings remain separate from selection and execution. Search never changes batch scope.
- Center shows the selected validated mode/scenario's real visible plan, optionally the existing sequence chart. Links between nodes represent only linear order. Panning, zoom, fitting, selection and visual node dragging have no execution effect.
- The right existing plan details, expected criteria, timing, actual evidence and explicitly requested manual response remain bound to the same selected row. The lower tabs expose actual communication log, actual recorded verdict/evidence (blank when unrecorded) and existing PLC signal chart; planned versus observed signal handling is unchanged.
- The window preferences file persists local pane widths, selected center/lower tab, zoom, and existing theme/window placement. Per-node visual placement is temporary; the source profile stores execution sequence, not map coordinates.

## Authoritative draft
The offline editor shares the canvas and displays the same ordered `WorkflowDraftWorkspace` steps as its keyboard-accessible left list. A card's `step:<original-index>` resolves the current loaded draft/plan's original zero-based index; this is not a persisted global ID. Reordering, adding or deleting uses the existing authoritative draft mutation and reference reindexing. Mode-excluded nodes remain visible in the draft but have no execution-order edge. Invalid drafts have validation warnings; their draft edges are not accepted runtime graphs. Node position dragging is purely visual. Inspector Apply uses existing field patching, undo/redo, validation and guarded atomic Save/Save As; the main screen opens a saved profile only on explicit request.

Actual result icons and text derive only from the current run's original-index records; PASS is green only for actual Pass and SKIP/Unchecked or Stopped are never Pass. Current active runtime index comes from the existing runner, not a simulated timeline. A preview or editor never touches equipment.

This phase does not add dynamic branch execution, predicate retries, parallel edges or graph-based runtime authorization. It preserves existing linear scenario semantics. Any later bounded compiler capability must enter via a reviewed separate draft, not via drawing arbitrary edges.
