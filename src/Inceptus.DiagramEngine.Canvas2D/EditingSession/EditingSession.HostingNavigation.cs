using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Presentation;

namespace Inceptus.DiagramEngine.Canvas2D.EditingSession;

public sealed partial class EditingSession : IDiagramNavigation
{
    private NavigationSnapshot CaptureHostingNavigation()
    {
        var document = _document!.CaptureSnapshot();
        var targets = ImmutableArray.CreateBuilder<NavigationTarget>();
        targets.Add(new(new ProcessScopePresentationContext(document.SemanticModel.RootScopeId), document.SemanticModel.RootScopeId.Value, true, null));
        foreach (var scope in document.SemanticModel.NestedScopes)
        {
            var label = scope.Id.Value;
            var allowed = scope.OwnerSemanticElementId is null;
            if (scope.OwnerSemanticElementId is { } owner && document.SemanticModel.TryGetElement(owner, out var element) && element is not null &&
                _hostingOptions!.Contributions.Navigation.TryGetRegistration(element.TypeId, out var registration))
            {
                allowed = registration.Contribution.TryResolveTargetScope(document, element, out var resolved) && resolved == scope.Id;
                label = registration.Contribution.ResolveBreadcrumbLabel(document, element);
            }
            targets.Add(new(new ProcessScopePresentationContext(scope.Id), label, allowed, allowed ? null : "DIAGRAM_NAVIGATION_UNAVAILABLE"));
        }
        foreach (var registration in _hostingOptions!.Contributions.PresentationViews)
            foreach (var view in registration.Provider.GetContexts(document))
            {
                var allowed = registration.Provider.Resolve(document, view).Succeeded;
                targets.Add(new(view, view.OwnerId.Value, allowed, allowed ? null : "DIAGRAM_NAVIGATION_UNAVAILABLE"));
            }
        return new(_hostingState!.Guards.View.Value.Value, targets.ToImmutable(), _activeScopePath, _hostingOptions.AccessMode == NativeAccessMode.Editable);
    }
    ValueTask<Operation<NavigationSnapshot>> IDiagramNavigation.GetTargetsAsync(ViewGuard expected, CancellationToken cancellationToken) =>
        UnderHostingGateAsync(() =>
        {
            lock (_sync) return ValueTask.FromResult(!Matches(expected) ? HostingResult<NavigationSnapshot>(OperationStatus.Stale) :
                HostingResult<NavigationSnapshot>(OperationStatus.Succeeded, CaptureHostingNavigation()));
        }, cancellationToken, () => Matches(expected));
    ValueTask<Operation<NavigationSnapshot>> IDiagramNavigation.NavigateAsync(NavigationIntent intent, ViewGuard expected, CancellationToken cancellationToken) =>
        UnderHostingGateAsync(() => NavigateHostingUnderGateAsync(intent, expected, cancellationToken), cancellationToken, () => Matches(expected));
    private async ValueTask<Operation<NavigationSnapshot>> NavigateHostingUnderGateAsync(NavigationIntent intent, ViewGuard expected, CancellationToken cancellationToken)
    {
        PresentationViewContext? context;
        lock (_sync)
        {
            if (!Matches(expected)) return HostingResult<NavigationSnapshot>(OperationStatus.Stale);
            if (_hostingInteraction is not null || EditorState.CaptureSnapshot().ActiveGesture is not null) return HostingResult<NavigationSnapshot>(OperationStatus.Rejected, reason: "INTERACTION_ACTIVE");
            context = intent switch
            {
                NavigationIntent.OpenScope scope => new ProcessScopePresentationContext(scope.Scope),
                NavigationIntent.OpenPresentation view => view.View,
                NavigationIntent.Parent when _activeScopePath.Length > 1 => new ProcessScopePresentationContext(_activeScopePath[^2]),
                _ => null
            };
            if (context is null || !CaptureHostingNavigation().Targets.Any(t => t.View == context && t.Allowed)) return HostingResult<NavigationSnapshot>(OperationStatus.Unavailable, reason: "NAVIGATION_UNAVAILABLE");
            if (context == _presentationContext) return HostingResult<NavigationSnapshot>(OperationStatus.NoChange, CaptureHostingNavigation());
            if (_renderer is null || _currentScene is null) return HostingResult<NavigationSnapshot>(OperationStatus.Unavailable, reason: "SURFACE_UNAVAILABLE");
        }
        EditingSessionOperationResult result;
        var recordedHistory = false;
        if (context is ProcessScopePresentationContext process && _presentationContext is ProcessScopePresentationContext)
        {
            var (run, immediate, mutation) = BeginScopeNavigationUnderCommandGate(process.ScopeId, _accessMode == EditingSessionAccessMode.Editable, cancellationToken);
            result = immediate ?? (run is null ? OperationResult(EditingSessionOperationStatus.Superseded) : await run.ConfigureAwait(false));
            if (result.Succeeded && mutation is not null) { History.InstallPrepared(mutation); recordedHistory = true; }
        }
        else result = await ChangePresentationContextUnderCommandGateAsync(context, cancellationToken).ConfigureAwait(false);
        lock (_sync)
        {
            if (!result.Succeeded) return HostingResult<NavigationSnapshot>(OperationStatus.Unavailable, diagnostics: result.Diagnostics);
            _hostingViewGeneration = checked(_hostingViewGeneration + 1);
            _hostingSelectionGeneration = checked(_hostingSelectionGeneration + 1);
            if (recordedHistory) _historyGeneration = checked(_historyGeneration + 1);
            PublishHosting(DiagramNotificationKind.NavigationChanged);
            PruneHostingResources(); ScheduleHostingExpiry();
            return HostingResult<NavigationSnapshot>(OperationStatus.Succeeded, CaptureHostingNavigation(), OperationEffect.TransientChanged | (recordedHistory ? OperationEffect.HistoryChanged : OperationEffect.None));
        }
    }
}
