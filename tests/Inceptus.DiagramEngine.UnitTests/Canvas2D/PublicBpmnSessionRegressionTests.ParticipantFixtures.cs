using Inceptus.DiagramEngine.Bpmn;
using Inceptus.DiagramEngine.Bpmn.Presentation;
using Inceptus.DiagramEngine.Bpmn.Profiles;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Organizational.Semantics;
using Inceptus.DiagramEngine.Organizational.Profiles;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Metadata;
using Inceptus.DiagramEngine.Contracts.Presentation;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Profiles;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Contracts.Toolbox;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    private static readonly DocumentId A22ViewDocumentId = new("a22:host:document");
    private static readonly SemanticElementId A22ViewCollaborationId = new("a22:host:collaboration");
    private static readonly SemanticElementId A22ViewParticipantId = new("a22:host:participant");
    private static readonly SemanticElementId A22ViewTaskId = new("a22:host:task");
    private static readonly VisualStateId A22ViewParticipantVisualId = new("a22:host:participant-visual");
    private static readonly VisualStateId A22ViewTaskVisualId = new("a22:host:task-visual");
    private static readonly ProcessScopePresentationContext A22ViewContext = new(new SemanticModelSnapshot(A22ViewDocumentId, DocumentRevision.Zero).RootScopeId);
    private static readonly SemanticElementId A22ViewPoolId = new("a22:host:pool");

    private static Canvas2DSceneItem A22ViewBody(Canvas2DScene scene, SemanticElementId id) =>
        Assert.Single(scene.Items, item => item.Origin.SemanticElementId == id && Canvas2DNodeBodyMetadata.IsNodeBody(item));

    private static DocumentSnapshot A22ViewSnapshot()
    {
        var peerParticipant = new SemanticElementId("a22:host:peer-participant");
        var peerTask = new SemanticElementId("a22:host:peer-task");
        var peerPool = new SemanticElementId("a22:host:peer-pool");
        SemanticElementSnapshot Participant(SemanticElementId id, string name) => new(id, BpmnSemanticTypes.Participant,
            [new(BpmnSemanticProperties.Name, PropertyValue.FromText(name))], containmentKind: SemanticElementContainmentKind.Document);
        SemanticElementSnapshot Pool(SemanticElementId id, SemanticElementId participant, string name) => new(id, OrganizationalSemanticTypes.Pool,
            [new(OrganizationalSemanticProperties.Name, PropertyValue.FromText(name)),
                new(OrganizationalSemanticProperties.ParticipantId, PropertyValue.FromText(participant.Value))]);
        var semantic = new SemanticModelSnapshot(A22ViewDocumentId, DocumentRevision.Zero,
            [Participant(A22ViewParticipantId, "Sender"), Participant(peerParticipant, "Receiver"),
                Pool(A22ViewPoolId, A22ViewParticipantId, "Sales"), Pool(peerPool, peerParticipant, "Operations"),
                BpmnSemanticFactory.CreateTask(A22ViewTaskId, "A", "Task A", 1),
                BpmnSemanticFactory.CreateTask(peerTask, "B", "Task B", 2)],
            nestedScopes: [new DocumentScopeSnapshot(new("a22:host:peer"))],
            modelProfiles: new ModelProfileStateSnapshot([BpmnModelProfiles.OrganizationalId]),
            profileAssignments: [new(OrganizationalModelProfile.Id, A22ViewTaskId, A22ViewPoolId),
                new(OrganizationalModelProfile.Id, peerTask, peerPool)]);
        var visual = new VisualModelSnapshot(A22ViewDocumentId, DocumentRevision.Zero,
            [new(A22ViewParticipantVisualId, A22ViewParticipantId, default, default, VisualPlacementMode.Derived),
                new(new VisualStateId("a22:host:peer-participant-visual"), peerParticipant, default, default, VisualPlacementMode.Derived),
                new(A22ViewTaskVisualId, A22ViewTaskId, new PointD(50d, 60d), new SizeD(120d, 80d), VisualPlacementMode.Pinned),
                new(new VisualStateId("a22:host:peer-task-visual"), peerTask, new PointD(50d, 600d), new SizeD(120d, 80d), VisualPlacementMode.Pinned)]);
        return new DocumentSnapshot(semantic, visual, new DocumentMetadataSnapshot(A22ViewDocumentId, DocumentRevision.Zero));
    }
}
