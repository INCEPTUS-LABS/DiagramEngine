using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData(NativeAccessMode.Editable)]
    [InlineData(NativeAccessMode.ReadOnly)]
    public async Task VisibleDocumentOwnedParticipantIsSelectableOnlyInItsActualPresentation(NativeAccessMode access)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ViewSnapshot(), access: access);
        var before = fixture.Snapshot;
        Assert.False(before.SemanticModel.TryGetScope(A22ViewParticipantId, out _));
        await fixture.SelectAsync(A22ViewParticipantVisualId);
        Assert.Equal(A22ViewParticipantVisualId, Assert.Single(fixture.SelectionIds));
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(0, fixture.Session.CaptureState().History.EntryCount);
        var target = fixture.Target(A22ViewParticipantVisualId);
        var properties = await fixture.InspectAsync(target);
        Assert.All(properties.Fields.Where(field => field.Id.StartsWith("visual:", StringComparison.Ordinal)), field => Assert.True(field.ReadOnly));
        if (properties.Edit is { } edit) fixture.Session.Properties.Release(edit);
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Navigation.NavigateAsync(
            new NavigationIntent.OpenScope(new DocumentScopeId("a22:host:peer")), fixture.View)).Status);
        await fixture.IdleAsync();
        Assert.Equal(OperationStatus.Unavailable, (await fixture.Session.Selection.SetAsync(
            new(SelectionMode.Replace, [target]), fixture.View)).Status);
        Assert.Empty(fixture.SelectionIds);
        Assert.Same(before, fixture.Snapshot);
    }
}
