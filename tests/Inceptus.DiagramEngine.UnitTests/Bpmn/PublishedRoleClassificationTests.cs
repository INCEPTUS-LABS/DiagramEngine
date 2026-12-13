using Inceptus.DiagramEngine.Contracts.Publishing;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Bpmn.Publishing;
using Inceptus.DiagramEngine.Bpmn.Semantics;
namespace Inceptus.DiagramEngine.UnitTests.Bpmn;

public sealed class PublishedRoleClassificationTests
{
    [Theory]
    [InlineData("start", 0, 1, PublishedTokenRole.Start)]
    [InlineData("task", 1, 1, PublishedTokenRole.ActivityDelay)]
    [InlineData("exclusive", 1, 3, PublishedTokenRole.SplitInvariant)]
    [InlineData("exclusive-merge", 2, 1, PublishedTokenRole.PassThrough)]
    [InlineData("exclusive-merge", 3, 1, PublishedTokenRole.PassThrough)]
    [InlineData("exclusive-merge", 4, 1, PublishedTokenRole.PassThrough)]
    [InlineData("inclusive-merge", 3, 1, PublishedTokenRole.MergeInvariant)]
    [InlineData("parallel", 3, 1, PublishedTokenRole.ParallelSynchronize)]
    [InlineData("event", 1, 1, PublishedTokenRole.PassThrough)]
    [InlineData("end", 2, 0, PublishedTokenRole.End)]
    public void BpmnPublishClassificationUsesSemanticTypeAndUnambiguousTopology(
        string kind,
        int incoming,
        int outgoing,
        PublishedTokenRole expected)
    {
        var type = kind switch
        {
            "start" => BpmnSemanticTypes.StartEvent,
            "task" => BpmnSemanticTypes.Task,
            "exclusive" or "exclusive-merge" => BpmnSemanticTypes.ExclusiveGateway,
            "inclusive-merge" => BpmnSemanticTypes.InclusiveGateway,
            "parallel" => BpmnSemanticTypes.ParallelGateway,
            "event" => BpmnSemanticTypes.MessageCatchEvent,
            "end" => BpmnSemanticTypes.EndEvent,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        var result = new BpmnPublishedTokenRoleClassifier().Classify(
            new PublishedTokenRoleClassificationRequest(
                new SemanticElementId($"test:n10.4:{kind}"),
                type,
                incoming,
                outgoing));

        Assert.True(result.Succeeded);
        Assert.Equal(expected, result.Role);
    }

    [Theory]
    [InlineData(1, 3)]
    [InlineData(3, 1)]
    [InlineData(3, 2)]
    public void BpmnParallelGatewayAlwaysUsesDistinctParallelSynchronizationRole(
        int incoming,
        int outgoing)
    {
        var result = new BpmnPublishedTokenRoleClassifier().Classify(
            new PublishedTokenRoleClassificationRequest(
                new SemanticElementId("test:n10.4:parallel"),
                BpmnSemanticTypes.ParallelGateway,
                incoming,
                outgoing));

        Assert.True(result.Succeeded);
        Assert.Equal(PublishedTokenRole.ParallelSynchronize, result.Role);
        Assert.NotEqual(PublishedTokenRole.SplitInvariant, result.Role);
        Assert.NotEqual(PublishedTokenRole.MergeInvariant, result.Role);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    public void BpmnParallelGatewayRejectsMissingInputOrOutput(int incoming, int outgoing)
    {
        var result = new BpmnPublishedTokenRoleClassifier().Classify(
            new PublishedTokenRoleClassificationRequest(
                new SemanticElementId("test:n10.4:invalid-parallel"),
                BpmnSemanticTypes.ParallelGateway,
                incoming,
                outgoing));

        Assert.False(result.Succeeded);
        Assert.Equal("PUBLISH_TOKEN_PARALLEL_GATEWAY_INVALID", result.DiagnosticCode);
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(2, 2)]
    [InlineData(1, 0)]
    public void BpmnGatewayClassificationRejectsAmbiguousTopology(int incoming, int outgoing)
    {
        var result = new BpmnPublishedTokenRoleClassifier().Classify(
            new PublishedTokenRoleClassificationRequest(
                new SemanticElementId("test:n10.4:ambiguous-gateway"),
                BpmnSemanticTypes.ExclusiveGateway,
                incoming,
                outgoing));

        Assert.False(result.Succeeded);
        Assert.Equal("PUBLISH_TOKEN_GATEWAY_AMBIGUOUS", result.DiagnosticCode);
    }

}
