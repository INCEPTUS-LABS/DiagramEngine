using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Profiles;

namespace Inceptus.DiagramEngine.Canvas2D.EditingSession;

public sealed partial class EditingSession : IDiagramPresentation
{
    ValueTask<Operation<Unit>> IDiagramPresentation.RetryRenderAsync(SurfaceLeaseId expectedSurface, CancellationToken cancellationToken) =>
        UnderHostingGateAsync(async () =>
        {
            lock (_sync)
            {
                if (!CurrentLease(expectedSurface)) return HostingResult<Unit>(OperationStatus.Stale);
                if (_renderer is null || _hostingMeasurement?.IsVisible != true || _currentScene is null || _status != EditingSessionStatus.Ready)
                    return HostingResult<Unit>(OperationStatus.Unavailable, reason: "SURFACE_UNAVAILABLE");
            }
            var result = await RenderCurrentCoreAsync(cancellationToken).ConfigureAwait(false);
            return HostingResult<Unit>(result.Succeeded ? OperationStatus.Succeeded : OperationStatus.Unavailable,
                new Unit(), result.Succeeded ? OperationEffect.SurfaceChanged : OperationEffect.None, diagnostics: result.Diagnostics);
        }, cancellationToken);
    private PresentationPreferences _hostingPreferences = new(new());
    private ProfileViewSnapshot CaptureHostingProfileView(ViewGuard view) => new(view, new(
        _hostingOptions!.Contributions.Profiles.Definitions.ToImmutableDictionary(p => p.Id, p => _activeModelProfileViewState.IsPreferredVisible(p.Id)),
        _activeModelProfileElementViewState.CollapsedElements.ToImmutableDictionary(p => p, _ => false)));

    ValueTask<Operation<PresentationPreferences>> IDiagramPresentation.SetPreferencesAsync(PresentationPreferences preferences, ViewGuard expected, CancellationToken cancellationToken) =>
        UnderHostingTransientGateAsync(() =>
        {
            lock (_sync)
            {
                if (!Matches(expected)) return ValueTask.FromResult(HostingResult<PresentationPreferences>(OperationStatus.Stale));
                if (preferences?.Grid is null) return ValueTask.FromResult(HostingResult<PresentationPreferences>(OperationStatus.Rejected, reason: "INVALID_ARGUMENT"));
                if (_hostingPreferences == preferences) return ValueTask.FromResult(HostingResult<PresentationPreferences>(OperationStatus.NoChange, _hostingPreferences));
                if (_hostingInteraction is not null || EditorState.CaptureSnapshot().ActiveGesture is not null)
                    return ValueTask.FromResult(HostingResult<PresentationPreferences>(OperationStatus.Rejected, reason: "INTERACTION_ACTIVE"));
                cancellationToken.ThrowIfCancellationRequested();
                _hostingPreferences = preferences;
                PublishHosting(DiagramNotificationKind.PreferencesChanged);
                return ValueTask.FromResult(HostingResult<PresentationPreferences>(OperationStatus.Succeeded, preferences, OperationEffect.TransientChanged));
            }
        }, cancellationToken, () => Matches(expected), redrawCurrentOnly: true);

    ValueTask<Operation<ProfileViewSnapshot>> IDiagramPresentation.SetProfileVisibilityAsync(ProfileViewRequest request, ViewGuard expected, CancellationToken cancellationToken) =>
        UnderHostingGateAsync(() => SetHostingProfileViewUnderGateAsync(request, expected, cancellationToken), cancellationToken, () => Matches(expected));

