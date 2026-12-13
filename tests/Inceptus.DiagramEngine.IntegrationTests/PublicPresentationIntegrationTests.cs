using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.IntegrationTests;

public sealed partial class PhaseN103NativeDocumentPresentationIntegrationTests
{
    [Fact]
    public async Task PublicReadOnlyAttachmentSelectionNavigationAndReplacementAreExact()
    {
        var (source, unassigned) = await CreateSourceDocumentAsync();
        var expected = source.CaptureSnapshot();
        var bytes = NativeDocumentSerializer.Export(expected);
        await using var fixture = await PublicSessionIntegrationFixture.CreateAsync(expected, NativeAccessMode.ReadOnly);
        var session = fixture.Session;
        var visual = expected.VisualModel.VisualStates.Single(v => v.SemanticElementId == unassigned);
        Assert.Equal(OperationStatus.Succeeded, (await session.Selection.SetAsync(new(SelectionMode.Replace, [fixture.Target(visual.Id)]), fixture.View)).Status);
        Assert.Equal(fixture.Target(visual.Id), Assert.Single(fixture.State.Selection.Value.Value.Representations));
        Assert.Equal(OperationStatus.Succeeded, (await session.Selection.SetAsync(new(SelectionMode.Replace,
            [new TargetRef.SemanticElement(PoolAId)]), fixture.View)).Status);
        Assert.Equal(new TargetRef.SemanticElement(PoolAId), Assert.Single(fixture.State.Selection.Value.Value.Representations));
        foreach (var scope in expected.SemanticModel.NestedScopes.Select(s => s.Id).Prepend(expected.SemanticModel.RootScopeId))
        {
            var navigation = await session.Navigation.NavigateAsync(new NavigationIntent.OpenScope(scope), fixture.View);
            Assert.True(navigation.Status is OperationStatus.Succeeded or OperationStatus.NoChange, string.Join("; ", navigation.Diagnostics));
            await fixture.IdleAsync();
            Assert.Equal(scope, fixture.Owner.CaptureState().ActiveScopeId);
            Assert.Equal(expected, fixture.Document);
            Assert.Equal(0, fixture.State.History.EntryCount);
            Assert.Equal(bytes.AsEnumerable(), NativeDocumentSerializer.Export(fixture.Document).AsEnumerable());
        }
        var stale = fixture.View;
        await fixture.ReplaceAsync(expected);
        Assert.NotEqual(stale.Document.AttachmentId, fixture.Guard.AttachmentId);
        Assert.Equal(NativeAccessMode.ReadOnly, fixture.State.Access);
        Assert.Equal(OperationStatus.Stale, (await session.Selection.SetAsync(new(SelectionMode.Replace, [fixture.Target(visual.Id)]), stale)).Status);
        Assert.Equal(bytes.AsEnumerable(), NativeDocumentSerializer.Export(fixture.Document).AsEnumerable());
        Assert.Equal(0, fixture.State.History.EntryCount);
    }
}
