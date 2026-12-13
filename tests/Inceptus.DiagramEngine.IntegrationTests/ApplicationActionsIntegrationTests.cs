using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.IntegrationTests;

public sealed partial class PhaseN103NativeDocumentPresentationIntegrationTests
{
    [Theory]
    [InlineData(NativeAccessMode.ReadOnly)]
    [InlineData(NativeAccessMode.Editable)]
    public async Task ExactElementAndSemanticPoolContextsHaveNoNativeApplicationSideEffects(NativeAccessMode access)
    {
        var (source, unassigned) = await CreateSourceDocumentAsync();
        var expected = source.CaptureSnapshot();
        var bytes = NativeDocumentSerializer.Export(expected);
        await using var fixture = await PublicSessionIntegrationFixture.CreateAsync(expected, access);
        var visual = expected.VisualModel.VisualStates.Single(v => v.SemanticElementId == unassigned);
        ContextToken? retired = null;
        foreach (var target in new TargetRef[] { fixture.Target(visual.Id), new TargetRef.SemanticElement(PoolAId) })
        {
            Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Selection.SetAsync(new(SelectionMode.Replace, [target]), fixture.View)).Status);
            var resolved = await fixture.Session.Contexts.ResolveAsync(new ContextRequest.Keyboard(fixture.State.Guards.Selection.Value.Value));
            Assert.Equal(OperationStatus.Succeeded, resolved.Status);
            var context = resolved.Value.Value;
            Assert.Equal(target, Assert.Single(context.Targets));
            Assert.Null(context.ActualPart);
            Assert.Equal(expected, fixture.Document);
            Assert.Equal(0, fixture.State.History.EntryCount);
            Assert.Equal(bytes.AsEnumerable(), NativeDocumentSerializer.Export(fixture.Document).AsEnumerable());
            if (retired is not null) await fixture.Session.Contexts.ReleaseAsync(retired);
            retired = context.Token;
        }
        await fixture.ReplaceAsync(expected);
        Assert.Equal(OperationStatus.Stale, (await fixture.Session.Actions.GetAsync(retired!, new())).Status);
        Assert.Equal(access, fixture.State.Access);
        Assert.Equal(0, fixture.State.History.EntryCount);
        Assert.Equal(bytes.AsEnumerable(), NativeDocumentSerializer.Export(fixture.Document).AsEnumerable());
        await fixture.Session.Contexts.ReleaseAsync(retired!);
    }
}
