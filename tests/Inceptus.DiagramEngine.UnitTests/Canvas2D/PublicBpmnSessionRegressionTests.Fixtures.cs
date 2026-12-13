using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Bpmn.Visuals;
using Inceptus.DiagramEngine.Contracts.Profiles;
using Inceptus.DiagramEngine.Organizational.Profiles;
using Inceptus.DiagramEngine.Organizational.Semantics;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Bpmn.Arrangement;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Metadata;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Routing;
using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    private static readonly SemanticElementId PropertiesUxElementId = new("p15:element");
    private static readonly VisualStateId PropertiesUxVisualId = new("p15:visual");
    private static DocumentSnapshot CreatePropertiesUxSnapshot(string type, ulong revisionValue = 0)
    {
        var id = new DocumentId("p15:document");
        var revision = new DocumentRevision(revisionValue);
        var owner = new SemanticElementId("p15:owner");
        var boundary = BpmnBoundaryEventSemanticTypes.IsBoundaryEvent(new SemanticTypeId(type));
        KeyValuePair<string, PropertyValue>[] fields =
        [
            new(BpmnSemanticProperties.Code, PropertyValue.FromText("P15")),
            new(BpmnSemanticProperties.Name, PropertyValue.FromText("Original name")),
            new(BpmnSemanticProperties.ElementNumber, PropertyValue.FromInteger(15)),
            new(BpmnSemanticProperties.Description, PropertyValue.FromText("Authored description\nSecond line")),
        ];
        return new DocumentSnapshot(
            new SemanticModelSnapshot(id, revision,
            [
                new SemanticElementSnapshot(PropertiesUxElementId, new SemanticTypeId(type), fields,
                    attachedToElementId: boundary ? owner : null),
                new SemanticElementSnapshot(owner, BpmnSemanticTypes.Task, fields),
            ]),
            new VisualModelSnapshot(id, revision,
            [
                new VisualStateSnapshot(PropertiesUxVisualId, PropertiesUxElementId,
                    boundary ? new PointD(407d, 182d) : new PointD(100d, 100d),
                    boundary ? new SizeD(36d, 36d) : new SizeD(100d, 80d), VisualPlacementMode.Pinned,
                    boundaryAttachment: boundary ? new BoundaryAttachmentPlacement(BoundaryAttachmentSide.Bottom, 0.5d) : null),
                new VisualStateSnapshot(new VisualStateId("p15:owner-visual"), owner,
                    new PointD(350d, 100d), new SizeD(150d, 100d), VisualPlacementMode.Pinned),
            ]), new DocumentMetadataSnapshot(id, revision));
    }
    private static void AssertGridStage2Centers(DocumentSnapshot document, GridSettings grid, VisualStateId[]? selected = null)
    {
        foreach (var scope in document.VisualModel.RoutingScopes ?? [])
            foreach (var node in scope.Geometry.Nodes)
            {
                var visual = document.VisualModel.VisualStates.Single(visual => visual.Id == node.VisualStateId);
                if (!document.SemanticModel.TryGetElement(visual.SemanticElementId, out var element) ||
                    !BpmnGridPolicy.Supports(element!.TypeId) || (selected is not null && !selected.Contains(node.VisualStateId)) ||
                    (selected is null && node.VisualStateId.Value == "v-source")) continue;
                var frame = scope.Geometry.Regions.SingleOrDefault(region => region.Id == node.RegionId)?.LocalToScopeTransform ?? Matrix2D.Identity;
                var center = frame.TransformPoint(new PointD(node.LocalBounds.X + node.LocalBounds.Width / 2, node.LocalBounds.Y + node.LocalBounds.Height / 2));
                var snapped = GridGeometry.Snap(center, grid);
                Assert.Equal(snapped.X, center.X, 7);
                Assert.Equal(snapped.Y, center.Y, 7);
            }
    }
    private static DocumentSnapshot A24Snapshot(SemanticTypeId? type = null, PointD? position = null)
    {
        var id = new DocumentId("a24:document");
        var revision = DocumentRevision.Zero;
        var element = new SemanticElementSnapshot(new("source"), type ?? BpmnSemanticTypes.Task,
            [new(BpmnSemanticProperties.Name, Inceptus.DiagramEngine.Contracts.Properties.PropertyValue.FromText("Source"))]);
        return new(new SemanticModelSnapshot(id, revision, [element]),
            new VisualModelSnapshot(id, revision, [new(new("v-source"), element.Id, position ?? new(120, 250), new(120, 80), VisualPlacementMode.Pinned)]),
            new DocumentMetadataSnapshot(id, revision));
    }
}
