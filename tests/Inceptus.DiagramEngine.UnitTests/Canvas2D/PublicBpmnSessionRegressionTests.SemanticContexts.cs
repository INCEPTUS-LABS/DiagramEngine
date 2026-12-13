using Inceptus.DiagramEngine.Canvas2D.HitTesting;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Demo.Demo;
using Inceptus.DiagramEngine.Organizational.Profiles;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData("BPMN.Task")]
    [InlineData("BPMN.StartEvent")]
    [InlineData("BPMN.EndEvent")]
    [InlineData("BPMN.ExclusiveGateway")]
    [InlineData("BPMN.ParallelGateway")]
    [InlineData("BPMN.InclusiveGateway")]
    [InlineData("BPMN.EventBasedGateway")]
    public async Task KeyboardNativeContextUsesSelectedOwnerWithoutInventingPointer(string type)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot(new(type)), access: NativeAccessMode.ReadOnly);
        var before = fixture.Snapshot;
        await fixture.SelectAsync(new VisualStateId("v-source"));
        var target = fixture.Target(new("v-source"));
        var context = await KeyboardContextAsync(fixture);
        Assert.Null(context.ActualPart);
        Assert.Equal(target, Assert.Single(context.Targets));
        var anchor = await fixture.Session.Viewport.GetAnchorAsync(new(target), fixture.View);
        Assert.Equal(OperationStatus.Succeeded, anchor.Status);
        Assert.True(double.IsFinite(anchor.Value.Value.ClientPosition.X) && double.IsFinite(anchor.Value.Value.ClientPosition.Y));
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Contexts.ValidateAsync(context.Token, ContextUse.ExplicitTargetApplicationAction)).Status);
        await fixture.Session.Contexts.ReleaseAsync(context.Token);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(0, fixture.Session.CaptureState().History.EntryCount);
    }

    [Theory]
    [InlineData("sales")]
    [InlineData("warehouse")]
    [InlineData("supplier")]
    [InlineData("company")]
    public async Task SemanticOnlyKeyboardContextsKeepDistinctPoolAndParticipantOwners(string id)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22PoolSnapshot(), access: NativeAccessMode.ReadOnly);
        var before = fixture.Snapshot;
        TargetRef target = new TargetRef.SemanticElement(new(id));
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Selection.SetAsync(new(SelectionMode.Replace, [target]), fixture.View)).Status);
        await fixture.IdleAsync();
        var context = await KeyboardContextAsync(fixture);
        Assert.Equal(target, Assert.Single(context.Targets));
        Assert.Null(context.ActualPart);
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Contexts.ValidateAsync(context.Token, ContextUse.ExplicitTargetApplicationAction)).Status);
        await fixture.Session.Contexts.ReleaseAsync(context.Token);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(0, fixture.Session.CaptureState().History.EntryCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SpatialNodeAndSemanticHeaderContextsRetainExactTargetAcrossHover(bool header)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22PoolSnapshot(), access: NativeAccessMode.ReadOnly);
        var before = fixture.Snapshot;
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Viewport.ApplyAsync(new ViewportIntent.FitContent(), fixture.View)).Status);
        await fixture.IdleAsync();
        var owner = new SemanticElementId(header ? "sales" : "sales-task");
        var scene = fixture.Scene;
        var candidates = scene.Items.Where(item => item.Origin.SemanticElementId == owner)
            .SelectMany(item => new[] { Center(item.Bounds), item.Bounds.TopLeft + new VectorD(4, 4), item.Bounds.TopLeft + new VectorD(12, 12) });
        var hitTest = new Canvas2DSceneHitTestService();
        var point = candidates.First(candidate => hitTest.HitTest(scene, candidate)?.Origin.SemanticElementId == owner);
        var context = await PointerContextAsync(fixture, point);
        var target = Assert.Single(context.Targets);
        if (header) Assert.Equal(owner, Assert.IsType<TargetRef.SemanticElement>(target).Id);
        else Assert.Equal(owner, Assert.IsType<TargetRef.Visual>(target).OwnerId);
        Assert.NotNull(context.ActualPart);
        Assert.Equal(target, context.ActualPart.Target);
        Assert.Equal(point.X, context.ActualPart.DocumentPosition!.Value.X, 10);
        Assert.Equal(point.Y, context.ActualPart.DocumentPosition.Value.Y, 10);
        await fixture.SurfacePointerAsync(DiagramPointerKind.Leave, default, buttons: 0);
        await fixture.IdleAsync();
        var valid = await fixture.Session.Contexts.ValidateAsync(context.Token, ContextUse.ExplicitTargetApplicationAction);
        Assert.Equal(OperationStatus.Succeeded, valid.Status);
        Assert.Same(context, valid.Value.Value);
        await fixture.Session.Contexts.ReleaseAsync(context.Token);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(0, fixture.Session.CaptureState().History.EntryCount);
    }

    [Fact]
    public async Task ConcealingOrganizationalTargetRetiresCapturedContextWithoutNativeChanges()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22PoolSnapshot(), access: NativeAccessMode.ReadOnly);
        var before = fixture.Snapshot;
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Selection.SetAsync(
            new(SelectionMode.Replace, [new TargetRef.SemanticElement(new("sales"))]), fixture.View)).Status);
        await fixture.IdleAsync();
        var context = await KeyboardContextAsync(fixture);
        var choices = fixture.Session.CaptureState().ProfileView.Value.Value.Choices;
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Presentation.SetProfileVisibilityAsync(
            choices with { Visibility = choices.Visibility.SetItem(OrganizationalModelProfile.Id, false) }, fixture.View)).Status);
        await fixture.IdleAsync();
        Assert.Equal(OperationStatus.Stale, (await fixture.Session.Contexts.ValidateAsync(context.Token, ContextUse.ExplicitTargetApplicationAction)).Status);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(0, fixture.Session.CaptureState().History.EntryCount);
    }

    [Fact]
    public async Task ReadOnlySubProcessInspectionCoexistsWithRealNavigation()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(
            await Inceptus.DiagramEngine.Tests.Support.NativeBpmnTestPipeline.FreshDemoSnapshotAsync(), access: NativeAccessMode.ReadOnly);
        var before = fixture.Snapshot;
        await fixture.SelectAsync(BpmnDemoPipeline.ProcessOrderSubProcessVisualId);
        var context = await KeyboardContextAsync(fixture);
        var target = Assert.IsType<TargetRef.Visual>(Assert.Single(context.Targets));
        Assert.Equal(BpmnDemoPipeline.ProcessOrderSubProcessId, target.OwnerId);
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Contexts.ValidateAsync(context.Token, ContextUse.ExplicitTargetApplicationAction)).Status);
        var properties = await fixture.InspectAsync(target);
        Assert.Null(properties.Edit);
        var nested = before.SemanticModel.NestedScopes.Single(s => s.OwnerSemanticElementId == target.OwnerId).Id;
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Navigation.NavigateAsync(new NavigationIntent.OpenScope(nested), fixture.View)).Status);
        await fixture.IdleAsync();
        Assert.Equal(nested, fixture.State.ActiveScopeId);
        Assert.Equal(OperationStatus.Stale, (await fixture.Session.Contexts.ValidateAsync(context.Token, ContextUse.ExplicitTargetApplicationAction)).Status);
        Assert.Same(before, fixture.Snapshot);
    }

    private static async Task<ContextSnapshot> KeyboardContextAsync(PublicBpmnSessionFixture fixture)
    {
        var context = await fixture.Session.Contexts.ResolveAsync(new ContextRequest.Keyboard(fixture.Session.CaptureState().Guards.Selection.Value.Value));
        Assert.Equal(OperationStatus.Succeeded, context.Status);
        Assert.Equal(ContextSource.Keyboard, context.Value.Value.Source);
        return context.Value.Value;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PointerBackgroundAndPassiveDecorationNeverReuseSelectedOwner(bool decorated)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot(), access: NativeAccessMode.ReadOnly);
        await fixture.SelectAsync(new VisualStateId("v-source"));
        var before = fixture.Snapshot;
        if (decorated)
        {
            var capture = (await fixture.Session.Presentation.CaptureAsync(fixture.View)).Value.Value;
            var part = capture.Data.DecorationParts.First(p => p.Kind == Canvas2DDecorationPartKind.NodeBody);
            var provider = new Canvas2DSceneContributorId("test:context-decoration");
            var item = new Canvas2DSceneItem(Canvas2DSceneObjectIdentity.ForExtension(provider, "background"),
                Canvas2DSceneLayer.Decoration, 0, Canvas2DSceneGeometry.Rectangle(new(700, 500, 80, 50)), part.CreateOrigin("background"));
            var result = await fixture.Session.Presentation.ReplaceDecorationsAsync(
                new(1, provider, new([item]), Canvas2DDecorationResourceSet.Empty), fixture.Session.CaptureState().Guards.Decoration.Value.Value);
            Assert.Equal(OperationStatus.Succeeded, result.Status);
            Assert.True(result.Value.Value.Presented);
        }
        var context = await PointerContextAsync(fixture, new(740, 525));
        Assert.IsType<TargetRef.Background>(Assert.Single(context.Targets));
        Assert.Null(context.ActualPart);
        Assert.Equal(new VisualStateId("v-source"), Assert.Single(fixture.SelectionIds));
        await fixture.Session.Contexts.ReleaseAsync(context.Token);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(0, fixture.Session.CaptureState().History.EntryCount);
    }

    [Fact]
    public async Task KeyboardContextPreservesAllSelectedOwnersAndRejectsChangedSelection()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22PoolSnapshot(), access: NativeAccessMode.ReadOnly);
        await fixture.SelectAsync(new VisualStateId("sales-task-visual"), new VisualStateId("warehouse-task-visual"));
        var before = fixture.Snapshot;
        var expected = fixture.Session.CaptureState().Selection.Value.Value.Representations;
        var context = await KeyboardContextAsync(fixture);
        Assert.Equal(2, context.Targets.Length);
        Assert.Equal(expected.AsEnumerable(), context.Targets);
        Assert.Null(context.ActualPart);
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Contexts.ValidateAsync(context.Token, ContextUse.SelectionDependentApplicationAction)).Status);
        await fixture.SelectAsync(new VisualStateId("sales-task-visual"));
        Assert.Equal(OperationStatus.Stale, (await fixture.Session.Contexts.ValidateAsync(context.Token, ContextUse.SelectionDependentApplicationAction)).Status);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(0, fixture.Session.CaptureState().History.EntryCount);
    }
}
