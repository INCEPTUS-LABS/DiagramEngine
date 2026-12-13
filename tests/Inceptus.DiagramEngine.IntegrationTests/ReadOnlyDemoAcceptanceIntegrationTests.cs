using System.Text.Json;
using System.Text.Json.Nodes;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.IntegrationTests;

public sealed partial class PhaseN103NativeDocumentPresentationIntegrationTests
{
    [Fact]
    public async Task LowerRevisionNativeReplacementRetiresSelectionNavigationAndContextAuthority()
    {
        var (source, semanticId) = await CreateSourceDocumentAsync();
        var snapshot = source.CaptureSnapshot();
        Assert.True(snapshot.Revision.Value > 0);
        var originalBytes = NativeDocumentSerializer.Export(snapshot);
        var json = JsonNode.Parse(originalBytes.AsSpan())!;
        json["document"]!["revision"] = 0;
        var lower = NativeDocumentSerializer.Import(JsonSerializer.SerializeToUtf8Bytes(json));
        Assert.True(lower.Succeeded, Diagnostics(lower.Diagnostics));
        var expected = lower.Document!.CaptureSnapshot();
        var expectedBytes = NativeDocumentSerializer.Export(expected);
        var visual = snapshot.VisualModel.VisualStates.Single(v => v.SemanticElementId == semanticId);
        await using var fixture = await PublicSessionIntegrationFixture.CreateAsync(snapshot, NativeAccessMode.ReadOnly);
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Selection.SetAsync(new(SelectionMode.Replace, [fixture.Target(visual.Id)]), fixture.View)).Status);
        var context = (await fixture.Session.Contexts.ResolveAsync(new ContextRequest.Keyboard(fixture.State.Guards.Selection.Value.Value))).Value.Value;
        var retired = fixture.View;
        await fixture.ReplaceAsync(expected);
        Assert.Equal(snapshot.DocumentId, fixture.Document.DocumentId);
        Assert.True(fixture.Document.Revision.Value < snapshot.Revision.Value);
        Assert.NotEqual(retired.Document.AttachmentId, fixture.Guard.AttachmentId);
        Assert.Equal(OperationStatus.Stale, (await fixture.Session.Selection.SetAsync(new(SelectionMode.Replace, [fixture.Target(visual.Id)]), retired)).Status);
        Assert.Equal(OperationStatus.Stale, (await fixture.Session.Navigation.NavigateAsync(new NavigationIntent.OpenScope(snapshot.SemanticModel.RootScopeId), retired)).Status);
        Assert.Equal(OperationStatus.Stale, (await fixture.Session.Actions.GetAsync(context.Token, new())).Status);
        Assert.Empty(fixture.State.Selection.Value.Value.Representations);
        Assert.Equal(NativeAccessMode.ReadOnly, fixture.State.Access);
        Assert.Equal(0, fixture.State.History.EntryCount);
        Assert.Equal(expectedBytes.AsEnumerable(), NativeDocumentSerializer.Export(fixture.Document).AsEnumerable());
        Assert.Equal(originalBytes.AsEnumerable(), NativeDocumentSerializer.Export(source).AsEnumerable());
        await fixture.Session.Contexts.ReleaseAsync(context.Token);
    }

    [Theory]
    [InlineData("malformed")]
    [InlineData("missing-routing")]
    [InlineData("recovery")]
    [InlineData("cancelled")]
    public async Task NativePreparationPreservesReadOnlyAttachmentOnRejection(string failure)
    {
        var (source, _) = await CreateSourceDocumentAsync();
        var snapshot = source.CaptureSnapshot();
        var bytes = NativeDocumentSerializer.Export(snapshot);
        await using var fixture = await PublicSessionIntegrationFixture.CreateAsync(snapshot, NativeAccessMode.ReadOnly);
        var guard = fixture.Guard;
        var history = fixture.State.History;
        var payload = failure == "malformed" ? "{broken"u8.ToArray() : bytes.ToArray();
        if (failure == "missing-routing")
        {
            var json = JsonNode.Parse(payload)!;
            Assert.True(json["document"]!["visualModel"]!.AsObject().Remove("routingScopes"));
            payload = JsonSerializer.SerializeToUtf8Bytes(json);
        }
        using var cancellation = new CancellationTokenSource();
        if (failure == "cancelled") cancellation.Cancel();
        using var input = new MemoryStream(payload);
        var rejected = failure == "recovery"
            ? await fixture.Native.PrepareAsync(snapshot, new NativePreparationOptions(NativePreparationMode.RecoverRouting))
            : await fixture.Native.ReadAsync(input, new(), cancellation.Token);
        Assert.Equal(failure == "cancelled" ? OperationStatus.Cancelled : OperationStatus.Rejected, rejected.Status);
        Assert.Equal(bytes.AsEnumerable(), NativeDocumentSerializer.Export(fixture.Document).AsEnumerable());
        Assert.Equal(guard.AttachmentId, fixture.Guard.AttachmentId);
        Assert.Equal(guard.Revision, fixture.Guard.Revision);
        Assert.Equal(history, fixture.State.History);
        Assert.Equal(NativeAccessMode.ReadOnly, fixture.State.Access);
        await fixture.ReplaceAsync(snapshot);
        Assert.NotEqual(guard.AttachmentId, fixture.Guard.AttachmentId);
        Assert.Equal(bytes.AsEnumerable(), NativeDocumentSerializer.Export(fixture.Document).AsEnumerable());
        Assert.Equal(NativeAccessMode.ReadOnly, fixture.State.Access);
        Assert.Equal(0, fixture.State.History.EntryCount);
    }

    [Fact]
    public async Task TargetDeletionRetiresCapturedContextAndUndoCannotReviveIt()
    {
        var (source, semanticId) = await CreateSourceDocumentAsync();
        var snapshot = source.CaptureSnapshot();
        var visual = snapshot.VisualModel.VisualStates.Single(v => v.SemanticElementId == semanticId);
        await using var fixture = await PublicSessionIntegrationFixture.CreateAsync(snapshot);
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Selection.SetAsync(new(SelectionMode.Replace, [fixture.Target(visual.Id)]), fixture.View)).Status);
        var context = (await fixture.Session.Contexts.ResolveAsync(new ContextRequest.Keyboard(fixture.State.Guards.Selection.Value.Value))).Value.Value;
        var deleted = await fixture.Session.Commands.ExecuteAsync(new Inceptus.DiagramEngine.Bpmn.Commands.DeleteBpmnFlowNodeCommand(
            snapshot.DocumentId, snapshot.Revision, semanticId, visual.Id), fixture.Guard);
        Assert.True(deleted.Commit.HasValue, string.Join("; ", deleted.Diagnostics));
        await fixture.IdleAsync();
        Assert.False(fixture.Document.SemanticModel.TryGetElement(semanticId, out _));
        var afterDelete = NativeDocumentSerializer.Export(fixture.Document);
        Assert.Equal(OperationStatus.Stale, (await fixture.Session.Actions.GetAsync(context.Token, new())).Status);
        Assert.Equal(afterDelete.AsEnumerable(), NativeDocumentSerializer.Export(fixture.Document).AsEnumerable());
        Assert.Equal(1, fixture.State.History.EntryCount);
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.History.UndoAsync(fixture.State.Guards.History.Value.Value)).Status);
        await fixture.IdleAsync();
        Assert.True(fixture.Document.SemanticModel.TryGetElement(semanticId, out _));
        Assert.Equal(OperationStatus.Stale, (await fixture.Session.Actions.GetAsync(context.Token, new())).Status);
        Assert.Equal(1, fixture.State.History.EntryCount);
        await fixture.Session.Contexts.ReleaseAsync(context.Token);
    }
}
