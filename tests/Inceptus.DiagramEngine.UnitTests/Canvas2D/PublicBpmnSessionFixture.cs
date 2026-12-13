using Inceptus.DiagramEngine.Bpmn;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Creation;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Properties;
using System.Collections.Immutable;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

/// <summary>Test setup for exercising the public 2.0 contracts with the real BPMN pipeline.</summary>
internal sealed class PublicBpmnSessionFixture : IAsyncDisposable
{
    private PublicBpmnSessionFixture(IDiagramSession session, DiagramSessionStage4Tests.Surface surface)
    { Session = session; Surface = surface; }
    internal IDiagramSession Session { get; }
    internal DiagramSessionStage4Tests.Surface Surface { get; }
    internal DocumentGuard Guard => Session.CaptureState().Guards.Document.Value.Value;
    internal ViewGuard View => Session.CaptureState().Guards.View.Value.Value;
    internal DocumentSnapshot Snapshot => Session.Documents.Capture().Value.Value.Document;
    // Lower-layer geometry assertions use the canonical Scene; operations still enter through
    // public facets or the same surface input port used by DiagramCanvas.
    internal Inceptus.DiagramEngine.Canvas2D.Scene.Canvas2DScene Scene => DiagramSessionFactory.Resolve(Session).CaptureState().CurrentScene!;
    internal EditingSessionState State => DiagramSessionFactory.Resolve(Session).CaptureState();
    internal TargetRef.Visual Target(VisualStateId id)
    {
        var visual = Snapshot.VisualModel.VisualStates.Single(v => v.Id == id);
        return new(id, visual.SemanticElementId, Snapshot.SemanticModel.TryGetElement(visual.SemanticElementId, out _)
            ? SemanticOwnerKind.Element : SemanticOwnerKind.Relationship);
    }
    internal VisualStateId[] SelectionIds => Session.CaptureState().Selection.Value.Value.Representations.OfType<TargetRef.Visual>().Select(v => v.Id).ToArray();
    internal async Task SetViewportAsync(double zoom, VectorD pan)
    {
        Assert.True((await Session.Viewport.ApplyAsync(new ViewportIntent.Set(new(zoom, pan)), View)).Value.HasValue);
        await IdleAsync();
    }
    internal async Task SelectAsync(params VisualStateId[] ids)
    {
        var targets = ids.Select(Target).Cast<TargetRef>().ToArray();
        var current = Session.CaptureState().Selection.Value.Value.Representations;
        var removed = current.Except(targets).ToArray();
        if (removed.Length > 0) Assert.True((await Session.Selection.SetAsync(new(SelectionMode.Remove, [.. removed]), View)).Value.HasValue);
        var added = targets.Except(current).ToArray();
        if (added.Length > 0) Assert.True((await Session.Selection.SetAsync(new(SelectionMode.Add, [.. added]), View)).Value.HasValue);
        await IdleAsync();
    }
    internal async Task PointerAsync(DiagramPointerKind kind, PointD documentPoint, bool control = false, long pointerId = 1, int? buttons = null)
    {
        var point = Scene.ViewportTransform.TransformPoint(documentPoint);
        await DiagramSessionFactory.Resolve(Session).DeliverHostingPointerAsync(Surface,
            Session.CaptureState().SurfaceInfo.Value.Value.Lease.Generation,
            new(kind, pointerId, 0, buttons ?? (kind is DiagramPointerKind.Down or DiagramPointerKind.Move ? 1 : 0), true,
                point.X, point.Y, 0, 0, false, control, false, false, 1), CancellationToken.None);
    }
    internal async Task ClickAsync(PointD point, bool control = false)
    {
        await PointerAsync(DiagramPointerKind.Down, point, control);
        await PointerAsync(DiagramPointerKind.Up, point, control);
        await IdleAsync();
    }

    internal async Task SurfacePointerAsync(DiagramPointerKind kind, PointD css, int button = 0, int buttons = 1,
        long pointer = 1, long capture = 1, bool touch = false)
    {
        var origin = Surface.Measurement.Origin;
        await DiagramSessionFactory.Resolve(Session).DeliverHostingPointerAsync(Surface,
            Session.CaptureState().SurfaceInfo.Value.Value.Lease.Generation,
            new(kind, pointer, button, buttons, true, css.X + origin.X, css.Y + origin.Y,
                0, 0, false, false, false, false, capture, touch), CancellationToken.None);
    }
    internal ValueTask WheelAsync(double x, double y) => DiagramSessionFactory.Resolve(Session).DeliverHostingWheelAsync(Surface,
        Session.CaptureState().SurfaceInfo.Value.Value.Lease.Generation, x, y, 0, false, CancellationToken.None);

    internal async Task CancelToolAsync()
    {
        var interaction = Session.CaptureState().Interaction;
        if (interaction.IsAvailable)
            Assert.Equal(OperationStatus.Succeeded, (await Session.Editing.CancelAsync(interaction.Value.Value)).Status);
        await IdleAsync();
    }
    internal async Task ActivateAsync(ToolboxItemId tool)
    {
        // A host changes tools by explicitly cancelling the previous issued interaction.
        await CancelToolAsync();
        Assert.Equal(OperationStatus.Succeeded, (await Session.Toolbox.ActivateAsync(new(tool, ActionArguments.Empty), View)).Status);
        await IdleAsync();
    }

