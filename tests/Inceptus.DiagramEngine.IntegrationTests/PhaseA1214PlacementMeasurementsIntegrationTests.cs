using System.Diagnostics;
using System.Text.Json;
using Inceptus.DiagramEngine.Tests.Support;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Creation;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Metadata;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Profiles;
using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Contracts.Toolbox;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Organizational.Profiles;
using Inceptus.DiagramEngine.Organizational.Semantics;
using Inceptus.DiagramEngine.Runtime.Documents;
using Xunit.Abstractions;

namespace Inceptus.DiagramEngine.IntegrationTests;

public sealed class PhaseA1214PlacementMeasurementsIntegrationTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(100)]
    [InlineData(250)]
    [InlineData(500)]
    public async Task PlacementMovementScalesByBodyScanWhileKeepingPersistentPipelineAndUploadsIdle(int nodeCount)
    {
        var source = await NativeBpmnTestPipeline.CreateDemoAsync();
        var document = CreateDocument(nodeCount);
        var composition = source with { Document = document };
        await using var test = await PhaseA122PanSceneReuseIntegrationTests.Fixture.CreateAsync(composition);
        var evaluator = new Canvas2DPlacementEvaluator();
        var itemId = new ToolboxItemId("bpmn:toolbox:task");
        Assert.True(source.ToolboxPlacementCatalog.TryGetRegistration(itemId, out var registration));
        var identities = new NoIdentityProvider();
        var before = test.State;
        var full = test.Pipeline.FullRuns;
        var rebuilds = test.Pipeline.Rebuilds;
        var uploads = test.Execution.FullUploadCount;
        var contributions = test.Contributions.Where(item => item.PlacementDependency != Canvas2DScenePlacementDependency.BoundedFeedbackOnly)
            .Sum(item => item.Calls + item.Routes);
        var regions = before.CurrentScene!.SpatialPresentationPlan!.Regions.OrderBy(region => region.Bounds.Top).ToArray();
        Assert.Equal(3, regions.Length);
        Assert.Equal(nodeCount, before.ProjectedGraph!.Nodes.Count(node => node.RegionEnvelope is null));
        var samples = new List<Sample>();

        async Task Measure(string operation, PointD point, bool allowed)
        {
            var reuses = test.Pipeline.PlacementReuses;
            var compositionElapsed = test.Pipeline.PlacementCompositionElapsed;
            var renders = test.Execution.ViewportRenderCount;
            var started = Stopwatch.GetTimestamp();
            Assert.True(evaluator.TryEvaluate(test.State, test.Snapshot,
                registration!.SupportsGrid ? test.Session.GridSettings : null, identities, itemId, registration,
                test.State.CurrentScene!.ViewportTransform.TransformPoint(point), out var evaluation, out var diagnostics),
                string.Join("; ", diagnostics.Select(item => item.Message)));
            var editor = test.State.EditorState;
            Assert.True((await test.Session.UpdateEditorStateAsync(new EditorStateSnapshot(editor.Selection,
                editor.HoveredObjectId, editor.ActiveToolId, editor.FocusTargetId, editor.Viewport, editor.ActiveGesture,
                evaluation!.Feedback is { } feedback ? [feedback] : [], editor.ToolState, editor.SemanticSceneSelection))).Succeeded);
            var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            var preview = Assert.Single(test.State.EditorState.TemporaryFeedback, feedback => feedback.PlacementPreview is not null);
            Assert.Equal(allowed, preview.PlacementPreview!.IsAllowed);
            Assert.True(test.State.IsCurrentScenePresented);
            var metrics = Assert.IsType<Canvas2DPlacementEvaluationMetrics>(evaluator.LastEvaluationMetrics);
            Assert.Equal(nodeCount, metrics.ApplicableBodyCount);
            var viewportRenders = test.Execution.ViewportRenderCount - renders;
            samples.Add(new(operation, elapsed, metrics.EvaluationElapsed.TotalMilliseconds,
                metrics.ProviderElapsed.TotalMilliseconds, metrics.CollisionElapsed.TotalMilliseconds,
                (test.Pipeline.PlacementCompositionElapsed - compositionElapsed).TotalMilliseconds,
                metrics.CollisionBodiesConsidered, metrics.AllocatedBytes,
                test.Pipeline.PlacementReuses - reuses, viewportRenders,
                test.State.CurrentScene!.BoundedPresentation!.Items.Length,
                viewportRenders == 0 || test.Execution.LastViewport is null ? 0 : JsonSerializer.SerializeToUtf8Bytes(test.Execution.LastViewport).Length));
        }

        await Measure("cold-preview", regions[0].MapLocalToScene(new PointD(340d, 60d)), true);
        for (var index = 0; index < 30; index++)
        {
            await Measure("valid-move", regions[0].MapLocalToScene(new PointD(341d + index, 60d)), true);
        }
        for (var index = 0; index < 20; index++)
        {
            await Measure("valid-to-invalid", regions[0].MapLocalToScene(new PointD(160d, 140d)), false);
            await Measure("invalid-to-valid", regions[0].MapLocalToScene(new PointD(340d, 60d)), true);
        }
        for (var index = 0; index < 30; index++)
        {
            await Measure("same-position", regions[0].MapLocalToScene(new PointD(340d, 60d)), true);
            Assert.Equal(0, samples[^1].BoundedReuses);
            Assert.Equal(0, samples[^1].ViewportRenders);
        }
        for (var index = 0; index < 20; index++)
        {
            await Measure("region-crossing", regions[1 + index % 2].MapLocalToScene(new PointD(340d, 60d)), true);
        }
        var retired = Stopwatch.GetTimestamp();
        var retirementReuses = test.Pipeline.PlacementReuses;
        var retirementCompositionStarted = test.Pipeline.PlacementCompositionElapsed;
        var current = test.State.EditorState;
        Assert.True((await test.Session.UpdateEditorStateAsync(new EditorStateSnapshot(current.Selection,
            current.HoveredObjectId, current.ActiveToolId, current.FocusTargetId, current.Viewport, current.ActiveGesture,
            [], current.ToolState, current.SemanticSceneSelection))).Succeeded);
        var retirementMs = Stopwatch.GetElapsedTime(retired).TotalMilliseconds;
        var retirementCompositions = test.Pipeline.PlacementReuses - retirementReuses;
        var retirementCompositionMs = (test.Pipeline.PlacementCompositionElapsed - retirementCompositionStarted).TotalMilliseconds;
        Assert.Equal(full, test.Pipeline.FullRuns);
        Assert.Equal(rebuilds, test.Pipeline.Rebuilds);
        Assert.Equal(uploads, test.Execution.FullUploadCount);
        Assert.Equal(contributions, test.Contributions.Where(item => item.PlacementDependency != Canvas2DScenePlacementDependency.BoundedFeedbackOnly)
            .Sum(item => item.Calls + item.Routes));
        Assert.Same(before.ProjectedGraph, test.State.ProjectedGraph);
        Assert.Same(before.LayoutResult, test.State.LayoutResult);
        Assert.Same(before.RoutingResult, test.State.RoutingResult);
        Assert.Equal(before.DocumentRevision, test.State.DocumentRevision);
        Assert.Equal(before.HistoryStatus, test.State.HistoryStatus);
        Assert.Equal(0, test.Events.Count);
        output.WriteLine(JsonSerializer.Serialize(new
        {
            nodeCount,
            retirementMs,
            retirementCompositions,
            retirementCompositionMs,
            sampleCount = samples.Count,
            boundaries = "Managed placement evaluation and feedback update to completed renderer acknowledgement; recording renderer, not browser Canvas pixels.",
            fullRuns = test.Pipeline.FullRuns - full,
            fullSceneRebuilds = test.Pipeline.Rebuilds - rebuilds,
            fullUploads = test.Execution.FullUploadCount - uploads,
            samples,
        }));
    }

    private static Document CreateDocument(int count)
    {
        var id = new DocumentId($"a1214:measure:{count}");
        var elements = new List<SemanticElementSnapshot>();
        var visuals = new List<VisualStateSnapshot>();
        var assignments = new List<ModelProfileElementAssignmentSnapshot>();
        var pools = new[] { new SemanticElementId("a1214:pool:a"), new SemanticElementId("a1214:pool:b") };
        elements.AddRange(pools.Select(pool => OrganizationalSemanticFactory.CreatePool(pool, pool.Value)));
        for (var index = 0; index < count; index++)
        {
            var semantic = new SemanticElementId($"a1214:task:{index:D4}");
            elements.Add(BpmnSemanticFactory.CreateTask(semantic, $"TASK_{index}", $"Task {index}", index));
            visuals.Add(new VisualStateSnapshot(new VisualStateId(semantic.Value + ":visual"), semantic,
                new PointD(100d + index % 25 * 180d, 100d + index / 25 * 160d), new SizeD(120d, 80d), VisualPlacementMode.Pinned));
            if (index % 3 < 2)
            {
                assignments.Add(new ModelProfileElementAssignmentSnapshot(OrganizationalModelProfile.Id, semantic, pools[index % 3]));
            }
        }
        var snapshot = new DocumentSnapshot(new SemanticModelSnapshot(id, DocumentRevision.Zero, elements,
                modelProfiles: new ModelProfileStateSnapshot([OrganizationalModelProfile.Id]), profileAssignments: assignments),
            new VisualModelSnapshot(id, DocumentRevision.Zero, visuals), new DocumentMetadataSnapshot(id, DocumentRevision.Zero));
        return Assert.IsType<Document>(DocumentFactory.Create(snapshot).Document);
    }

    private sealed record Sample(string Operation, double CallbackReadyMs, double EvaluationMs, double ProviderMs,
        double CollisionMs, double BoundedCompositionMs, int BodiesConsidered, long EvaluationAllocatedBytes, int BoundedReuses, int ViewportRenders,
        int BoundedItems, int PayloadBytes);

    private sealed class NoIdentityProvider : IDocumentCreationIdentityProvider
    {
        public DocumentCreationIdentity CreateIdentity() => throw new InvalidOperationException("Pointer-only input must not allocate persistent identities.");
    }
}
