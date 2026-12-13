# Inceptus Diagram Engine

DiagramEngine is a document and Canvas2D engine for BPMN diagrams. The current source implements the 2.0 architecture: a canvas-only Blazor component and explicit session APIs. Applications own every toolbar, toolbox, menu, property dialog, setting and status display.

The 2.0.1 package family includes the canvas-only 2.x API and fixes for BPMN event labels, canvas presentation and the source Demo context menu. Existing 1.2.0 packages and their bundled documentation describe the historical all-in-one modeler. The 2.0 migration requires applications to compose the new public session and canvas APIs.

## Source Demo

[Open BPMN Editor](https://bpmn-editor.inceptus.online)

The hosted editor may run a released version. To explore the current source, build and run `src/Inceptus.DiagramEngine.Demo/Inceptus.DiagramEngine.Demo.csproj` with the SDK pinned in `global.json` (.NET 10):

```powershell
dotnet restore
dotnet build -c Release
dotnet run --project src/Inceptus.DiagramEngine.Demo/Inceptus.DiagramEngine.Demo.csproj -c Release --no-build
```

Open the URL printed by the application:

| Route | Example |
| --- | --- |
| `/` or `/editor` | Editable BPMN session with application-owned controls, properties, contextual/Smart actions, validation, native/BPMN transfer, annotations and artifacts. |
| `/viewer` | A fixed ReadOnly session using the same public API and application-owned controls. |
| `/simulation` | Read-only application integration with selectable samples, contextual inspection, application notes and text/SVG annotations. |
| `/canvas` | Minimal canvas composition, surface resizing/remount, viewport and external-drop examples. |

Use the mode selector to switch workspaces. Editable opens an empty diagram. Read-only and Simulation open the pool example. Simulation also offers order, vertical, diagonal and message-flow examples. Open **Settings** for grid preferences or **Tips & Guides → Demo maintenance** for fixtures, surface controls and measurements.

Hosts can obtain decorative SVG markup through `DiagramEditorIcons.TryGetSvg(key, out svg)` in the Blazor assembly. For example, `diagram:smart-edit` and `diagram:zoom-in` inherit the host’s text colour. BPMN toolbox and Smart-create descriptors carry notation symbol keys for `BpmnToolboxIcons.Render(key)`. The host supplies the control, accessible name, translation and theme.

[`Editor`](src/Inceptus.DiagramEngine.Demo/Demo/Editor.razor), its partial classes and [`EditorModel`](src/Inceptus.DiagramEngine.Demo/Demo/EditorModel.cs) show the complete application workflow. [`CanvasSurfaceDemo`](src/Inceptus.DiagramEngine.Demo/Demo/CanvasSurfaceDemo.razor) is the minimal embedding reference. Demo templates and their contribution composition are application-owned examples, not reusable engine templates.

## Component and dependencies

| Project | Responsibility |
| --- | --- |
| `Inceptus.DiagramEngine.Contracts` | Immutable documents, typed identities, commands, session guards/state and notation-neutral contribution contracts. |
| `Inceptus.DiagramEngine.Runtime` | Native validation/persistence, commands, chronological History and derived processing. |
| `Inceptus.DiagramEngine.Canvas2D` | Managed interaction, hit testing, session implementation, generic Scene rendering, capture/export and PublishedProcess runtime. |
| `Inceptus.DiagramEngine.Blazor` | Canvas-only `DiagramCanvas` and infrastructure registration. |
| `Inceptus.DiagramEngine.Bpmn` | BPMN semantics, commands, properties, native actions and rendering contributions. |
| `Inceptus.DiagramEngine.Organizational` | Optional organizational policy and presentation contributions. |
| `Inceptus.Bpmn.Integration` | BPMN XML conversion/validation and capture-based publication service. |
| `Inceptus.DiagramEngine.Demo` | Source Demo application UI and standalone publication shell. |

The canvas-only RCL is packaged as `Inceptus.DiagramEngine.Blazor`. BPMN hosts using 2.0.1 need matching `Inceptus.DiagramEngine.Blazor` and `Inceptus.Bpmn.Integration` references from an approved source. The seven engine packages use exact matching internal dependency ranges. The old `Inceptus.DiagramEngine.Bpmn.Blazor` source project, `InceptusBpmnModeler`, `IBpmnDocumentEditor` and `IBpmnDiagramPresentation` are removed. JavaScript/font assets now use `_content/Inceptus.DiagramEngine.Blazor/` where appropriate.

Register infrastructure with `AddDiagramEngine(new DiagramEngineOptions()).AddDiagramCanvas()` from `Inceptus.DiagramEngine.Blazor.Composition`. Obtain `IDiagramSessionFactory`, create a session with explicit immutable notation contributions and fixed `NativeAccessMode`, then supply the session to:

```razor
@using Inceptus.DiagramEngine.Blazor.Components

<DiagramCanvas Session="session" AccessibleName="Process diagram"
               Style="width:100%;height:580px" />
```

Here `session` is the application's successfully created `IDiagramSession`. The application owns and asynchronously disposes it. Removing the canvas detaches its surface; it does not dispose the application-owned session. Access mode cannot be changed in place: create a new session for a different mode.

## Public session operations

Use `IDiagramSession` facets for documents, commands, History, navigation, viewport, selection, editing, toolbox, contexts, native actions, properties, validation and presentation. Operations return typed status, diagnostics and any committed receipt. A rendering or host delivery failure must not be interpreted as a rolled-back native commit.

`CaptureState()` returns immutable observable state. `WatchAsync` subscribes with atomic initial replay, versioned notifications and bounded delivery. Overflow is explicit; resubscribe to acquire a coherent current snapshot. Host UI state, drafts, menu layout and application service work stay outside the engine.

Document creation and replacement require an exact `DocumentInstallationExpectation`: the issued `SessionGuard` for an empty session or the current attachment/revision `DocumentGuard` for an active document. Preparation does not reserve the document. The engine validates the guard again at atomic installation so a delayed replacement cannot overwrite newer edits.

Native save captures bytes with a checkpoint. Store the bytes and acknowledge only successful storage; release unused checkpoints. BPMN, graphical and publication exports do not mark a native document saved. Persistent edits use validated commands and the existing chronological Undo/Redo path. Selection, viewport and passive annotations do not create native revisions.

The engine resolves semantic targets and hit-test parts. Applications use issued context/action/property tokens and typed arguments, release them when finished, and handle stale/rejected outcomes. Application actions are implemented by the application against captured targets; they are not arbitrary callbacks executed under engine authority. ReadOnly prevents native mutation while allowing inspection, viewport, validation, capture and passive application presentation.

## Passive annotations and artifacts

`Presentation.ReplaceDecorationsAsync` accepts a frozen batch with an exact `DecorationGuard` and increasing application revision. `ClearDecorationsAsync` retires the content while preserving the high-water mark. The engine validates resources and passive origins; annotations cannot become hit targets, commands or persistent geometry. Applications compose their own text/SVG content and decide when to refresh it.

`Presentation.CaptureAsync` freezes one coherent native revision, view, geometry and required resources. `DiagramGraphicalExporter.ExportAsync` returns SVG or PNG bytes; PNG requires a browser graphics context. `BpmnPublishingService.GenerateAsync` accepts the same capture, publication options and complete `PublishedShellAssets`. Callers own filenames, dialogs and delivery. Native-only graphical export filtering excludes editor feedback and passive application decorations.

BPMN XML conversion uses the bundled OMG BPMN 2.0.2 schemas and explicit conversion diagnostics. It does not claim arbitrary vendor round-trip fidelity. Native `Inceptus.Document` format version 2 and standalone `Inceptus.PublishedProcess` format version 1 remain distinct formats.

## Standalone PublishedProcess

A generated ZIP contains frozen process data, its matching execution runtime, and explicit application-owned HTML/CSS. The Demo supplies its own controls/bootstrap. The engine runtime does not locate controls or create toolbar/status DOM.

The application mounts `InceptusPublishedProcess.mount({ canvas, process })` and checks its result. The immutable handle offers state/observation, Start activation, reset, viewport operations, engine-issued anchors and disposal. It owns execution state, geometry validation, token timing and canvas lifecycle; the shell owns buttons, labels and status presentation. Dispose both shell subscriptions/listeners and the runtime when the viewer closes.

PublishedProcess is a simplified offline animation, not a workflow server or the future SimulationEngine. Frozen routes, Activity/message/gateway/boundary behavior and native immutability are preserved. Keep all generated archive resources together; independently exchanging runtimes and data is unsupported.

## Support limits

The supported hosting target is standalone Blazor WebAssembly. Interactive Server, arbitrary browser/device combinations, production workflow execution and cross-version API compatibility are not established. Renderer completion does not prove physical browser paint. Physical mobile devices, touchscreens and laptop touchpads require separate device acceptance; simulated pointer tests do not establish that support.

First-party code is licensed under [MIT](LICENSE), Copyright (c) 2026 Inceptus Robert Prokopczuk. Redistributed material retains its own terms; see [third-party notices](THIRD-PARTY-NOTICES.md), including the bundled DejaVu font license. [Release notes](RELEASE-NOTES.md) preserve released history and do not claim a new package publication.