    internal static async Task<PublicBpmnSessionFixture> CreateAsync(DocumentSnapshot snapshot, GridSettings? grid = null,
        NativeAccessMode access = NativeAccessMode.Editable, bool proportionalText = false)
    {
        var c = BpmnPlugin.CreateContributions(new());
        var contributions = new DiagramContributions(c.CommandHandlers, c.CommandValidators, c.HistoryPolicies, c.AnchorPolicies,
            c.DocumentTemplates.Add(new(new Template(snapshot))), c.ModelValidation.Rules, c.NativeActions, c.NativeProperties,
            [new(c.Toolbox.Groups, c.Toolbox.Items, c.Toolbox.Sections, c.Toolbox.ConnectionItems)], c.Placement.Registrations,
            c.Deletion.Registrations, c.Navigation.Registrations, c.Reconnection.Registrations, c.Connections.Registrations,
            c.PresentationViews, c.Profiles.Definitions, c.SpatialEdits.Registrations, c.ProfileViews, c.Pipeline);
        var created = await new DiagramSessionFactory().CreateAsync(new(access, contributions, new())
        { Preferences = new(grid ?? new() { ShowGrid = false, SnapToGrid = false }) });
        Assert.Equal(OperationStatus.Succeeded, created.Status);
        var session = created.Value.Value;
        var surface = new DiagramSessionStage4Tests.Surface { Measurement = new(new(0, 0), new(1920, 1080), 1) };
        if (proportionalText) surface.Execution.MeasurementProvider = ProportionalMeasurement;
        var fixture = new PublicBpmnSessionFixture(session, surface);
        try
        {
            Assert.Equal(OperationStatus.Succeeded, (await DiagramSessionFactory.Resolve(session).AttachHostingSurfaceAsync(surface)).Status);
            var installed = await session.Documents.CreateAsync(new("test:regression", ActionArguments.Empty, new()),
                new DocumentInstallationExpectation.Empty(session.CaptureState().Guards.Session.Value.Value));
            Assert.True(installed.Status == OperationStatus.Succeeded, string.Join(";", installed.Diagnostics.Select(d => d.Code + ": " + d.Message)));
            await fixture.IdleAsync();
            return fixture;
        }
        catch { await fixture.DisposeAsync(); throw; }
    }
    internal async Task IdleAsync()
    {
        var idle = await Session.WaitForIdleAsync(new(Guard.AttachmentId, Timeout: TimeSpan.FromSeconds(10),
            Stages: IdleStages.Session | IdleStages.Runtime | IdleStages.Frame));
        Assert.True(idle.Status == OperationStatus.Succeeded, idle.Status + ": " + string.Join(";", idle.Diagnostics));
    }
    internal async Task<Operation<CommitReceipt>> ExecuteAsync(ICommand command)
    {
        var operation = await Session.Commands.ExecuteAsync(command, Guard);
        if (operation.Commit.HasValue) await IdleAsync();
        return operation;
    }
    internal async Task<Operation<ActionOutcome>> InvokeAsync(string actionId, bool selected = false, string? variant = null, TargetRef? target = null)
    {
        var state = Session.CaptureState();
        var context = await Session.Contexts.ResolveAsync(new ContextRequest.Exact(selected ? state.Selection.Value.Value.Representations : [target ?? new TargetRef.Background(View)], Guard,
            ContextUse.NativeActions, View, state.Guards.Selection.Value.Value, state.Guards.Geometry.Value.Value));
        Assert.Equal(OperationStatus.Succeeded, context.Status);
        try
        {
            var catalog = await Session.Actions.GetAsync(context.Value.Value.Token, new());
            Assert.Equal(OperationStatus.Succeeded, catalog.Status);
            var action = Assert.Single(catalog.Value.Value.Actions, a => a.Key.ActionId == actionId && a.Key.VariantKey == variant);
            Assert.NotNull(action.Token);
            var result = await Session.Actions.InvokeAsync(action.Token, ActionArguments.Empty);
            if (result.Commit.HasValue) await IdleAsync();
            return result;
        }
        finally { await Session.Contexts.ReleaseAsync(context.Value.Value.Token); }
    }
    internal async Task<ImmutableArray<ActionDescriptor>> ActionsAsync(TargetRef target)
    {
        var state = Session.CaptureState();
        var context = await Session.Contexts.ResolveAsync(new ContextRequest.Exact([target], Guard,
            ContextUse.NativeActions, View, state.Guards.Selection.Value.Value, state.Guards.Geometry.Value.Value));
        Assert.Equal(OperationStatus.Succeeded, context.Status);
        try
        {
            var catalog = await Session.Actions.GetAsync(context.Value.Value.Token, new());
            Assert.Equal(OperationStatus.Succeeded, catalog.Status);
            return catalog.Value.Value.Actions;
        }
        finally { await Session.Contexts.ReleaseAsync(context.Value.Value.Token); }
    }
    internal async Task<Operation<ActionOutcome>> InvokeAtAsync(PointD documentPoint, string actionId, string? variant = null)
    {
        var state = Session.CaptureState();
        var css = Scene.ViewportTransform.TransformPoint(documentPoint);
        var origin = Surface.Measurement.Origin;
        var context = await Session.Contexts.ResolveAsync(new ContextRequest.Pointer(
            new(state.SurfaceInfo.Value.Value.Lease, new(css.X + origin.X, css.Y + origin.Y)), state.Guards.Geometry.Value.Value));
        Assert.Equal(OperationStatus.Succeeded, context.Status);
        try
        {
            var catalog = await Session.Actions.GetAsync(context.Value.Value.Token, new());
            Assert.Equal(OperationStatus.Succeeded, catalog.Status);
            var action = Assert.Single(catalog.Value.Value.Actions, a => a.Key.ActionId == actionId && a.Key.VariantKey == variant);
            Assert.NotNull(action.Token);
            var result = await Session.Actions.InvokeAsync(action.Token, ActionArguments.Empty);
            if (result.Commit.HasValue) await IdleAsync();
            return result;
        }
        finally { await Session.Contexts.ReleaseAsync(context.Value.Value.Token); }
    }
    internal async Task<PropertySheet> InspectAsync(TargetRef target)
    {
        var result = await Session.Properties.InspectAsync(new PropertyTarget.Native(target,
            Session.CaptureState().Guards.Geometry.Value.Value), Guard);
        Assert.Equal(OperationStatus.Succeeded, result.Status);
        return result.Value.Value;
    }
    internal async Task<Operation<EditOutcome>> SetPropertyAsync(TargetRef target, string field, PropertyValue value)
    {
        var sheet = await InspectAsync(target);
        Assert.NotNull(sheet.Edit);
        var result = await Session.Editing.ApplyAsync(new EditIntent.ApplyProperties(sheet.Edit,
            new(ImmutableDictionary<string, PropertyValue>.Empty.Add(field, value))), new EditGuard.Document(sheet.Guard));
        if (result.Commit.HasValue) await IdleAsync();
        Session.Properties.Release(sheet.Edit);
        return result;
    }
    internal async Task<bool> IsActionAvailableAsync(string actionId)
    {
        var state = Session.CaptureState();
        var context = await Session.Contexts.ResolveAsync(new ContextRequest.Exact(state.Selection.Value.Value.Representations, Guard,
            ContextUse.NativeActions, View, state.Guards.Selection.Value.Value, state.Guards.Geometry.Value.Value));
        Assert.Equal(OperationStatus.Succeeded, context.Status);
        try
        {
            var catalog = await Session.Actions.GetAsync(context.Value.Value.Token, new());
            Assert.Equal(OperationStatus.Succeeded, catalog.Status);
            var matches = catalog.Value.Value.Actions.Where(a => a.Key.ActionId == actionId).ToArray();
            Assert.All(matches.Where(a => !a.Available), a => Assert.Null(a.Token));
            return matches.Any(a => a.Available);
        }
        finally { await Session.Contexts.ReleaseAsync(context.Value.Value.Token); }
    }
    internal async Task UndoAsync()
    {
        Assert.Equal(OperationStatus.Succeeded, (await Session.History.UndoAsync(Session.CaptureState().Guards.History.Value.Value)).Status);
        await IdleAsync();
    }
    internal async Task RedoAsync()
    {
        Assert.Equal(OperationStatus.Succeeded, (await Session.History.RedoAsync(Session.CaptureState().Guards.History.Value.Value)).Status);
        await IdleAsync();
    }
    public ValueTask DisposeAsync() => Session.DisposeAsync();
    // Same deterministic synthetic metrics used by the legacy native label regressions.
    private static Inceptus.DiagramEngine.Canvas2D.Rendering.Interop.Canvas2DTextMeasurementInteropResult ProportionalMeasurement(
        Inceptus.DiagramEngine.Canvas2D.Rendering.Interop.Canvas2DTextMeasurementRequestData request)
    {
        var width = request.Text.Sum(character => request.FontSize * (character switch
        {
            ' ' => .33,
            >= 'A' and <= 'Z' => .62,
            >= 'a' and <= 'z' => .54,
            >= '0' and <= '9' => .55,
            _ => .58
        }));
        var ascent = request.FontSize * .75;
        var descent = request.FontSize * .25;
        return new()
        {
            Succeeded = true,
            Width = width,
            Ascent = ascent,
            Descent = descent,
            LineHeight = request.LineHeight,
            BoundingX = 0,
            BoundingY = -ascent,
            BoundingWidth = width,
            BoundingHeight = ascent + descent,
            ResolvedFontIdentity = request.FontIdentity + "@" + request.FontVersion
        };
    }
    private sealed class Template(DocumentSnapshot snapshot) : INativeDocumentTemplate
    {
        public DocumentTemplateDescriptor Descriptor { get; } = new("test:regression", "Regression fixture");
        public DocumentTemplateResult Create(ActionArguments arguments, IDocumentCreationIdentityProvider identities) => new DocumentTemplateResult.Created(snapshot);
    }
}
