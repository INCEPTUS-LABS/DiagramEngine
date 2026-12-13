using Inceptus.DiagramEngine.Tests.Support;
using Inceptus.DiagramEngine.Demo.Demo;
using Inceptus.DiagramEngine.Bpmn;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Runtime.Commands;
using Inceptus.DiagramEngine.Runtime.Documents;
using Inceptus.DiagramEngine.Runtime.History;

namespace Inceptus.DiagramEngine.UnitTests.Bpmn;

public sealed class PhaseA11SequenceFlowNameCommandTests
{
    [Theory]
    [InlineData("wrong-type")]
    [InlineData("element")]
    [InlineData("missing")]
    [InlineData("unchanged")]
    [InlineData("cancelled")]
    public async Task InvalidNameCommandsLeaveDocumentAndHistoryUntouched(string failure)
    {
        var composition = await NativeBpmnTestPipeline.CreateDemoAsync();
        var snapshot = composition.Document.CaptureSnapshot();
        var id = BpmnDemoPipeline.ThirdSequenceFlowId;
        if (failure == "wrong-type")
        {
            var semantic = snapshot.SemanticModel;
            snapshot = new DocumentSnapshot(new SemanticModelSnapshot(snapshot.DocumentId, snapshot.Revision,
                semantic.Elements, semantic.Relationships.Select(flow => flow.Id == id
                    ? new SemanticRelationshipSnapshot(flow.Id, flow.TypeId, flow.SourceId, flow.TargetId,
                        [new(BpmnSemanticProperties.Name, PropertyValue.FromBoolean(true))]) : flow),
                semantic.NestedScopes, semantic.ScopeMemberships, semantic.ModelProfiles, semantic.ProfileAssignments),
                snapshot.VisualModel, snapshot.Metadata, snapshot.Publication);
        }
        var registration = BpmnPluginRegistration.N100;
        var policy = new ElementConnectorAnchorPolicyRegistry(registration.ConnectorAnchorPolicies);
        var construction = DocumentReconstructor.Reconstruct(snapshot, policy);
        Assert.True(construction.Succeeded, string.Join("; ", construction.Diagnostics.Select(item => item.Message)));
        var document = construction.Document!;
        var before = document.CaptureSnapshot();
        var history = new HistoryManager(document);
        var processor = new CommandProcessor(registration.CommandHandlers, registration.CommandValidators,
            historyPolicies: registration.HistoryPolicies, connectorAnchorPolicyProvider: policy);
        var target = failure switch
        {
            "element" => BpmnDemoPipeline.ExclusiveGatewayId,
            "missing" => new Inceptus.DiagramEngine.Contracts.Primitives.SemanticElementId("a11:missing"),
            _ => id,
        };
        using var cancellation = new CancellationTokenSource();
        if (failure == "cancelled")
        {
            await cancellation.CancelAsync();
        }
        var result = await history.ExecuteAsync(processor,
            new UpdateBpmnSequenceFlowNameCommand(document.DocumentId, document.Revision, target,
                failure == "unchanged" ? null : "Approved"), cancellation.Token);
        Assert.False(result.IsCommitted);
        Assert.Same(before, document.CaptureSnapshot());
        Assert.Equal(0, history.CaptureStatus().EntryCount);
    }
}
