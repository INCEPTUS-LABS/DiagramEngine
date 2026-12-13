using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Properties;
using NativeViewport = Inceptus.DiagramEngine.Contracts.EditorState.ViewportSnapshot;
using PublicGeometryGuard = Inceptus.DiagramEngine.Contracts.Hosting.GeometryGuard;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class DiagramSessionTests
{
    [Fact]
    public async Task Stage3MeasurementPortCannotIssueGeometryOrChangeNativeAuthority()
    {
        await using var session = await Stage3Session();
        var owner = Inceptus.DiagramEngine.Canvas2D.EditingSession.DiagramSessionFactory.Resolve(session);
        var guard = Stage3Geometry(session);
        owner.HostingSurfaceMeasurements = new Stage3Measurements(guard.Surface);
        var before = session.CaptureState();
        Assert.Equal(OperationStatus.Unavailable, (await session.Viewport.MapClientPointAsync(new(guard.Surface, new(10, 10)))).Status);
        Assert.Equal(OperationStatus.Stale, (await session.Contexts.ResolveAsync(new ContextRequest.Pointer(new(guard.Surface, new(10, 10)), guard))).Status);
        Assert.False(session.CaptureState().Guards.Geometry.IsAvailable);
        Assert.Same(before, session.CaptureState());
        await session.DisposeAsync();
        Assert.Null(owner.HostingSurfaceMeasurements);
    }
    private sealed class Stage3Measurements(SurfaceLeaseId surface) : Inceptus.DiagramEngine.Canvas2D.EditingSession.IDiagramSurfaceMeasurements
    {
        public Inceptus.DiagramEngine.Canvas2D.EditingSession.DiagramSurfaceMeasurement? Capture() => new(surface, 1L, new(0, 0), new(800, 600));
    }

    [Fact]
    public async Task Stage3ManagedGeometryMapsClientSurfaceDocumentAndScopeWithoutDprGuessing()
    {
        await using var session = await Stage3Session();
        await Stage3LoadNodes(session);
        var document = session.Documents.Capture().Value.Value.Document;
        using var scene = Stage3Scene(document);
        var guard = Stage3Geometry(session);
        var mapped = DiagramGeometryResolver.Map(document, scene, guard, new(100, 200), new(800, 600), new(130, 250));
        Assert.Equal(new PointD(30, 50), mapped.Surface.Position);
        Assert.Equal(new PointD(10, 15), mapped.Document.Position);
        Assert.Equal(mapped.Document.Position, mapped.Scope!.Position);
        Assert.Same(guard, mapped.Geometry);
        Assert.Same(guard.Surface, mapped.Surface.Surface);
        Assert.False(mapped.IsClipped);
        Assert.True(DiagramGeometryResolver.Map(document, scene, guard, new(100, 200), new(800, 600), new(99, 200)).IsClipped);
        Assert.Throws<ArgumentOutOfRangeException>(() => DiagramGeometryResolver.Map(document, scene, guard, new(100, 200), new(0, 0), new(100, 200)));
    }

    [Fact]
    public async Task Stage3ManagedContextHitRetainsBWhileSelectionRemainsAAndExactPartAnchorsDoNotDrift()
    {
        await using var session = await Stage3Session();
        await Stage3LoadNodes(session);
        TargetRef a = new TargetRef.Visual(new("visual:0"), new("node:0"), SemanticOwnerKind.Element);
        await session.Selection.SetAsync(new(SelectionMode.Replace, [a]), session.CaptureState().Guards.View.Value.Value);
        var before = session.CaptureState();
        var document = session.Documents.Capture().Value.Value.Document;
        using var scene = Stage3Scene(document);
        var guard = Stage3Geometry(session);
        var hit = DiagramGeometryResolver.ResolveHit(document, scene, guard, new(155, 75));
        var b = Assert.IsType<TargetRef.Visual>(hit.Target);
        Assert.Equal(new VisualStateId("visual:1"), b.Id);
        Assert.Equal(PresentationPartKind.Label, hit.Part!.Kind);
        var anchor = DiagramGeometryResolver.Anchor(document, scene, guard, new(100, 200), new(800, 600), new(b, AnchorPreference.ActualHit, hit.Part));
        Assert.True(anchor.IsAvailable);
        Assert.Equal(new PointD(155, 75), anchor.Value.Value.DocumentPosition);
        Assert.Equal(new PointD(420, 370), anchor.Value.Value.ClientPosition);
        Assert.Same(before, session.CaptureState());
        Assert.Equal(a, Assert.Single(before.Selection.Value.Value.Representations));
        var freshViewport = FixtureOpaque<PublicGeometryGuard>(guard.View, guard.ContentGeneration, guard.ViewportGeneration + 1, guard.Surface, guard.MeasurementGeneration);
        Assert.False(DiagramGeometryResolver.Anchor(document, scene, freshViewport, new(100, 200), new(800, 600), new(b, AnchorPreference.ActualHit, hit.Part)).IsAvailable);
    }

    [Fact]
    public async Task Stage3ManagedAnchorsRejectMissingPartsAndAmbiguousRepresentations()
    {
        await using var session = await Stage3Session();
        await Stage3LoadNodes(session);
        var document = session.Documents.Capture().Value.Value.Document;
        var guard = Stage3Geometry(session);
        using var scene = Stage3Scene(document, duplicateBody: true);
        TargetRef target = new TargetRef.Visual(new("visual:0"), new("node:0"), SemanticOwnerKind.Element);
        var missing = DiagramGeometryResolver.Anchor(document, scene, guard, new(0, 0), new(800, 600), new(target, AnchorPreference.Label));
        Assert.False(missing.IsAvailable);
        var ambiguous = DiagramGeometryResolver.Anchor(document, scene, guard, new(0, 0), new(800, 600), new(target));
        Assert.False(ambiguous.IsAvailable);
        var exact = DiagramGeometryResolver.ResolveHit(document, scene, guard, new(40, 20));
        Assert.True(DiagramGeometryResolver.Anchor(document, scene, guard, new(0, 0), new(800, 600), new(exact.Target, AnchorPreference.ActualHit, exact.Part)).IsAvailable);
    }

    private static PublicGeometryGuard Stage3Geometry(IDiagramSession session)
    {
        var view = session.CaptureState().Guards.View.Value.Value;
        // A controlled managed fixture, not a claim that a real browser lease has been bound.
        return FixtureOpaque<PublicGeometryGuard>(view, 1L, 1L,
            FixtureOpaque<SurfaceLeaseId>(view.Document.SessionId, view.Document.AttachmentId, 1L), 1L);
    }
    private static T FixtureOpaque<T>(params object[] arguments) => (T)Activator.CreateInstance(typeof(T),
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, arguments, System.Globalization.CultureInfo.InvariantCulture)!;
    private static Canvas2DScene Stage3Scene(DocumentSnapshot document, bool duplicateBody = false)
    {
        var items = document.VisualModel.VisualStates.Select(v => new Canvas2DSceneItem(new SceneObjectId("body:" + v.Id.Value),
            Canvas2DSceneLayer.Content, 0, Canvas2DSceneGeometry.Rectangle(new RectD(v.Position.X, v.Position.Y, v.Size.Width, v.Size.Height)),
            new(Canvas2DSceneOriginCategory.SemanticElement | Canvas2DSceneOriginCategory.VisualState, v.SemanticElementId, v.Id),
            hitTestPolicy: new(Canvas2DHitTestMode.Bounds), metadata: Canvas2DNodeBodyMetadata.MoveResizeAndNodeBodyCapability)).ToList();
        if (duplicateBody) items.Add(new(new SceneObjectId("duplicate"), Canvas2DSceneLayer.Content, 1,
            Canvas2DSceneGeometry.Rectangle(new RectD(0, 0, 100, 60)), items[0].Origin,
            hitTestPolicy: new(Canvas2DHitTestMode.Bounds), metadata: Canvas2DNodeBodyMetadata.MoveResizeAndNodeBodyCapability));
        var second = document.VisualModel.VisualStates.Single(v => v.Id.Value == "visual:1");
        items.Add(new(new SceneObjectId("label:b"), Canvas2DSceneLayer.Label, 1,
            Canvas2DSceneGeometry.Rectangle(new RectD(150, 70, 100, 20)),
            new(Canvas2DSceneOriginCategory.SemanticElement | Canvas2DSceneOriginCategory.VisualState, second.SemanticElementId, second.Id),
            hitTestPolicy: new(Canvas2DHitTestMode.Bounds)));
        return new(document.DocumentId, document.Revision, new AlgorithmId("test:layout"), new AlgorithmId("test:routing"),
            Canvas2DSceneConfiguration.Default, [], new NativeViewport(2, new(10, 20)), new Matrix2D(2, 0, 0, 2, 10, 20),
            null, null, PropertyMap.Empty, PropertyMap.Empty, items);
    }
}
