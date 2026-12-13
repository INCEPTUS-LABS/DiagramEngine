using System.Collections.Immutable;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Organizational.ContextMenus;
using Inceptus.DiagramEngine.Organizational.Profiles;
using Inceptus.DiagramEngine.Organizational.Semantics;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Fact]
    public async Task PoolCreationCompletionPropertiesDeletionAndUndoKeepExactContentInOneScope()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot());
        Assert.True((await fixture.ExecuteAsync(new SetModelProfileAvailabilityCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            [new(OrganizationalModelProfile.Id, true)]))).Commit.HasValue);
        var before = fixture.Snapshot;
        var history = fixture.Session.CaptureState().History.EntryCount;
        var added = await fixture.InvokeAsync(OrganizationalCanvasBackgroundActions.AddPoolId.Value);
        Assert.True(added.Commit.HasValue);
        Assert.Equal(OperationStatus.Succeeded, added.Status);
        var pool = Assert.Single(fixture.Snapshot.SemanticModel.Elements, element => element.TypeId == OrganizationalSemanticTypes.Pool);
        Assert.Equal(new TargetRef.SemanticElement(pool.Id), Assert.Single(fixture.Session.CaptureState().Selection.Value.Value.Representations));
        Assert.Equal(before.SemanticModel.RootScopeId, fixture.Snapshot.SemanticModel.GetScope(pool.Id).Id);
        Assert.Equal(before.SemanticModel.RootScopeId, fixture.State.ActiveScopeId);
        Assert.Equal(before.SemanticModel.NestedScopes.AsEnumerable(), fixture.Snapshot.SemanticModel.NestedScopes);
        Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), fixture.Snapshot.VisualModel.VisualStates);
        Assert.DoesNotContain(fixture.Snapshot.SemanticModel.Elements, element => element.TypeId == BpmnSemanticTypes.Participant || element.TypeId == BpmnSemanticTypes.Collaboration);
        Assert.DoesNotContain(fixture.Snapshot.VisualModel.VisualStates, visual => visual.SemanticElementId == pool.Id);
        Assert.NotEmpty(fixture.Snapshot.SemanticModel.ProfileAssignments);
        Assert.All(fixture.Snapshot.SemanticModel.ProfileAssignments, assignment => Assert.Equal(pool.Id, assignment.ContainerSemanticElementId));
        var target = new TargetRef.SemanticElement(pool.Id);
        var sheet = await fixture.InspectAsync(target);
        Assert.Equal<string>(["name", "participant", "description"], sheet.Fields.Select(field => field.Id));
        Assert.True((await fixture.Session.Properties.ApplyAsync(sheet.Edit!, new(ImmutableDictionary<string, PropertyValue>.Empty
            .Add("name", PropertyValue.FromText("Fulfillment"))))).Commit.HasValue);
        fixture.Session.Properties.Release(sheet.Edit!);
        await fixture.IdleAsync();
        var named = fixture.Snapshot;
        Assert.Equal("Fulfillment", named.SemanticModel.Elements.Single(e => e.Id == pool.Id).Properties[OrganizationalSemanticProperties.Name].TextValue);
        Assert.True((await fixture.InvokeAsync("bpmn:delete", target: target)).Commit.HasValue);
        Assert.Equal(history + 3, fixture.Session.CaptureState().History.EntryCount);
        Assert.Equal(before.SemanticModel.Elements.AsEnumerable(), fixture.Snapshot.SemanticModel.Elements);
        Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), fixture.Snapshot.VisualModel.VisualStates);
        Assert.Empty(fixture.Snapshot.SemanticModel.ProfileAssignments);
        Assert.Empty(fixture.Snapshot.VisualModel.ProfileElementPresentations);
        Assert.Empty(fixture.Session.CaptureState().Selection.Value.Value.Representations);
        Assert.Null(fixture.Scene.SpatialPresentationPlan);
        await fixture.UndoAsync();
        Assert.Equal(named.SemanticModel.Elements.AsEnumerable(), fixture.Snapshot.SemanticModel.Elements);
        Assert.Equal(named.SemanticModel.ProfileAssignments.AsEnumerable(), fixture.Snapshot.SemanticModel.ProfileAssignments);
        Assert.Equal(named.VisualModel.ProfileElementPresentations.AsEnumerable(), fixture.Snapshot.VisualModel.ProfileElementPresentations);
        await fixture.RedoAsync();
        Assert.Equal(before.SemanticModel.Elements.AsEnumerable(), fixture.Snapshot.SemanticModel.Elements);
        Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), fixture.Snapshot.VisualModel.VisualStates);
    }

    [Theory]
    [InlineData(NativeAccessMode.Editable)]
    [InlineData(NativeAccessMode.ReadOnly)]
    public async Task PoolHeaderSelectionCollapseAndHiddenRejectionAreTransient(NativeAccessMode access)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22PoolSnapshot(), access: access);
        var before = fixture.Snapshot;
        var history = fixture.Session.CaptureState().History;
        var scope = fixture.State.ActiveScopeId;
        var target = new TargetRef.SemanticElement(new("sales"));
        await SelectHeaderAsync(fixture, "sales");
        var expanded = fixture.Scene.SpatialPresentationPlan!;
        Assert.Equal(OperationStatus.Succeeded, (await fixture.InvokeAsync(OrganizationalPoolActions.CollapseId.Value, target: target)).Status);
        await fixture.IdleAsync();
        Assert.True(fixture.State.ModelProfileElementViewState.IsCollapsed(OrganizationalModelProfile.Id, new("sales")));
        Assert.DoesNotContain(fixture.Scene.Items, item => item.IsVisible && item.Origin.VisualStateId?.Value == "sales-task-visual");
        Assert.Equal(OperationStatus.Succeeded, (await fixture.InvokeAsync(OrganizationalPoolActions.ExpandId.Value, target: target)).Status);
        await fixture.IdleAsync();
        Assert.Equal(expanded.Regions.AsEnumerable(), fixture.Scene.SpatialPresentationPlan!.Regions);
        var choices = fixture.Session.CaptureState().ProfileView.Value.Value.Choices;
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Presentation.SetProfileVisibilityAsync(choices with
        { Visibility = choices.Visibility.SetItem(OrganizationalModelProfile.Id, false) }, fixture.View)).Status);
        await fixture.IdleAsync();
        Assert.Empty(fixture.Session.CaptureState().Selection.Value.Value.Representations);
        Assert.Equal(OperationStatus.Unavailable, (await fixture.Session.Selection.SetAsync(new(SelectionMode.Replace, [target]), fixture.View)).Status);
        Assert.Equal(expanded.Regions.AsEnumerable(), fixture.Scene.SpatialPresentationPlan!.Regions);
        Assert.Empty(fixture.Scene.SpatialPresentationPlan.ResizeTargets);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(history, fixture.Session.CaptureState().History);
        Assert.Equal(scope, fixture.State.ActiveScopeId);
    }
}
