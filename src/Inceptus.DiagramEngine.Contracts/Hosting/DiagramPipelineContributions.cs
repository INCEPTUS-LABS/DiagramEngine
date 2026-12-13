using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Layout;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Projection;
using Inceptus.DiagramEngine.Contracts.Routing;

namespace Inceptus.DiagramEngine.Contracts.Hosting;

/// <summary>Frozen notation policy used by the existing managed presentation pipeline.</summary>
public sealed class DiagramPipelineContributions
{
    public DiagramPipelineContributions(IEnumerable<ProjectionRuleRegistration> projection,
        IEnumerable<LayoutAlgorithmRegistration> layout, AlgorithmId layoutAlgorithm,
        IEnumerable<RoutingAlgorithmRegistration> routing, AlgorithmId routingAlgorithm,
        IEnumerable<Canvas2DSceneContributorRegistration> scene, IRoutingInputPreparer? routingInputs = null,
        Func<SemanticTypeId, bool>? gridSnapEligibility = null)
    {
        Projection = projection.ToImmutableArray();
        Layout = layout.ToImmutableArray();
        Routing = routing.ToImmutableArray();
        Scene = scene.ToImmutableArray();
        ArgumentNullException.ThrowIfNull(layoutAlgorithm);
        ArgumentNullException.ThrowIfNull(routingAlgorithm);
        if (Projection.Any(x => x is null) || Layout.Any(x => x is null) || Routing.Any(x => x is null) || Scene.Any(x => x is null) ||
            Projection.Select(x => x.RuleId).Distinct().Count() != Projection.Length ||
            Scene.Select(x => x.Descriptor.ContributorId).Distinct().Count() != Scene.Length ||
            Layout.Select(x => x.AlgorithmId).Distinct().Count() != Layout.Length ||
            Routing.Select(x => x.AlgorithmId).Distinct().Count() != Routing.Length ||
            !Layout.Any(x => x.AlgorithmId == layoutAlgorithm) || !Routing.Any(x => x.AlgorithmId == routingAlgorithm))
            throw new ArgumentException("Presentation requires distinct algorithms and explicit registered defaults.");
        LayoutAlgorithm = layoutAlgorithm;
        RoutingAlgorithm = routingAlgorithm;
        RoutingInputs = routingInputs;
        GridSnapEligibility = gridSnapEligibility;
    }
    public ImmutableArray<ProjectionRuleRegistration> Projection { get; }
    public ImmutableArray<LayoutAlgorithmRegistration> Layout { get; }
    public ImmutableArray<RoutingAlgorithmRegistration> Routing { get; }
    public ImmutableArray<Canvas2DSceneContributorRegistration> Scene { get; }
    public AlgorithmId LayoutAlgorithm { get; }
    public AlgorithmId RoutingAlgorithm { get; }
    public IRoutingInputPreparer? RoutingInputs { get; }
    public Func<SemanticTypeId, bool>? GridSnapEligibility { get; }
}
