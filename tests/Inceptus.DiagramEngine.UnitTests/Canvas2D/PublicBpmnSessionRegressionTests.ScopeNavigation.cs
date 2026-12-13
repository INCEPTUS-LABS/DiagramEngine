using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Presentation;
using Inceptus.DiagramEngine.Contracts.Primitives;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Fact]
    public async Task UnownedPeerRootRemainsNavigableWithoutInventingCollaborationView()
    {
        var seed = A24Snapshot();
        var peer = new DocumentScopeId("native:peer-root");
        var semantic = seed.SemanticModel;
        var document = new Inceptus.DiagramEngine.Contracts.Documents.DocumentSnapshot(
            new Inceptus.DiagramEngine.Contracts.Semantics.SemanticModelSnapshot(seed.DocumentId, seed.Revision,
                semantic.Elements, semantic.Relationships, [new(peer)], semantic.ScopeMemberships,
                semantic.ModelProfiles, semantic.ProfileAssignments), seed.VisualModel, seed.Metadata);
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(document);
        var before = fixture.Snapshot;
        var targets = (await fixture.Session.Navigation.GetTargetsAsync(fixture.View)).Value.Value.Targets;
        Assert.Equal(2, targets.Length);
        Assert.Contains(targets, target => target.Allowed && target.View == new ProcessScopePresentationContext(peer));
        Assert.DoesNotContain(targets, target => target.View is DocumentPresentationContext);
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Navigation.NavigateAsync(new NavigationIntent.OpenScope(peer), fixture.View)).Status);
        await fixture.IdleAsync();
        Assert.Equal(peer, fixture.State.PresentationContext is ProcessScopePresentationContext process ? process.ScopeId : null);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(1, fixture.Session.CaptureState().History.EntryCount);
        await fixture.UndoAsync();
        Assert.Equal(new ProcessScopePresentationContext(before.SemanticModel.RootScopeId), fixture.State.PresentationContext);
        await fixture.RedoAsync();
        Assert.Equal(new ProcessScopePresentationContext(peer), fixture.State.PresentationContext);
        Assert.Same(before, fixture.Snapshot);
    }

    [Fact]
    public async Task SmartCreatedSubProcessUsesChronologicalNavigationHistoryWithoutNativeEdits()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot());
        await fixture.SelectAsync(new VisualStateId("v-source"));
        Assert.True((await fixture.InvokeAsync("bpmn:smart-next", selected: true,
            variant: "bpmn:toolbox:sub-process")).Commit.HasValue);
        var before = fixture.Snapshot;
        var created = fixture.Target(Assert.Single(fixture.SelectionIds));
        var nested = Assert.Single(before.SemanticModel.NestedScopes,
            scope => scope.OwnerSemanticElementId == created.OwnerId).Id;
        var history = fixture.Session.CaptureState().History.EntryCount;
        var targets = await fixture.Session.Navigation.GetTargetsAsync(fixture.View);
        Assert.Contains(targets.Value.Value.Targets, target => target.Allowed &&
            target.View == new ProcessScopePresentationContext(nested));
        var originalView = fixture.View;
        var opened = await fixture.Session.Navigation.NavigateAsync(new NavigationIntent.OpenScope(nested), originalView);
        Assert.Equal(OperationStatus.Succeeded, opened.Status);
        await fixture.IdleAsync();
        Assert.Equal<DocumentScopeId>([before.SemanticModel.RootScopeId, nested], opened.Value.Value.Path);
        Assert.Equal(history + 1, fixture.Session.CaptureState().History.EntryCount);
        Assert.Same(before, fixture.Snapshot);
        Assert.Empty(fixture.SelectionIds);
        Assert.Equal(OperationStatus.Stale, (await fixture.Session.Navigation.NavigateAsync(
            new NavigationIntent.OpenScope(before.SemanticModel.RootScopeId), originalView)).Status);
        var parent = await fixture.Session.Navigation.NavigateAsync(new NavigationIntent.Parent(), fixture.View);
        Assert.Equal(OperationStatus.Succeeded, parent.Status);
        await fixture.IdleAsync();
        Assert.Equal(history + 2, fixture.Session.CaptureState().History.EntryCount);
        await fixture.UndoAsync();
        Assert.Equal(nested, (await fixture.Session.Navigation.GetTargetsAsync(fixture.View)).Value.Value.Path[^1]);
        await fixture.RedoAsync();
        Assert.Equal(before.SemanticModel.RootScopeId,
            (await fixture.Session.Navigation.GetTargetsAsync(fixture.View)).Value.Value.Path[^1]);
        Assert.Same(before, fixture.Snapshot);
    }

    [Theory]
    [InlineData("BPMN.Task")]
    [InlineData("BPMN.StartEvent")]
    [InlineData("BPMN.ExclusiveGateway")]
    [InlineData("BPMN.SubProcess")]
    public async Task NavigationDoesNotInventMissingNestedScope(string type)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot(new SemanticTypeId(type)));
        var before = fixture.Snapshot;
        Assert.Single((await fixture.Session.Navigation.GetTargetsAsync(fixture.View)).Value.Value.Targets);
        Assert.Equal(OperationStatus.Unavailable, (await fixture.Session.Navigation.NavigateAsync(
            new NavigationIntent.OpenScope(new("unrelated")), fixture.View)).Status);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(0, fixture.Session.CaptureState().History.EntryCount);
    }
}
