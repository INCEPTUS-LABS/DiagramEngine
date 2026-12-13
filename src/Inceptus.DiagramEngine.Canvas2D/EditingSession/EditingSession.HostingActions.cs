using System.Collections.Immutable;
using System.Text.Json;
using Inceptus.DiagramEngine.Contracts.Hosting;

namespace Inceptus.DiagramEngine.Canvas2D.EditingSession;

public sealed partial class EditingSession : IDiagramActions
{
    private static bool QueryIncludes(ActionQuery query, NativeActionDefinition action) =>
        (query.Effects.IsDefaultOrEmpty || query.Effects.Contains(action.Effect)) &&
        (query.Categories.IsDefaultOrEmpty || query.Categories.Contains(action.Group, StringComparer.Ordinal)) &&
        (query.ActionIds.IsDefaultOrEmpty || query.ActionIds.Contains(action.Key.ActionId, StringComparer.Ordinal));
    private static string QueryKey(ActionQuery query) => JsonSerializer.Serialize(new
    {
        Effects = query.Effects.IsDefaultOrEmpty ? [] : query.Effects.Distinct().Order().ToArray(),
        Categories = query.Categories.IsDefaultOrEmpty ? [] : query.Categories.Distinct().Order(StringComparer.Ordinal).ToArray(),
        Ids = query.ActionIds.IsDefaultOrEmpty ? [] : query.ActionIds.Distinct().Order(StringComparer.Ordinal).ToArray()
    });
    private string? ActionUnavailable(NativeActionDefinition definition, ContextToken context)
    {
        if (!definition.Available) return definition.Reason ?? "DIAGRAM_ACTION_UNAVAILABLE";
        if (_hostingOptions!.AccessMode == NativeAccessMode.ReadOnly && definition.Effect is NativeActionEffect.NativeEdit or NativeActionEffect.History or NativeActionEffect.Interaction)
            return "DIAGRAM_ACCESS_DENIED";
        var geometry = context.Captured.Geometry ?? context.Captured.ActualPart?.Geometry;
        var view = context.Captured.View ?? geometry?.View;
        if (definition.Dependencies.HasFlag(NativeActionDependencies.Geometry) && (geometry is null || !Matches(geometry))) return "DIAGRAM_GEOMETRY_REQUIRED";
        if (definition.Dependencies.HasFlag(NativeActionDependencies.Selection) && !_hostingState!.Guards.Selection.IsAvailable) return "DIAGRAM_SELECTION_REQUIRED";
        if (definition.Dependencies.HasFlag(NativeActionDependencies.View) && (view is null || !Matches(view))) return "DIAGRAM_VIEW_REQUIRED";
        return null;
    }
    ValueTask<Operation<ActionCatalog>> IDiagramActions.GetAsync(ContextToken context, ActionQuery query, CancellationToken cancellationToken) =>
        UnderHostingGateAsync(() =>
        {
            lock (_sync)
            {
                PruneHostingResources();
                if (ContextFailure(context) is { } reason) return ValueTask.FromResult(HostingResult<ActionCatalog>(OperationStatus.Stale, reason: reason));
                if ((!query.Effects.IsDefault && query.Effects.Any(e => !Enum.IsDefined(e))) || (query.ActionIds.IsDefault ? 0 : query.ActionIds.Length) > _hostingOptions!.Limits.ActionDescriptors || (query.Categories.IsDefault ? 0 : query.Categories.Length) > _hostingOptions.Limits.ActionDescriptors)
                    return ValueTask.FromResult(HostingResult<ActionCatalog>(OperationStatus.Rejected, reason: "INVALID_ARGUMENT"));
                var definitions = new List<(NativeActionRegistration Registration, NativeActionDefinition Definition)>();
                try
                {
                    var policyContext = HostingPolicyContext(context.Captured.Targets, context.Captured.ActualPart);
                    foreach (var registration in _hostingOptions.Contributions.NativeActions.Insert(0, SessionNativeActionPolicy.Registration)
                        .Insert(1, new NativeActionRegistration("diagram:geometry", 0, new SessionGeometryActionPolicy(this))))
                    {
                        var described = registration.Policy.Describe(policyContext, query);
                        if (described.IsDefault) throw new InvalidOperationException("An action policy returned a default catalog.");
                        definitions.AddRange(described.Where(d => QueryIncludes(query, d)).Select(d => (registration, d)));
                        if (definitions.Count > _hostingOptions.Limits.ActionDescriptors)
                            return ValueTask.FromResult(HostingResult<ActionCatalog>(OperationStatus.Rejected, reason: "LIMIT_EXCEEDED"));
                    }
                    if (definitions.Select(d => d.Definition.Key).Distinct().Count() != definitions.Count || definitions.Any(d => !ValidDefinition(d.Definition)))
                        return ValueTask.FromResult(HostingResult<ActionCatalog>(OperationStatus.Failed, reason: "ACTION_CATALOG_INVALID"));
                }
                catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
                { return ValueTask.FromResult(HostingResult<ActionCatalog>(OperationStatus.Failed, reason: "ACTION_POLICY_FAILED")); }
                var key = QueryKey(query);
                var replaced = _hostingActions.Where(p => ReferenceEquals(p.Key.Context, context) && p.Value.QueryKey == key).Select(p => p.Key).ToArray();
                var needed = definitions.Count(d => d.Definition.Visible && ActionUnavailable(d.Definition, context) is null);
                if (_hostingActions.Count - replaced.Length + needed > _hostingOptions.Limits.ActionTokens)
                    return ValueTask.FromResult(HostingResult<ActionCatalog>(OperationStatus.Rejected, reason: "LIMIT_EXCEEDED"));
                cancellationToken.ThrowIfCancellationRequested();
                if (ContextFailure(context) is { } finalReason) return ValueTask.FromResult(HostingResult<ActionCatalog>(OperationStatus.Stale, reason: finalReason));
                foreach (var token in replaced) { token.Retired = true; _hostingActions.Remove(token); }
                var catalog = ImmutableArray.CreateBuilder<ActionDescriptor>();
                foreach (var (registration, definition) in definitions.OrderBy(d => d.Registration.Order).ThenBy(d => d.Definition.Order)
                    .ThenBy(d => d.Definition.Key.ActionId, StringComparer.Ordinal).ThenBy(d => d.Definition.Key.VariantKey, StringComparer.Ordinal))
                {
                    var unavailable = ActionUnavailable(definition, context);
                    var dependencies = definition.Dependencies;
                    ActionToken? token = null;
                    if (definition.Visible && unavailable is null)
                    {
                        token = new(context, definition.Key, dependencies,
                            dependencies.HasFlag(NativeActionDependencies.View) ? context.Captured.View ?? context.Captured.Geometry?.View ?? context.Captured.ActualPart?.Geometry.View : null,
                            dependencies.HasFlag(NativeActionDependencies.Selection) ? context.Captured.Selection ?? _hostingState!.Guards.Selection.Value.Value : null,
                            dependencies.HasFlag(NativeActionDependencies.Geometry) ? context.Captured.Geometry ?? context.Captured.ActualPart?.Geometry : null,
                            dependencies.HasFlag(NativeActionDependencies.History) ? _hostingState!.Guards.History.Value.Value : null,
                            HostingTimeProvider.GetTimestamp(), _hostingOptions.Limits.ActionLifetime);
                        _hostingActions.Add(token, new(registration, definition, key));
                    }
                    catalog.Add(new(definition.Key, definition.Group, definition.Order, definition.LabelKey, definition.Label,
                        definition.SymbolKey, definition.Visible, unavailable is null, unavailable, definition.Effect, definition.Arguments, token));
                }
                ScheduleHostingExpiry();
                return ValueTask.FromResult(HostingResult<ActionCatalog>(OperationStatus.Succeeded, new ActionCatalog(context, catalog.ToImmutable(), catalog.Count)));
            }
        }, cancellationToken);
    private bool ValidDefinition(NativeActionDefinition definition) => !string.IsNullOrWhiteSpace(definition.Key.ActionId) && definition.Key.ActionId.Length <= 256 &&
        (definition.Key.VariantKey is null || definition.Key.VariantKey.Length <= 256) &&
        definition.Arguments.Fields.Length <= _hostingOptions!.Limits.ArgumentFields && !definition.Arguments.Fields.IsDefault &&
        definition.Arguments.Fields.Select(f => f.Id).Distinct(StringComparer.Ordinal).Count() == definition.Arguments.Fields.Length &&
        Enum.IsDefined(definition.Effect) && definition.Dependencies.HasFlag(NativeActionDependencies.Document) && (definition.Dependencies & ~(NativeActionDependencies.Document | NativeActionDependencies.View |
            NativeActionDependencies.Selection | NativeActionDependencies.Geometry | NativeActionDependencies.History)) == 0;
    private string? ActionFailure(ActionToken action)
    {
        if (ContextFailure(action.Context) is { } reason) return reason;
        if (Expired(action.IssuedAt, action.Lifetime)) return "TOKEN_EXPIRED";
        return action.Retired || !_hostingActions.ContainsKey(action) || action.View is not null && !Matches(action.View) ||
            action.Selection is not null && !Matches(action.Selection) || action.Geometry is not null && !Matches(action.Geometry) ||
            action.History is not null && (!Matches(action.History.Document) || action.History.Generation != _historyGeneration) ? "GUARD_STALE" : null;
    }
    private ActionArguments? NormalizeHostingArguments(ArgumentSchema schema, ActionArguments arguments)
    {
        if (arguments.Fields.Count > _hostingOptions!.Limits.ArgumentFields || arguments.Fields.Keys.Any(k => !schema.Fields.Any(f => f.Id == k))) return null;
        var values = arguments.Fields.ToBuilder();
        foreach (var field in schema.Fields)
        {
            if (!values.TryGetValue(field.Id, out var value))
            {
                if (field.Default is { } fallback) values.Add(field.Id, value = fallback);
                else if (field.Required) return null;
                else continue;
            }
            if (!ValidPropertyValue(value, field.Kind, field.AllowedValues, field.Minimum, field.Maximum, field.MaximumLength)) return null;
        }
        return new(values.ToImmutable());
    }
    ValueTask<Operation<ActionOutcome>> IDiagramActions.InvokeAsync(ActionToken action, ActionArguments arguments, CancellationToken cancellationToken) =>
        UnderHostingGateAsync(async () =>
        {
            NativeActionPlan plan;
            lock (_sync)
            {
                PruneHostingResources();
                if (ActionFailure(action) is { } reason) return HostingResult<ActionOutcome>(OperationStatus.Stale, reason: reason);
                var entry = _hostingActions[action];
                // Admission consumes the attempt, including subsequent validation/planning
                // failures. A cancelled request never reaches this queued admission point.
                cancellationToken.ThrowIfCancellationRequested();
                action.Retired = true;
                _hostingActions.Remove(action);
                ScheduleHostingExpiry();
                if (ActionUnavailable(entry.Definition, action.Context) is not null) return HostingResult<ActionOutcome>(OperationStatus.Rejected, reason: "ACTION_UNAVAILABLE");
                var normalized = NormalizeHostingArguments(entry.Definition.Arguments, arguments);
                if (normalized is null) return HostingResult<ActionOutcome>(OperationStatus.Rejected, reason: "ARGUMENTS_INVALID");
                try
                {
                    var context = HostingPolicyContext(action.Context.Captured.Targets, action.Context.Captured.ActualPart);
                    var current = entry.Registration.Policy.Describe(context, new ActionQuery(ActionIds: [action.Key.ActionId]))
                        .SingleOrDefault(d => d.Key == action.Key);
                    if (current is null || !ValidDefinition(current) || !current.Visible || ActionUnavailable(current, action.Context) is not null ||
                        current.Effect != entry.Definition.Effect || current.Dependencies != entry.Definition.Dependencies || current.Arguments.Id != entry.Definition.Arguments.Id || current.Arguments.Version != entry.Definition.Arguments.Version ||
                        (normalized = NormalizeHostingArguments(current.Arguments, arguments)) is null)
                        return HostingResult<ActionOutcome>(OperationStatus.Stale, reason: "ACTION_STALE");
                    var planned = entry.Registration.Policy.Plan(context, action.Key, normalized, new HostingCreationIdentities());
                    if (planned is NativeActionPlanResult.Rejected rejected) return HostingDiagnostics<ActionOutcome>(OperationStatus.Rejected, rejected.Diagnostics);
                    if (planned is NativeActionPlanResult.Unavailable unavailable) return HostingDiagnostics<ActionOutcome>(OperationStatus.Unavailable, unavailable.Diagnostics);
                    if (planned is not NativeActionPlanResult.Ready ready) return HostingResult<ActionOutcome>(OperationStatus.Failed, reason: "ACTION_PLAN_INVALID");
                    plan = ready.Plan;
                    if (!PlanMatchesEffect(plan, current.Effect)) return HostingResult<ActionOutcome>(OperationStatus.Failed, reason: "ACTION_EFFECT_INVALID");
                    if (plan is NativeActionPlan.Command { Completion.Selection: { Representations: not RepresentationPolicy.Exact } })
                        return HostingResult<ActionOutcome>(OperationStatus.Failed, reason: "ACTION_COMPLETION_INVALID");
                }
                catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
                { return HostingResult<ActionOutcome>(OperationStatus.Failed, reason: "ACTION_POLICY_FAILED"); }
                if (ContextFailure(action.Context) is not null || action.View is not null && !Matches(action.View) ||
                    action.Selection is not null && !Matches(action.Selection) || action.Geometry is not null && !Matches(action.Geometry) ||
                    action.History is not null && action.History.Generation != _historyGeneration)
                    return HostingResult<ActionOutcome>(OperationStatus.Stale, reason: "GUARD_STALE");
                cancellationToken.ThrowIfCancellationRequested();
            }
            return await DispatchHostingActionUnderGateAsync(plan, action, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);
    private static bool PlanMatchesEffect(NativeActionPlan plan, NativeActionEffect effect) => plan switch
    {
        NativeActionPlan.NoChange => true,
        NativeActionPlan.Command or NativeActionPlan.Edit => effect == NativeActionEffect.NativeEdit,
        NativeActionPlan.History => effect == NativeActionEffect.History,
        NativeActionPlan.Navigate => effect == NativeActionEffect.Navigation,
        NativeActionPlan.Interaction => effect == NativeActionEffect.Interaction,
        NativeActionPlan.Inspect => effect == NativeActionEffect.Inspection,
        NativeActionPlan.RequestInput => effect == NativeActionEffect.HostInput,
        NativeActionPlan.ProfileView => effect == NativeActionEffect.View,
        _ => false
    };
    private static Operation<TOut> MapHostingOperation<TIn, TOut>(Operation<TIn> source, Func<TIn, TOut> map) =>
        new(source.Id, source.Status, source.Value.HasValue ? new Optional<TOut>(map(source.Value.Value)) : default,
            source.Effect, source.Commit, source.StateVersion, source.Diagnostics);
    private async ValueTask<Operation<ActionOutcome>> DispatchHostingActionUnderGateAsync(NativeActionPlan plan, ActionToken action, CancellationToken cancellationToken)
    {
        switch (plan)
        {
            case NativeActionPlan.ProfileView profile when action.View is not null:
                return MapHostingOperation<ProfileViewSnapshot, ActionOutcome>(await SetHostingProfileViewUnderGateAsync(profile.Request, action.View, cancellationToken).ConfigureAwait(false), p => new ActionOutcome.ProfileViewChanged(p));
            case NativeActionPlan.Edit edit:
                EditGuard editGuard = action.Selection is { } selection && action.Geometry is { } geometry ? new EditGuard.SelectionGeometry(selection, geometry) :
                    action.Geometry is { } geometric ? new EditGuard.Geometry(geometric) : action.Selection is { } selected ? new EditGuard.Selection(selected) :
                    action.View is { } view ? new EditGuard.View(view) : new EditGuard.Document(action.Context.Captured.Document);
                return MapHostingOperation<EditOutcome, ActionOutcome>(await ApplyHostingEditUnderGateAsync(edit.Intent, editGuard, cancellationToken).ConfigureAwait(false),
                    e => e.Commit is { } receipt ? new ActionOutcome.Committed(receipt) : new ActionOutcome.NoChange());
            case NativeActionPlan.History history when action.History is not null:
                return MapHostingOperation<HistoryReceipt, ActionOutcome>(await RestoreHostingUnderGateAsync(action.History, history.Undo, cancellationToken).ConfigureAwait(false), h => new ActionOutcome.HistoryTransition(h));
            case NativeActionPlan.Navigate navigation when action.View is not null:
                return MapHostingOperation<NavigationSnapshot, ActionOutcome>(await NavigateHostingUnderGateAsync(navigation.Intent, action.View, cancellationToken).ConfigureAwait(false), n => new ActionOutcome.NavigationChanged(n));
            case NativeActionPlan.Interaction interaction when action.Geometry is not null:
                lock (_sync) return MapHostingOperation<InteractionToken, ActionOutcome>(BeginHostingInteraction(interaction.Intent, action.Geometry, cancellationToken), t => new ActionOutcome.InteractionStarted(t));
            case NativeActionPlan.Command command:
                return await ExecuteHostingActionCommandUnderGateAsync(command, action.Context.Captured.Document, cancellationToken).ConfigureAwait(false);
            case NativeActionPlan.Inspect inspect:
                lock (_sync) return MapHostingOperation<PropertySheet, ActionOutcome>(InspectHostingProperties(inspect.Target, action.Context.Captured.Document, cancellationToken), s => new ActionOutcome.Inspection(s));
            case NativeActionPlan.RequestInput input:
                lock (_sync)
                {
                    var inspected = InspectHostingProperties(input.Target, action.Context.Captured.Document, cancellationToken);
                    if (!inspected.Value.HasValue) return MapHostingOperation<PropertySheet, ActionOutcome>(inspected, s => new ActionOutcome.Inspection(s));
                    var operation = new OperationId(_sessionIdentity, Interlocked.Increment(ref _attempt));
                    var request = new HostInputRequest(_sessionIdentity, Guid.NewGuid(), operation, input.Kind, input.Target, inspected.Value.Value, action.Context.Captured, _hostingContexts[action.Context].Anchor);
                    PublishHosting(DiagramNotificationKind.HostInputRequested, inputRequest: request);
                    return new Operation<ActionOutcome>(operation, OperationStatus.Succeeded, new ActionOutcome.HostInputRequested(request), OperationEffect.TransientChanged, stateVersion: _stateVersion);
                }
            case NativeActionPlan.NoChange: return HostingResult<ActionOutcome>(OperationStatus.NoChange, new ActionOutcome.NoChange());
            default: return HostingResult<ActionOutcome>(OperationStatus.Unavailable, reason: "ACTION_EFFECT_UNAVAILABLE");
        }
    }

    private async ValueTask<Operation<ActionOutcome>> ExecuteHostingActionCommandUnderGateAsync(NativeActionPlan.Command plan, DocumentGuard expected, CancellationToken cancellationToken)
    {
        var result = await ExecuteHostingCommandUnderGateAsync(plan.Value, expected, cancellationToken).ConfigureAwait(false);
        if (!result.Commit.HasValue) return MapHostingOperation<CommitReceipt, ActionOutcome>(result, c => new ActionOutcome.Committed(c));
        return await CompleteHostingActionUnderGateAsync(plan.Completion, result, cancellationToken).ConfigureAwait(false);
    }

    internal async ValueTask<Operation<ActionOutcome>> CompleteHostingActionUnderGateAsync(NativeActionCompletion? requested,
        Operation<CommitReceipt> result, CancellationToken cancellationToken)
    {
        var receipt = result.Commit.Value;
        var status = requested is null ? ActionCompletionStatus.NotRequested : ActionCompletionStatus.Applied;
        var diagnostics = ImmutableArray<OperationDiagnostic>.Empty;
        var effect = result.Effect;
        try
        {
            if (requested is { } completion)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_renderer is not null) await WaitForIdleCoreAsync(cancellationToken).ConfigureAwait(false);
                ViewGuard? CurrentCompletionView()
                {
                    lock (_sync) return !_closing && !_closed && _attachmentIdentity == receipt.AttachmentId &&
                        _document?.Revision == receipt.AfterRevision ? _hostingState!.Guards.View.Value.Value : null;
                }
                if (CurrentCompletionView() is not { } view) status = ActionCompletionStatus.Unavailable;
                else
                {
                    if (completion.Navigation is { } navigation)
                    {
                        var navigated = await NavigateHostingUnderGateAsync(navigation, view, cancellationToken).ConfigureAwait(false);
                        effect |= navigated.Effect;
                        diagnostics = navigated.Diagnostics;
                        status = CompletionStatus(navigated.Status);
                    }
                    if (status == ActionCompletionStatus.Applied && completion.Selection is { } selection)
                    {
                        if (CurrentCompletionView() is not { } current) status = ActionCompletionStatus.Unavailable;
                        else
                        {
                            var selected = await SetHostingSelectionUnderGateAsync(selection, current, cancellationToken).ConfigureAwait(false);
                            effect |= selected.Effect;
                            diagnostics = selected.Diagnostics;
                            status = CompletionStatus(selected.Status);
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || _closing) { status = ActionCompletionStatus.Cancelled; }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            status = ActionCompletionStatus.Failed;
            diagnostics = [PropertyError("ACTION_COMPLETION_FAILED", "The native command committed, but its presentation completion failed.")];
        }
        lock (_sync) return new(result.Id, OperationStatus.Succeeded, new Optional<ActionOutcome>(new ActionOutcome.Committed(receipt, new(status, diagnostics))),
            effect, receipt, new Optional<long>(_stateVersion), result.Diagnostics);
    }
    private static ActionCompletionStatus CompletionStatus(OperationStatus status) => status switch
    {
        OperationStatus.Succeeded or OperationStatus.NoChange => ActionCompletionStatus.Applied,
        OperationStatus.Cancelled => ActionCompletionStatus.Cancelled,
        OperationStatus.Unavailable or OperationStatus.Stale or OperationStatus.Disposed => ActionCompletionStatus.Unavailable,
        _ => ActionCompletionStatus.Failed
    };
}
