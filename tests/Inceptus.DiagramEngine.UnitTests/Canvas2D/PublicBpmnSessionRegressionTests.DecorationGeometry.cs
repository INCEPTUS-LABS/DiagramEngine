using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.Bpmn.Integration;
using Inceptus.DiagramEngine.Demo.Publishing;
using Inceptus.DiagramEngine.Demo.Demo;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Canvas2D.Rendering.Interop;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Semantics;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData(NativeAccessMode.Editable)]
    [InlineData(NativeAccessMode.ReadOnly)]
    public async Task DecorationsAssociateExactNativePoolLaneParticipantAndTransformedBodies(NativeAccessMode mode)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22PoolSnapshot(), access: mode);
        var before = fixture.Snapshot;
        var scene = fixture.Scene;
        var history = fixture.Session.CaptureState().History;
        var capture = (await fixture.Session.Presentation.CaptureAsync(fixture.View)).Value.Value;
        var context = new FrozenParts(capture);
        await PresentPartMarkers(fixture, capture, 1);
        foreach (var owner in new[] { "company", "sales", "warehouse", "supplier" })
        {
            var parts = context.FindParts(new(owner), Canvas2DDecorationOwnerKind.Element, Canvas2DDecorationPartKind.SemanticRegion);
            Assert.NotEmpty(parts);
            Assert.All(parts, part =>
            {
                Assert.Null(part.Item.Origin.VisualStateId);
                Assert.Equal(owner, part.Item.Origin.SemanticElementId!.Value);
                AssertGeometryDecoration(fixture, part);
            });
        }
        // Sales and warehouse are Lanes of company; supplier is an independent Pool. Their
        // semantic owners remain distinct even though the shared native presenter composes them.
        var taskParts = context.Parts.Where(part => part.Kind == Canvas2DDecorationPartKind.NodeBody).ToArray();
        Assert.NotEmpty(taskParts);
        Assert.Contains(taskParts, part => part.Item.SpatialRegion is not null);
        Assert.Contains(taskParts, part => part.Item.Bounds.TopLeft != before.VisualModel.VisualStates
            .Single(visual => visual.Id == part.Item.Origin.VisualStateId).Position);
        Assert.All(taskParts, part => AssertGeometryDecoration(fixture, part));
        Assert.Same(before, fixture.Snapshot);
        Assert.Same(scene, fixture.Scene);
        Assert.Equal(history, fixture.Session.CaptureState().History);
    }

    [Fact]
    public async Task DecorationsKeepNativeNodeAndRelationshipLabelsSeparateDespiteDuplicateNames()
    {
        var source = A23Snapshot([("source", "target")]);
        var named = new DocumentSnapshot(new SemanticModelSnapshot(source.DocumentId, source.Revision,
            source.SemanticModel.Elements.Select(element => new SemanticElementSnapshot(element.Id, element.TypeId,
                [new(BpmnSemanticProperties.Name, PropertyValue.FromText("Same caption"))])),
            source.SemanticModel.Relationships.Select(relationship => new SemanticRelationshipSnapshot(
                relationship.Id, relationship.TypeId, relationship.SourceId, relationship.TargetId,
                [new(BpmnSemanticProperties.Name, PropertyValue.FromText("Same caption"))]))),
            source.VisualModel, source.Metadata);
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(named);
        var capture = (await fixture.Session.Presentation.CaptureAsync(fixture.View)).Value.Value;
        var context = new FrozenParts(capture);
        await PresentPartMarkers(fixture, capture, 1);
        var nodeBody = Assert.Single(context.FindParts(new("source"), Canvas2DDecorationOwnerKind.Element,
            Canvas2DDecorationPartKind.NodeBody));
        var nodeLabels = context.FindParts(new("source"), Canvas2DDecorationOwnerKind.Element,
            Canvas2DDecorationPartKind.NodeLabel);
        var relationshipPath = Assert.Single(context.FindParts(new("flow-0"), Canvas2DDecorationOwnerKind.Relationship,
            Canvas2DDecorationPartKind.ConnectorPath));
        var relationshipLabels = context.FindParts(new("flow-0"), Canvas2DDecorationOwnerKind.Relationship,
            Canvas2DDecorationPartKind.ConnectorLabel);
        Assert.NotEmpty(nodeLabels);
        Assert.NotEmpty(relationshipLabels);
        Assert.All(nodeLabels, part => Assert.NotEqual(nodeBody.Item.Id, part.Item.Id));
        Assert.All(relationshipLabels, part => Assert.NotEqual(relationshipPath.Item.Id, part.Item.Id));
        Assert.Contains(nodeLabels, part => part.Item.Geometry.Content == "Same caption");
        Assert.Contains(relationshipLabels, part => part.Item.Geometry.Content == "Same caption");
        foreach (var part in nodeLabels.Concat(relationshipLabels).Append(nodeBody).Append(relationshipPath))
            AssertGeometryDecoration(fixture, part);
        Assert.Empty(context.FindParts(new("source"), Canvas2DDecorationOwnerKind.Relationship,
            Canvas2DDecorationPartKind.ConnectorLabel));
    }

    [Fact]
    public async Task FrozenDecorationPartsFollowCurrentScopeAndRetirePriorInputWithoutCallbackRecomposition()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(await Inceptus.DiagramEngine.Tests.Support.NativeBpmnTestPipeline.FreshDemoSnapshotAsync(), access: NativeAccessMode.ReadOnly);
        var root = (await fixture.Session.Presentation.CaptureAsync(fixture.View)).Value.Value;
        var document = fixture.Snapshot;
        await PresentPartMarkers(fixture, root, 1);
        var oldGuard = fixture.Session.CaptureState().Guards.Decoration.Value.Value;
        var derived = root.Data.DecorationParts.Where(part => (part.Item.Origin.Categories & Canvas2DSceneOriginCategory.Configuration) != 0).ToArray();
        Assert.NotEmpty(derived);
        Assert.All(derived, part => AssertGeometryDecoration(fixture, part));
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Navigation.NavigateAsync(new NavigationIntent.OpenScope(BpmnDemoPipeline.ProcessOrderScopeId), fixture.View)).Status);
        await fixture.IdleAsync();
        var child = (await fixture.Session.Presentation.CaptureAsync(fixture.View)).Value.Value;
        Assert.NotEqual(root.PresentationContext, child.PresentationContext);
        Assert.True(fixture.Session.CaptureState().Guards.Decoration.Value.Value.Generation > oldGuard.Generation);
        Assert.Equal(oldGuard.Document.AttachmentId, fixture.Guard.AttachmentId);
        Assert.Equal(OperationStatus.Stale, (await fixture.Session.Presentation.ReplaceDecorationsAsync(PartMarkers(root, 2), oldGuard)).Status);
        Assert.DoesNotContain(fixture.Surface.Execution.LastFrame!.Items, item => item.Id.Contains("test:geometry-parts", StringComparison.Ordinal));
        await PresentPartMarkers(fixture, child, 2);
        Assert.NotEmpty(child.Data.DecorationParts);
        Assert.All(child.Data.DecorationParts, part =>
        {
            Assert.Same(child.Data.Items.Single(item => item.Id == part.Item.Id), part.Item);
            var native = fixture.Scene.Items.Single(item => item.Id == part.Item.Id);
            Assert.Equal(native.Geometry, part.Item.Geometry);
            Assert.Equal(native.Bounds, part.Item.Bounds);
            Assert.Equal(native.Transform, part.Item.Transform);
            Assert.Equal(native.Origin.SemanticElementId, part.Item.Origin.SemanticElementId);
            Assert.Equal(native.Origin.VisualStateId, part.Item.Origin.VisualStateId);
            AssertGeometryDecoration(fixture, part);
        });
        var childIds = child.Data.DecorationParts.Select(part => part.Item.Id).ToHashSet();
        foreach (var previous in root.Data.DecorationParts.Where(part => !childIds.Contains(part.Item.Id)))
            Assert.DoesNotContain(fixture.Surface.Execution.LastFrame!.Items, item => item.Id == PartMarkerId(previous));
        Assert.Same(document, fixture.Snapshot);
        Assert.Equal(0, fixture.Session.CaptureState().History.EntryCount);
    }

    private static readonly Canvas2DSceneContributorId PartMarkerProvider = new("test:geometry-parts");
    private static string PartMarkerId(Canvas2DDecorationPart part) => Canvas2DSceneObjectIdentity.ForExtension(PartMarkerProvider, part.Item.Id.Value).Value;
    private static DecorationBatch PartMarkers(PresentationCapture capture, long revision) => new(revision, PartMarkerProvider,
        new(capture.Data.DecorationParts.Select(part => new Canvas2DSceneItem(Canvas2DSceneObjectIdentity.ForExtension(PartMarkerProvider, part.Item.Id.Value),
            Canvas2DSceneLayer.Decoration, 0, Canvas2DSceneGeometry.Rectangle(new(part.Item.Bounds.Left, part.Item.Bounds.Bottom + 3, 5, 2)),
            part.CreateOrigin(part.Item.Id.Value)))), Canvas2DDecorationResourceSet.Empty);
    private static async Task PresentPartMarkers(PublicBpmnSessionFixture fixture, PresentationCapture capture, long revision)
    {
        var result = await fixture.Session.Presentation.ReplaceDecorationsAsync(PartMarkers(capture, revision), fixture.Session.CaptureState().Guards.Decoration.Value.Value);
        Assert.True(result.Status == OperationStatus.Succeeded, AppearanceDiagnostics(result.Diagnostics));
        Assert.True(result.Value.Value.Presented);
    }
    private static void AssertGeometryDecoration(PublicBpmnSessionFixture fixture, Canvas2DDecorationPart part)
    {
        var marker = Assert.Single(fixture.Surface.Execution.LastFrame!.Items, item => item.Id == PartMarkerId(part));
        Assert.Equal(part.Item.Bounds.Left, marker.GeometryBounds.X);
        Assert.Equal(part.Item.Bounds.Bottom + 3, marker.GeometryBounds.Y);
        Assert.Null(marker.Clip);
    }
    private sealed class FrozenParts(PresentationCapture capture)
    {
        internal ImmutableArray<Canvas2DDecorationPart> Parts => capture.Data.DecorationParts;
        internal Canvas2DDecorationPart[] FindParts(Inceptus.DiagramEngine.Contracts.Primitives.SemanticElementId owner,
            Canvas2DDecorationOwnerKind kind, Canvas2DDecorationPartKind partKind) =>
            Parts.Where(part => part.OwnerId == owner && part.OwnerKind == kind && part.Kind == partKind).ToArray();
    }
}