    private async ValueTask<Operation<ProfileViewSnapshot>> SetHostingProfileViewUnderGateAsync(ProfileViewRequest request, ViewGuard expected, CancellationToken cancellationToken)
    {
        ModelProfileViewStateSnapshot visibility;
        ModelProfileElementViewStateSnapshot elements;
        Task<EditingSessionOperationResult>? run = null;
        lock (_sync)
        {
            if (!Matches(expected)) return HostingResult<ProfileViewSnapshot>(OperationStatus.Stale);
            if (request?.Visibility is null || request.Expanded is null || request.Visibility.Count + request.Expanded.Count > _hostingOptions!.Limits.Targets)
                return HostingResult<ProfileViewSnapshot>(OperationStatus.Rejected, reason: "INVALID_ARGUMENT");
            if (_hostingInteraction is not null || EditorState.CaptureSnapshot().ActiveGesture is not null)
                return HostingResult<ProfileViewSnapshot>(OperationStatus.Rejected, reason: "INTERACTION_ACTIVE");
            visibility = _activeModelProfileViewState;
            elements = _activeModelProfileElementViewState;
            foreach (var choice in request.Visibility.OrderBy(p => p.Key.Value, StringComparer.Ordinal))
            {
                if (!_hostingOptions.Contributions.Profiles.TryGetDefinition(choice.Key, out _))
                    return HostingResult<ProfileViewSnapshot>(OperationStatus.Rejected, reason: "PROFILE_UNKNOWN");
                visibility = visibility.WithPreferredVisibility(choice.Key, choice.Value);
            }
            var context = HostingPolicyContext([]) with { ProfileVisibility = visibility };
            try
            {
                foreach (var choice in request.Expanded.OrderBy(p => p.Key.ProfileId.Value, StringComparer.Ordinal).ThenBy(p => p.Key.SemanticElementId.Value, StringComparer.Ordinal))
                {
                    var policy = _hostingOptions.Contributions.ProfileViews.SingleOrDefault(p => p.Profile == choice.Key.ProfileId)?.Policy;
                    if (policy is null || !policy.CanSetExpanded(context, choice.Key, choice.Value))
                        return HostingResult<ProfileViewSnapshot>(OperationStatus.Rejected, reason: "PROFILE_TARGET_UNAVAILABLE");
                    elements = elements.WithCollapsed(choice.Key.ProfileId, choice.Key.SemanticElementId, !choice.Value);
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            { return HostingResult<ProfileViewSnapshot>(OperationStatus.Failed, reason: "PROFILE_POLICY_FAILED"); }
            if (_activeModelProfileViewState.Equals(visibility) && _activeModelProfileElementViewState.Equals(elements))
                return HostingResult<ProfileViewSnapshot>(OperationStatus.NoChange, CaptureHostingProfileView(expected));
            cancellationToken.ThrowIfCancellationRequested();
            if (_renderer is not null)
            {
                if (_compatibleArtifacts is null) return HostingResult<ProfileViewSnapshot>(OperationStatus.Unavailable, reason: "RUNTIME_UNAVAILABLE");
                // Retained artifacts preserve the existing presentation-only invalidation
                // boundary: no persistent command, History entry or fresh layout/routing.
                run = BeginRun(_document!.CaptureSnapshot(), _compatibleArtifacts, cancellationToken, _generation,
                    requestedModelProfileViewState: visibility, requestedModelProfileElementViewState: elements).Task;
                if (run is null) return HostingResult<ProfileViewSnapshot>(OperationStatus.Stale);
            }
            else
            {
                _activeModelProfileViewState = visibility;
                _activeModelProfileElementViewState = elements;
            }
        }
        if (run is not null && !(await run.ConfigureAwait(false)).Succeeded)
            return HostingResult<ProfileViewSnapshot>(OperationStatus.Unavailable, reason: "RUNTIME_UNAVAILABLE");
        lock (_sync)
        {
            _hostingViewGeneration = checked(_hostingViewGeneration + 1);
            PublishHosting(DiagramNotificationKind.ProfileViewChanged);
            PruneHostingResources(); ScheduleHostingExpiry();
            return HostingResult<ProfileViewSnapshot>(OperationStatus.Succeeded, _hostingState!.ProfileView.Value.Value, OperationEffect.TransientChanged);
        }
    }
}
