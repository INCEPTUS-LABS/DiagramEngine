using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Canvas2D.HitTesting;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task PointerFlowContextKeepsExactRelationshipAndPartWithoutSelectingEndpoint(bool message, bool label)
    {
        await using var source = await PublicBpmnSessionFixture.CreateAsync(message ? A22ConnectionSnapshot() :
            await Inceptus.DiagramEngine.Tests.Support.NativeBpmnTestPipeline.FreshDemoSnapshotAsync());
        var owner = message ? new SemanticElementId("context:message") : new("demo:bpmn:sequence-flow:event-based-gateway-to-message");
        var visual = message ? new VisualStateId("context:message:visual") : source.Snapshot.VisualModel.VisualStates.Single(v => v.SemanticElementId == owner).Id;
        if (message)
        {
            var snapshot = source.Snapshot;
            Assert.True((await source.ExecuteAsync(new CreateBpmnMessageFlowCommand(snapshot.DocumentId, snapshot.Revision,
                owner, visual, A22ViewTaskId, A22ToolPeerTask, A22SourceAnchor(A22ViewTaskVisualId), new(A22ToolPeerVisual.Value + ":target")))).Commit.HasValue);
            snapshot = source.Snapshot;
            Assert.True((await source.ExecuteAsync(new UpdateBpmnMessageFlowNameCommand(snapshot.DocumentId, snapshot.Revision, owner, "Application message"))).Commit.HasValue);
        }
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(source.Snapshot, access: NativeAccessMode.ReadOnly);
        var before = fixture.Snapshot;
        var flow = before.SemanticModel.Relationships.Single(r => r.Id == owner);
        var selected = before.VisualModel.VisualStates.Single(v => v.SemanticElementId == flow.SourceId);
        await fixture.SelectAsync(selected.Id);
        await fixture.Session.Viewport.ApplyAsync(new ViewportIntent.FitContent(), fixture.View);
        await fixture.IdleAsync();
        var scene = fixture.Scene;
        var item = scene.Items.First(part => part.Origin.VisualStateId == visual &&
            part.Layer == (label ? Canvas2DSceneLayer.Label : Canvas2DSceneLayer.Connector) && part.HitTestPolicy.Mode != Canvas2DHitTestMode.None);
        PointD point;
        if (label) point = Center(item.Bounds);
        else
        {
            var route = Canvas2DConnectorPathMetadata.Resolve(item).Select(item.Transform.TransformPoint).ToArray();
            var candidates = route.Zip(route.Skip(1), (a, b) => new[] { new PointD((a.X + b.X) / 2, (a.Y + b.Y) / 2),
                new PointD(a.X + (b.X - a.X) / 4, a.Y + (b.Y - a.Y) / 4) }).SelectMany(points => points);
            point = candidates.First(candidate => new Canvas2DSceneHitTestService().HitTest(scene, candidate)?.SceneObjectId == item.Id);
        }
        var context = await PointerContextAsync(fixture, point);
        var exact = Assert.IsType<TargetRef.Visual>(Assert.Single(context.Targets));
        Assert.Equal(visual, exact.Id);
        Assert.Equal(owner, exact.OwnerId);
        Assert.Equal(SemanticOwnerKind.Relationship, exact.OwnerKind);
        Assert.Equal(label ? PresentationPartKind.Label : PresentationPartKind.RouteSegment, context.ActualPart!.Kind);
        Assert.Equal(exact, context.ActualPart.Target);
        Assert.Equal(point.X, context.ActualPart.DocumentPosition!.Value.X, 10);
        Assert.Equal(point.Y, context.ActualPart.DocumentPosition.Value.Y, 10);
        Assert.Equal(selected.Id, Assert.Single(fixture.SelectionIds));
        await fixture.SurfacePointerAsync(DiagramPointerKind.Leave, default, buttons: 0);
        await fixture.IdleAsync();
        var validated = await fixture.Session.Contexts.ValidateAsync(context.Token, ContextUse.ExplicitTargetApplicationAction);
        Assert.Equal(OperationStatus.Succeeded, validated.Status);
        Assert.Equal(exact, Assert.Single(validated.Value.Value.Targets));
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(0, fixture.Session.CaptureState().History.EntryCount);
        await fixture.Session.Contexts.ReleaseAsync(context.Token);
        Assert.Equal(OperationStatus.Stale, (await fixture.Session.Contexts.ValidateAsync(context.Token, ContextUse.ExplicitTargetApplicationAction)).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PointerNodeContextKeepsActualBodyOrLabelAndKeyboardDoesNotInventHit(bool label)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot(), access: NativeAccessMode.ReadOnly);
        var before = fixture.Snapshot;
        await fixture.SelectAsync(new VisualStateId("v-source"));
        var item = fixture.Scene.Items.First(part => part.Origin.VisualStateId?.Value == "v-source" &&
            part.Layer == (label ? Canvas2DSceneLayer.Label : Canvas2DSceneLayer.Content) && part.HitTestPolicy.Mode != Canvas2DHitTestMode.None);
        var point = label ? Center(item.Bounds) : new PointD(item.Bounds.Left + 12, item.Bounds.Top + 12);
        var context = await PointerContextAsync(fixture, point);
        Assert.Equal(fixture.Target(new("v-source")), Assert.Single(context.Targets));
        Assert.Equal(label ? PresentationPartKind.Label : PresentationPartKind.Body, context.ActualPart!.Kind);
        Assert.Equal(Assert.Single(context.Targets), context.ActualPart.Target);
        Assert.Equal(point.X, context.ActualPart.DocumentPosition!.Value.X, 10);
        Assert.Equal(point.Y, context.ActualPart.DocumentPosition.Value.Y, 10);
        await fixture.Session.Contexts.ReleaseAsync(context.Token);
        var keyboard = (await fixture.Session.Contexts.ResolveAsync(new ContextRequest.Keyboard(fixture.Session.CaptureState().Guards.Selection.Value.Value))).Value.Value;
        Assert.Null(keyboard.ActualPart);
        Assert.Equal(Assert.Single(context.Targets), Assert.Single(keyboard.Targets));
        await fixture.Session.Contexts.ReleaseAsync(keyboard.Token);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(0, fixture.Session.CaptureState().History.EntryCount);
    }

    private static async Task<ContextSnapshot> PointerContextAsync(PublicBpmnSessionFixture fixture, PointD documentPoint)
    {
        var state = fixture.Session.CaptureState();
        var point = fixture.Scene.ViewportTransform.TransformPoint(documentPoint);
        var origin = fixture.Surface.Measurement.Origin;
        var result = await fixture.Session.Contexts.ResolveAsync(new ContextRequest.Pointer(
            new(state.SurfaceInfo.Value.Value.Lease, new(point.X + origin.X, point.Y + origin.Y)), state.Guards.Geometry.Value.Value));
        Assert.Equal(OperationStatus.Succeeded, result.Status);
        return result.Value.Value;
    }
}
