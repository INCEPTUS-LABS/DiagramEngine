using Inceptus.DiagramEngine.Contracts.Publishing;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Bpmn.Publishing;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Canvas2D.Publishing;
using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Organizational.Profiles;
using Inceptus.DiagramEngine.Organizational.Semantics;
using Inceptus.DiagramEngine.Organizational.Commands;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData(1d)]
    [InlineData(1.25d)]
    [InlineData(0.3d)]
    public async Task A22InitialParticipantGapMatchesStandalonePoolGapBeforeAnyMoveAndAfterReopen(double zoom)
    {
        var initial = A22PoolSnapshot();
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(initial);
        var prepared = fixture.Snapshot;
        var regions = prepared.VisualModel.RoutingScopes!.Value.Single().Geometry.Regions;
        RectD Saved(string pool) => regions.Single(region => region.ContainerSemanticElementId?.Value == pool).ContentBounds!.Value;
        Assert.Equal(Saved("sales").Bottom, Saved("warehouse").Top);
        Assert.Equal(40d, Saved("supplier").Top - Saved("warehouse").Bottom);
        Assert.Equal(40d, Saved("supplier2").Top - Saved("supplier").Bottom);
        Assert.Equal(initial.Revision, fixture.Guard.Revision);
        Assert.Equal(initial.VisualModel.VisualStates.AsEnumerable(), prepared.VisualModel.VisualStates);
        Assert.Equal(0, fixture.Session.CaptureState().History.EntryCount);

        await fixture.SetViewportAsync(zoom, default);
        await fixture.IdleAsync();
        var scene = fixture.Scene;
        RectD Displayed(string pool) => scene.SpatialPresentationPlan!.Regions.Single(region => region.ContainerSemanticElementId?.Value == pool).Bounds;
        var groupGap = scene.ViewportTransform.TransformPoint(Displayed("supplier").TopLeft).Y -
            scene.ViewportTransform.TransformPoint(new PointD(Displayed("warehouse").Left, Displayed("warehouse").Bottom)).Y;
        var standaloneGap = scene.ViewportTransform.TransformPoint(Displayed("supplier2").TopLeft).Y -
            scene.ViewportTransform.TransformPoint(new PointD(Displayed("supplier").Left, Displayed("supplier").Bottom)).Y;
        Assert.Equal(40d * zoom, groupGap, 10);
        Assert.Equal(standaloneGap, groupGap, 10);
        Assert.Single(scene.Items, item => item.Geometry.Content == "Company A");
        Assert.Equal(prepared, fixture.Snapshot);

        var opened = NativeDocumentSerializer.Import(NativeDocumentSerializer.Export(prepared).AsMemory());
        Assert.True(opened.Succeeded);
        await using var reopened = await PublicBpmnSessionFixture.CreateAsync(opened.Document!.CaptureSnapshot());
        Assert.Equal(prepared, reopened.Snapshot);
    }

    [Fact]
    public async Task A22SharedParticipantAndPoolLabelsRemainIndependentThroughNameHistoryAndNativeOpen()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22PoolSnapshot());
        var regions = fixture.Snapshot.VisualModel.RoutingScopes!.Value.Single().Geometry.Regions;
        Assert.True((await fixture.ExecuteAsync(new UpdateSemanticElementNameCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            new("company"), BpmnSemanticProperties.Name, "Company renamed"))).Commit.HasValue);
        await fixture.IdleAsync();
        Assert.Single(fixture.Scene.Items, item => item.Geometry.Content == "Company renamed");
        Assert.Single(fixture.Scene.Items, item => item.Geometry.Content == "sales");
        Assert.Single(fixture.Scene.Items, item => item.Geometry.Content == "warehouse");
        Assert.True((await fixture.ExecuteAsync(new UpdateSemanticElementNameCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            new("sales"), OrganizationalSemanticProperties.Name, "Sales renamed"))).Commit.HasValue);
        await fixture.IdleAsync();
        Assert.Single(fixture.Scene.Items, item => item.Geometry.Content == "Company renamed");
        Assert.Single(fixture.Scene.Items, item => item.Geometry.Content == "Sales renamed");
        Assert.Equal(regions.AsEnumerable(), fixture.Snapshot.VisualModel.RoutingScopes!.Value.Single().Geometry.Regions);
        var bytes = NativeDocumentSerializer.Export(fixture.Snapshot);
        var opened = NativeDocumentSerializer.Import(bytes.AsMemory());
        Assert.True(opened.Succeeded);
        Assert.Equal(bytes.ToArray(), NativeDocumentSerializer.Export(opened.Document!).ToArray());
        await fixture.UndoAsync();
        Assert.Single(fixture.Scene.Items, item => item.Geometry.Content == "sales");
        Assert.Single(fixture.Scene.Items, item => item.Geometry.Content == "Company renamed");
        await fixture.UndoAsync();
        Assert.Single(fixture.Scene.Items, item => item.Geometry.Content == "Company A");
        await fixture.RedoAsync();
        await fixture.RedoAsync();
        Assert.Single(fixture.Scene.Items, item => item.Geometry.Content == "Sales renamed");
    }

}
