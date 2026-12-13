using System.Collections.Immutable;
using Inceptus.DiagramEngine.Bpmn.Profiles;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Properties;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Fact]
    public async Task ProfileAvailabilityAndViewPreferenceHaveSeparateExactAuthorities()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot());
        var before = fixture.Snapshot;
        var beforeLayout = fixture.State.LayoutResult!.Nodes;
        var form = (await fixture.Session.Properties.InspectAsync(new PropertyTarget.Model(BpmnModelProfiles.OrganizationalId), fixture.Guard)).Value.Value;
        Assert.False(Assert.Single(form.Fields).Value!.BooleanValue);
        fixture.Session.Properties.Release(form.Edit!);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(0, fixture.Session.CaptureState().History.EntryCount);

        Assert.True((await fixture.ExecuteAsync(new SetModelProfileAvailabilityCommand(before.DocumentId, before.Revision,
            [new(BpmnModelProfiles.OrganizationalId, true), new(BpmnModelProfiles.StageId, true)]))).Commit.HasValue);
        var committed = fixture.Snapshot;
        Assert.Equal(before.Revision.Increment(), committed.Revision);
        Assert.Equal(1, fixture.Session.CaptureState().History.EntryCount);
        Assert.True(committed.SemanticModel.ModelProfiles.IsAvailable(BpmnModelProfiles.OrganizationalId));
        Assert.True(committed.SemanticModel.ModelProfiles.IsAvailable(BpmnModelProfiles.StageId));
        var validation = (await fixture.Session.Documents.ValidateAsync(fixture.Guard)).Value.Value;
        var choices = fixture.Session.CaptureState().ProfileView.Value.Value.Choices;
        var hidden = choices with { Visibility = choices.Visibility.SetItem(BpmnModelProfiles.OrganizationalId, false) };
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Presentation.SetProfileVisibilityAsync(hidden, fixture.View)).Status);
        await fixture.IdleAsync();
        Assert.Same(committed, fixture.Snapshot);
        Assert.Equal(1, fixture.Session.CaptureState().History.EntryCount);
        Assert.Same(validation, fixture.Session.CaptureState().Validation.Value.Value);
        Assert.False(fixture.State.IsModelProfileEffectivelyVisible(BpmnModelProfiles.OrganizationalId));
        Assert.True(fixture.State.IsModelProfileEffectivelyVisible(BpmnModelProfiles.StageId));
        Assert.Equal(beforeLayout.AsEnumerable(), fixture.State.LayoutResult!.Nodes);
        Assert.Equal(OperationStatus.NoChange, (await fixture.Session.Presentation.SetProfileVisibilityAsync(hidden, fixture.View)).Status);
        await fixture.UndoAsync();
        Assert.False(fixture.Snapshot.SemanticModel.ModelProfiles.IsAvailable(BpmnModelProfiles.OrganizationalId));
        Assert.False(fixture.Snapshot.SemanticModel.ModelProfiles.IsAvailable(BpmnModelProfiles.StageId));
        Assert.False(fixture.State.ModelProfileViewState.IsPreferredVisible(BpmnModelProfiles.OrganizationalId));
        await fixture.RedoAsync();
        Assert.Equal(committed.SemanticModel.ModelProfiles, fixture.Snapshot.SemanticModel.ModelProfiles);
    }

    [Theory]
    [InlineData("apply")]
    [InlineData("unchanged")]
    [InlineData("stale")]
    [InlineData("released")]
    [InlineData("invalid")]
    public async Task ModelProfilePropertyEditsUseGuardedAtomicCommands(string operation)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot());
        var before = fixture.Snapshot;
        var form = (await fixture.Session.Properties.InspectAsync(new PropertyTarget.Model(BpmnModelProfiles.OrganizationalId), fixture.Guard)).Value.Value;
        Assert.NotNull(form.Edit);
        if (operation == "stale")
        {
            Assert.True((await fixture.ExecuteAsync(new SetModelProfileAvailabilityCommand(before.DocumentId, before.Revision,
                [new(BpmnModelProfiles.StageId, true)]))).Commit.HasValue);
        }
        if (operation == "released") fixture.Session.Properties.Release(form.Edit);
        before = fixture.Snapshot;
        var state = fixture.Session.CaptureState();
        var patch = new PropertyPatch(ImmutableDictionary<string, PropertyValue>.Empty.Add("model:available",
            operation == "invalid" ? PropertyValue.FromText("true") : PropertyValue.FromBoolean(operation != "unchanged")));
        if (operation == "unchanged") patch = new(ImmutableDictionary<string, PropertyValue>.Empty);
        var result = await fixture.Session.Properties.ApplyAsync(form.Edit, patch);
        fixture.Session.Properties.Release(form.Edit);
        if (operation == "apply")
        {
            Assert.True(result.Commit.HasValue);
            await fixture.IdleAsync();
            Assert.True(fixture.Snapshot.SemanticModel.ModelProfiles.IsAvailable(BpmnModelProfiles.OrganizationalId));
            Assert.Equal(before.Revision.Increment(), fixture.Guard.Revision);
            Assert.Equal(state.History.EntryCount + 1, fixture.Session.CaptureState().History.EntryCount);
            await fixture.UndoAsync();
            Assert.Equal(before.SemanticModel.ModelProfiles, fixture.Snapshot.SemanticModel.ModelProfiles);
        }
        else
        {
            Assert.False(result.Commit.HasValue);
            Assert.Equal(operation is "stale" or "released" ? OperationStatus.Stale : operation == "unchanged" ? OperationStatus.NoChange : OperationStatus.Rejected, result.Status);
            Assert.Same(before, fixture.Snapshot);
            Assert.Equal(state.History, fixture.Session.CaptureState().History);
            Assert.Equal(state.ProfileView, fixture.Session.CaptureState().ProfileView);
        }
    }
}
