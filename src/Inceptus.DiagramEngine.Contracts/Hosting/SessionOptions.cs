using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Validation;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.History;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Contracts.Toolbox;
using Inceptus.DiagramEngine.Contracts.Deletion;
using Inceptus.DiagramEngine.Contracts.ScopeNavigation;
using Inceptus.DiagramEngine.Contracts.EndpointReconnection;
using Inceptus.DiagramEngine.Contracts.ConnectionCreation;
using Inceptus.DiagramEngine.Contracts.Presentation;
using Inceptus.DiagramEngine.Contracts.Profiles;
using Inceptus.DiagramEngine.Contracts.Canvas2D;

namespace Inceptus.DiagramEngine.Contracts.Hosting;

public sealed class DiagramContributions
{
    public DiagramContributions(IEnumerable<CommandHandlerRegistration>? handlers = null,
        IEnumerable<CommandValidatorRegistration>? validators = null,
        IEnumerable<CommandHistoryPolicyRegistration>? historyPolicies = null,
        IElementConnectorAnchorPolicyProvider? anchorPolicies = null, IEnumerable<DocumentTemplateRegistration>? documentTemplates = null, IEnumerable<IModelValidationRule>? modelValidationRules = null,
        IEnumerable<NativeActionRegistration>? nativeActions = null, IEnumerable<NativePropertyRegistration>? nativeProperties = null,
        IEnumerable<ToolboxContribution>? toolbox = null, IEnumerable<ToolboxPlacementRegistration>? placement = null,
        IEnumerable<DiagramDeletionRegistration>? deletion = null, IEnumerable<ScopeNavigationRegistration>? navigation = null,
        IEnumerable<ConnectorEndpointReconnectionRegistration>? reconnection = null, IEnumerable<AnchorConnectionCreationRegistration>? connections = null,
        IEnumerable<PresentationViewProviderRegistration>? presentationViews = null, IEnumerable<ModelProfileDefinition>? profiles = null,
        IEnumerable<Canvas2DSpatialEditPlannerRegistration>? spatialEdits = null,
        IEnumerable<NativeProfileViewRegistration>? profileViews = null, DiagramPipelineContributions? pipeline = null)
    {
        Pipeline = pipeline;
        ModelValidation = new ModelValidationCatalog(modelValidationRules);
        CommandHandlers = handlers?.ToImmutableArray() ?? [];
        CommandValidators = validators?.ToImmutableArray() ?? [];
        HistoryPolicies = historyPolicies?.ToImmutableArray() ?? [];
        DocumentTemplates = documentTemplates?.ToImmutableArray() ?? [];
        if (DocumentTemplates.Any(t => t is null) || DocumentTemplates.Select(t => t.Descriptor.TemplateId).Distinct(StringComparer.Ordinal).Count() != DocumentTemplates.Length)
            throw new ArgumentException("Template identities must be unique.", nameof(documentTemplates));
        AnchorPolicies = anchorPolicies ?? ElementConnectorAnchorPolicyRegistry.Default;
        NativeActions = nativeActions?.OrderBy(x => x.Order).ThenBy(x => x.PolicyId, StringComparer.Ordinal).ToImmutableArray() ?? [];
        NativeProperties = nativeProperties?.OrderBy(x => x.PolicyId, StringComparer.Ordinal).ToImmutableArray() ?? [];
        if (NativeActions.Select(x => x.PolicyId).Distinct(StringComparer.Ordinal).Count() != NativeActions.Length ||
            NativeProperties.Select(x => x.PolicyId).Distinct(StringComparer.Ordinal).Count() != NativeProperties.Length)
            throw new ArgumentException("Native policy identities must be unique.");
        Toolbox = new ToolboxCatalog(toolbox);
        if (Toolbox.Items.Select(i => i.ItemId).Concat(Toolbox.ConnectionItems.Select(i => i.ItemId)).Any(id => id.Value.Length > 256))
            throw new ArgumentException("Public Toolbox identities are limited to 256 characters.", nameof(toolbox));
        Placement = new ToolboxPlacementCatalog(placement);
        Deletion = new DiagramDeletionCatalog(deletion);
        Navigation = new ScopeNavigationCatalog(navigation);
        Reconnection = new ConnectorEndpointReconnectionCatalog(reconnection);
        Connections = new AnchorConnectionCreationCatalog(connections);
        PresentationViews = presentationViews?.OrderBy(x => x.OwnerTypeId.Value, StringComparer.Ordinal).ToImmutableArray() ?? [];
        if (PresentationViews.Select(x => x.OwnerTypeId).Distinct().Count() != PresentationViews.Length)
            throw new ArgumentException("Presentation provider identities must be unique.", nameof(presentationViews));
        Profiles = new ModelProfileCatalog(profiles);
        SpatialEdits = new Canvas2DSpatialEditPlannerCatalog(spatialEdits);
        ProfileViews = profileViews?.ToImmutableArray() ?? [];
        if (ProfileViews.Any(r => r is null || r.Policy is null || !Profiles.TryGetDefinition(r.Profile, out _)) ||
            ProfileViews.Select(r => r.Profile).Distinct().Count() != ProfileViews.Length)
            throw new ArgumentException("Profile view policies require distinct registered profile identities.", nameof(profileViews));
    }
    public DiagramPipelineContributions? Pipeline { get; }
    public ModelValidationCatalog ModelValidation { get; }
    public ImmutableArray<DocumentTemplateRegistration> DocumentTemplates { get; }
    public ImmutableArray<CommandHandlerRegistration> CommandHandlers { get; }
    public ImmutableArray<CommandValidatorRegistration> CommandValidators { get; }
    public ImmutableArray<CommandHistoryPolicyRegistration> HistoryPolicies { get; }
    public IElementConnectorAnchorPolicyProvider AnchorPolicies { get; }
    public ImmutableArray<NativeActionRegistration> NativeActions { get; }
    public ImmutableArray<NativePropertyRegistration> NativeProperties { get; }
    public ToolboxCatalog Toolbox { get; }
    public ToolboxPlacementCatalog Placement { get; }
    public DiagramDeletionCatalog Deletion { get; }
    public ScopeNavigationCatalog Navigation { get; }
    public ConnectorEndpointReconnectionCatalog Reconnection { get; }
    public AnchorConnectionCreationCatalog Connections { get; }
    public ImmutableArray<PresentationViewProviderRegistration> PresentationViews { get; }
    public ModelProfileCatalog Profiles { get; }
    public Canvas2DSpatialEditPlannerCatalog SpatialEdits { get; }
    public ImmutableArray<NativeProfileViewRegistration> ProfileViews { get; }
}
public sealed record SessionLimits
{
    public int QueuedOperations { get; init; } = 64;
    public int SaveCheckpoints { get; init; } = 64;
    public int Subscriptions { get; init; } = 16;
    public long ObservationBytes { get; init; } = 64L * 1024 * 1024;
    public int NativeBytes { get; init; } = 64 * 1024 * 1024;
    public int ArgumentFields { get; init; } = 256;
    public int OperationDiagnostics { get; init; } = 32;
    public int ContextTokens { get; init; } = 32;
    public int ActionTokens { get; init; } = 2048;
    public int ActionDescriptors { get; init; } = 256;
    public int PropertyTokens { get; init; } = 16;
    public int Targets { get; init; } = 10000;
    public TimeSpan ContextLifetime { get; init; } = TimeSpan.FromMinutes(2);
    public TimeSpan ActionLifetime { get; init; } = TimeSpan.FromSeconds(60);
    public TimeSpan PropertyLifetime { get; init; } = TimeSpan.FromMinutes(30);
    public TimeSpan InteractionInactivity { get; init; } = TimeSpan.FromSeconds(60);
    public TimeSpan InteractionLifetime { get; init; } = TimeSpan.FromMinutes(30);
    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(QueuedOperations, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(QueuedOperations, 256);
        ArgumentOutOfRangeException.ThrowIfLessThan(SaveCheckpoints, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(SaveCheckpoints, 256);
        ArgumentOutOfRangeException.ThrowIfLessThan(Subscriptions, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Subscriptions, 64);
        ArgumentOutOfRangeException.ThrowIfLessThan(ObservationBytes, 1024 * 1024);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ObservationBytes, 256L * 1024 * 1024);
        ArgumentOutOfRangeException.ThrowIfLessThan(NativeBytes, 1024 * 1024);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(NativeBytes, 512 * 1024 * 1024);
        ArgumentOutOfRangeException.ThrowIfLessThan(ArgumentFields, 16);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ArgumentFields, 4096);
        ArgumentOutOfRangeException.ThrowIfLessThan(OperationDiagnostics, 16);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(OperationDiagnostics, 128);
        Range(ContextTokens, 1, 256, nameof(ContextTokens));
        Range(ActionTokens, 64, 16384, nameof(ActionTokens));
        Range(ActionDescriptors, 16, 4096, nameof(ActionDescriptors));
        Range(PropertyTokens, 1, 128, nameof(PropertyTokens));
        Range(Targets, 1, 100000, nameof(Targets));
        Duration(ContextLifetime, 30, 600, nameof(ContextLifetime));
        Duration(ActionLifetime, 10, 300, nameof(ActionLifetime));
        Duration(PropertyLifetime, 300, 7200, nameof(PropertyLifetime));
        Duration(InteractionInactivity, 15, 300, nameof(InteractionInactivity));
        Duration(InteractionLifetime, 300, 7200, nameof(InteractionLifetime));
    }
    private static void Range(int value, int minimum, int maximum, string name)
    { if (value < minimum || value > maximum) throw new ArgumentOutOfRangeException(name); }
    private static void Duration(TimeSpan value, double minimum, double maximum, string name)
    { if (value.TotalSeconds < minimum || value.TotalSeconds > maximum) throw new ArgumentOutOfRangeException(name); }
}
public sealed record DiagramSessionOptions(NativeAccessMode AccessMode, DiagramContributions Contributions, SessionLimits Limits)
{
    public PresentationPreferences Preferences { get; init; } = new(new Inceptus.DiagramEngine.Contracts.EditorState.GridSettings());
}
public sealed record ObservationOptions(int QueueCapacity = 256, long PayloadBudget = 8L * 1024 * 1024);
public enum DiagramNotificationKind
{
    Initial, DocumentCommitted, AttachmentChanged, DocumentClosed, SessionClosing, SessionDisposed,
    HistoryChanged, NativeSaveChanged, ValidationChanged, ObservationOverflow, ObservationRejected,
    SelectionChanged, ViewportChanged, NavigationChanged, ContextRequested, HostInputRequested,
    InteractionChanged, InteractionEnded, ProfileViewChanged, PreferencesChanged,
    RuntimeChanged, SurfaceChanged, AnchorMappingChanged, FrameCompleted, DecorationsChanged
}
public sealed record DiagramNotification(Guid SessionId, long Sequence, long StateVersion,
    DiagramState State, DiagramNotificationKind Kind, Optional<CommitReceipt> Commit = default,
    long? MissingFrom = null, long? MissingThrough = null, string? Reason = null)
{
    public ContextSnapshot? Context { get; init; }
    public HostInputRequest? InputRequest { get; init; }
    public InteractionToken? EndedInteraction { get; init; }
}
