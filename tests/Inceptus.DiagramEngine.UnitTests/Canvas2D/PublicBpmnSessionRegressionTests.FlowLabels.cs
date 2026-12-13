using Inceptus.DiagramEngine.Bpmn;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Presentation;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Routing;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Demo.Demo;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Fact]
    public async Task PoolSampleHasExplicitParticipantsAndPreparesThroughPublicSession()
    {
        var initial = (await BpmnPoolDemoStartupDocumentProvider.GetInitialDocumentAsync()).CaptureSnapshot();
        Assert.Null(initial.VisualModel.RoutingScopes);
        Assert.Empty(initial.VisualModel.DocumentRoutingStates);
        Assert.Empty(initial.SemanticModel.Relationships);
        Assert.Single(initial.SemanticModel.Elements, element => element.TypeId == BpmnSemanticTypes.Participant);
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(initial);
        Assert.Equal(12, fixture.State.ProjectedGraph!.Nodes.Length);
        Assert.IsType<ProcessScopePresentationContext>(fixture.State.PresentationContext);
        Assert.Equal(0, fixture.Session.CaptureState().History.EntryCount);
        Assert.Equal(initial.VisualModel.VisualStates.AsEnumerable(), fixture.Snapshot.VisualModel.VisualStates);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FlowNameSetRenameClearAndHistoryPreserveEndpointsAndGeometry(bool message)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(message ? A22ViewSnapshot() : await Inceptus.DiagramEngine.Tests.Support.NativeBpmnTestPipeline.FreshDemoSnapshotAsync());
        var flowId = message ? new SemanticElementId("a22:properties:message") : BpmnDemoPipeline.ThirdSequenceFlowId;
        var visualId = message ? new VisualStateId("a22:properties:message-visual") : fixture.Snapshot.VisualModel.VisualStates.Single(v => v.SemanticElementId == flowId).Id;
        if (message)
        {
            var sourceAnchor = new ConnectorAnchorId("a22:properties:source");
            var targetAnchor = new ConnectorAnchorId("a22:properties:target");
            Assert.True((await fixture.ExecuteAsync(new AddConnectorAnchorCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
                A22ViewTaskVisualId, sourceAnchor, ConnectorAnchorSide.Bottom, ConnectorAnchorRole.Source, 0))).Commit.HasValue);
            Assert.True((await fixture.ExecuteAsync(new AddConnectorAnchorCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
                new("a22:host:peer-task-visual"), targetAnchor, ConnectorAnchorSide.Top, ConnectorAnchorRole.Target, 0))).Commit.HasValue);
            Assert.True((await fixture.ExecuteAsync(new CreateBpmnMessageFlowCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
                flowId, visualId, A22ViewTaskId, new("a22:host:peer-task"), sourceAnchor, targetAnchor))).Commit.HasValue);
        }
        var originalFlow = fixture.Snapshot.SemanticModel.Relationships.Single(r => r.Id == flowId);
        string? previous = originalFlow.Properties.TryGetValue(BpmnSemanticProperties.Name, out var initialName) ? initialName.TextValue : null;
        foreach (var name in new[] { "Order submitted", "Order received", string.Empty })
        {
            var sheet = await fixture.InspectAsync(fixture.Target(visualId));
            Assert.Empty(sheet.AllowedTypes);
            var field = Assert.Single(sheet.Fields.Where(f => !f.Id.StartsWith("visual:", StringComparison.Ordinal)));
            Assert.Equal("name", field.Id);
            Assert.False(field.ReadOnly);
            fixture.Session.Properties.Release(sheet.Edit!);
            var before = fixture.Snapshot;
            var history = fixture.Session.CaptureState().History;
            Assert.True((await fixture.SetPropertyAsync(fixture.Target(visualId), "name", PropertyValue.FromText(name))).Commit.HasValue);
            Assert.Equal(before.Revision.Increment(), fixture.Snapshot.Revision);
            Assert.Equal(history.EntryCount + 1, fixture.Session.CaptureState().History.EntryCount);
            Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), fixture.Snapshot.VisualModel.VisualStates);
            Assert.Equal(before.VisualModel.EnumerateConnectorRoutingRecords(), fixture.Snapshot.VisualModel.EnumerateConnectorRoutingRecords());
            AssertName(name.Length == 0 ? null : name);
            await fixture.UndoAsync();
            AssertName(previous);
            await fixture.RedoAsync();
            previous = name.Length == 0 ? null : name;
            AssertName(previous);
        }
        void AssertName(string? expected)
        {
            var flow = fixture.Snapshot.SemanticModel.Relationships.Single(r => r.Id == flowId);
            Assert.Equal(originalFlow.SourceId, flow.SourceId);
            Assert.Equal(originalFlow.TargetId, flow.TargetId);
            Assert.Equal(expected, flow.Properties.TryGetValue(BpmnSemanticProperties.Name, out var value) ? value.TextValue : null);
        }
    }

    [Theory]
    [InlineData("demo:bpmn:sequence-flow:event-based-gateway-to-message", "Message", 45d)]
    [InlineData("demo:bpmn:sequence-flow:event-based-gateway-to-timer", "Timeout", -45d)]
    public async Task DemoEventBranchesRenderAuthoredLabelsWithoutChangingTheDocument(string relationshipId, string expectedName, double offsetY)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(await Inceptus.DiagramEngine.Tests.Support.NativeBpmnTestPipeline.FreshDemoSnapshotAsync(), proportionalText: true);
        var before = fixture.Snapshot;
        var flowId = new SemanticElementId(relationshipId);
        Assert.Equal(expectedName, before.SemanticModel.Relationships.Single(r => r.Id == flowId).Properties[BpmnSemanticProperties.Name].TextValue);
        var visual = before.VisualModel.VisualStates.Single(v => v.SemanticElementId == flowId);
        Assert.True(ConnectorLabelPlacement.TryRead(visual.Properties, out var placement));
        Assert.Equal(new ConnectorLabelPlacement(0, new VectorD(90, offsetY)), placement);
        var label = Assert.Single(fixture.State.ProjectedGraph!.Labels, item => item.Source.SemanticElementId == flowId);
        Assert.Equal(expectedName, label.Text);
        Assert.NotNull(label.ConnectorPlacement);
        var bounds = SequenceFlowLabelBounds(fixture, visual.Id);
        Assert.True(bounds.Width > 0);
        Assert.DoesNotContain(fixture.Scene.Items, item => item.Layer == Canvas2DSceneLayer.Label &&
            item.Origin.VisualStateId == BpmnDemoPipeline.EventBasedGatewayVisualId && bounds.Intersects(item.Bounds));
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(0, fixture.Session.CaptureState().History.EntryCount);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SequenceFlowContextResetPreservesExactManualStateAndSemanticGeometry(bool labelOrigin, bool oldMidpointValues)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(await Inceptus.DiagramEngine.Tests.Support.NativeBpmnTestPipeline.FreshDemoSnapshotAsync());
        var flowId = BpmnDemoPipeline.ThirdSequenceFlowId;
        var visualId = fixture.Snapshot.VisualModel.VisualStates.Single(v => v.SemanticElementId == flowId).Id;
        Assert.True((await fixture.SetPropertyAsync(fixture.Target(visualId), "name", PropertyValue.FromText("Approved"))).Commit.HasValue);
        var automatic = SequenceFlowLabelBounds(fixture, visualId);
        Assert.DoesNotContain(await fixture.ActionsAsync(fixture.Target(visualId)), a => a.Key.ActionId == "diagram:reset-connector-label");
        var manual = oldMidpointValues ? ConnectorLabelPlacement.Default : new ConnectorLabelPlacement(.7, new(12, 64));
        Assert.True((await fixture.ExecuteAsync(new MoveLabelCommand(fixture.Guard.DocumentId, fixture.Guard.Revision, visualId, manual))).Commit.HasValue);
        var manualBounds = SequenceFlowLabelBounds(fixture, visualId);
        Assert.NotEqual(automatic, manualBounds);
        var context = await ResolveFlowContextAsync(fixture, visualId, labelOrigin);
        Assert.Equal(fixture.Target(visualId), Assert.Single(context.Targets));
        var actions = (await fixture.Session.Actions.GetAsync(context.Token, new())).Value.Value.Actions;
        var reset = Assert.Single(actions, a => a.Key.ActionId == "diagram:reset-connector-label");
        Assert.NotNull(reset.Token);
        var before = fixture.Snapshot;
        var history = fixture.Session.CaptureState().History;
        var oldScene = fixture.Scene;
        var task = fixture.Scene.Items.Last(item => item.Layer == Canvas2DSceneLayer.Content && item.Origin.VisualStateId == BpmnDemoPipeline.TaskVisualId);
        await fixture.PointerAsync(DiagramPointerKind.Move, Center(task.Bounds), buttons: 0);
        Assert.NotSame(oldScene, fixture.Scene);
        var result = await fixture.Session.Actions.InvokeAsync(reset.Token, ActionArguments.Empty);
        Assert.True(result.Commit.HasValue, string.Join(";", result.Diagnostics));
        await fixture.IdleAsync();
        await fixture.Session.Contexts.ReleaseAsync(context.Token);
        Assert.Equal(before.Revision.Increment(), fixture.Snapshot.Revision);
        Assert.Equal(history.EntryCount + 1, fixture.Session.CaptureState().History.EntryCount);
        Assert.Equal(before.SemanticModel.Relationships.AsEnumerable(), fixture.Snapshot.SemanticModel.Relationships);
        Assert.Equal(before.SemanticModel.Elements.AsEnumerable(), fixture.Snapshot.SemanticModel.Elements);
        foreach (var old in before.VisualModel.VisualStates)
        {
            var current = fixture.Snapshot.VisualModel.VisualStates.Single(v => v.Id == old.Id);
            if (old.Id != visualId) { Assert.Equal(old, current); continue; }
            Assert.Equal(old.Route, current.Route);
            Assert.Equal(old.ConnectorAnchors, current.ConnectorAnchors);
            Assert.Equal(old.SourceAnchorId, current.SourceAnchorId);
            Assert.Equal(old.TargetAnchorId, current.TargetAnchorId);
            Assert.Equal(old.Position, current.Position);
            Assert.Equal(old.Size, current.Size);
            Assert.False(ConnectorLabelPlacement.TryRead(current.Properties, out _));
        }
        Assert.Equal(automatic, SequenceFlowLabelBounds(fixture, visualId));
        Assert.DoesNotContain(await fixture.ActionsAsync(fixture.Target(visualId)), a => a.Key.ActionId == "diagram:reset-connector-label");
        await fixture.UndoAsync();
        Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), fixture.Snapshot.VisualModel.VisualStates);
        Assert.Equal(manualBounds, SequenceFlowLabelBounds(fixture, visualId));
        Assert.Contains(await fixture.ActionsAsync(fixture.Target(visualId)), a => a.Key.ActionId == "diagram:reset-connector-label" && a.Available);
        await fixture.RedoAsync();
        Assert.Equal(automatic, SequenceFlowLabelBounds(fixture, visualId));
        Assert.False(ConnectorLabelPlacement.TryRead(fixture.Snapshot.VisualModel.VisualStates.Single(v => v.Id == visualId).Properties, out _));
        var sheet = await fixture.InspectAsync(fixture.Target(visualId));
        Assert.Equal("Approved", sheet.Fields.Single(f => f.Id == "name").Value!.TextValue);
        fixture.Session.Properties.Release(sheet.Edit!);
    }

    [Theory]
    [InlineData("viewport")]
    [InlineData("revision")]
    [InlineData("automatic")]
    public async Task FlowResetTokenRejectsChangedDependenciesWithoutAdditionalRevisionOrHistory(string change)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(await Inceptus.DiagramEngine.Tests.Support.NativeBpmnTestPipeline.FreshDemoSnapshotAsync());
        var visual = fixture.Snapshot.VisualModel.VisualStates.Single(v => v.SemanticElementId == BpmnDemoPipeline.ThirdSequenceFlowId).Id;
        Assert.True((await fixture.ExecuteAsync(new MoveLabelCommand(fixture.Guard.DocumentId, fixture.Guard.Revision, visual, ConnectorLabelPlacement.Default))).Commit.HasValue);
        var context = await ResolveFlowContextAsync(fixture, visual, false);
        var token = (await fixture.Session.Actions.GetAsync(context.Token, new())).Value.Value.Actions.Single(a => a.Key.ActionId == "diagram:reset-connector-label").Token!;
        if (change == "viewport") await fixture.SetViewportAsync(2, default);
        else Assert.True((await fixture.ExecuteAsync(new MoveLabelCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            visual, change == "automatic" ? null : new ConnectorLabelPlacement(.6, new(2, 3))))).Commit.HasValue);
        var before = fixture.Snapshot;
        var history = fixture.Session.CaptureState().History;
        Assert.Equal(OperationStatus.Stale, (await fixture.Session.Actions.InvokeAsync(token, ActionArguments.Empty)).Status);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(history, fixture.Session.CaptureState().History);
        await fixture.Session.Contexts.ReleaseAsync(context.Token);
    }

    [Fact]
    public async Task SwitchingSavedNoRouteToManualClearsTheObsoleteRoutingWarning()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(await Inceptus.DiagramEngine.Tests.Support.NativeBpmnTestPipeline.FreshDemoSnapshotAsync());
        Assert.True((await fixture.ExecuteAsync(new MoveVisualStateCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            BpmnDemoPipeline.TaskVisualId, new(212, 121), VisualPlacementMode.Pinned))).Commit.HasValue);
        var visual = BpmnDemoPipeline.SecondSequenceFlowVisualId;
        var unresolved = fixture.Snapshot.VisualModel.RoutingScopes!.Value.SelectMany(s => s.Connectors).Single(r => r.VisualStateId == visual);
        Assert.Equal(ConnectorRoutingOutcome.NoRoute, unresolved.Outcome);
        Assert.Contains(fixture.State.RuntimeDiagnostics, d => d.Code == BpmnAlgorithmDiagnosticCodes.NoLegalRoute);
        var result = await fixture.SetPropertyAsync(fixture.Target(visual), "visual:routing", PropertyValue.FromText("Manual"));
        Assert.True(result.Commit.HasValue);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == BpmnAlgorithmDiagnosticCodes.NoLegalRoute);
        Assert.DoesNotContain(fixture.State.RuntimeDiagnostics, d => d.Code == BpmnAlgorithmDiagnosticCodes.NoLegalRoute);
        var manual = fixture.Snapshot.VisualModel.RoutingScopes!.Value.SelectMany(s => s.Connectors).Single(r => r.VisualStateId == visual);
        Assert.Equal(ConnectorRoutingType.Manual, manual.RoutingType);
        Assert.Equal(ConnectorRoutingOutcome.Path, manual.Outcome);
        Assert.Empty(manual.ManualDefinition!.Value);
        Assert.Equal(new[] { unresolved.AutomaticProof!.Source.Point, unresolved.AutomaticProof.Target.Point }, manual.Path.AsEnumerable());
    }

    private static RectD SequenceFlowLabelBounds(PublicBpmnSessionFixture fixture, VisualStateId id) =>
        Canvas2DConnectorLabelResolver.PresentedBounds(fixture.Scene.Items.Where(item => item.Layer == Canvas2DSceneLayer.Label &&
            item.Origin.VisualStateId == id && item.Geometry.Kind == Canvas2DSceneGeometryKind.Text));
    private static async Task<ContextSnapshot> ResolveFlowContextAsync(PublicBpmnSessionFixture fixture, VisualStateId id, bool labelOrigin)
    {
        // Context discovery is read-only in 2.0; the consuming host explicitly selects
        // the intended representation before requesting selection-dependent actions.
        await fixture.SelectAsync(id);
        var edge = fixture.State.ProjectedGraph!.Edges.Single(e => e.Source.VisualStateId == id);
        var connector = fixture.Scene.Items.Single(i => i.Id == Canvas2DSceneObjectIdentity.ForProjected(edge.Id, "connector"));
        var path = Canvas2DConnectorPathMetadata.Resolve(connector).Select(connector.Transform.TransformPoint).ToArray();
        var point = labelOrigin ? Center(SequenceFlowLabelBounds(fixture, id)) : new PointD((path[0].X + path[1].X) / 2, (path[0].Y + path[1].Y) / 2);
        var css = fixture.Scene.ViewportTransform.TransformPoint(point);
        var state = fixture.Session.CaptureState();
        var result = await fixture.Session.Contexts.ResolveAsync(new ContextRequest.Pointer(new(state.SurfaceInfo.Value.Value.Lease, css), state.Guards.Geometry.Value.Value));
        Assert.Equal(OperationStatus.Succeeded, result.Status);
        return result.Value.Value;
    }
}
