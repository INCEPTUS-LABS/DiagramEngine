using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Diagnostics;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Properties;

namespace Inceptus.DiagramEngine.Canvas2D.EditingSession;

public sealed partial class EditingSession : IDiagramProperties
{
    private NativeActionContext HostingPolicyContext(ImmutableArray<TargetRef> targets, PresentationPartRef? actualPart = null) =>
        new(_document!.CaptureSnapshot(), targets, actualPart, _presentationContext, CaptureHostingRepresentations(),
            _hostingOptions!.AccessMode, CaptureHostingPolicyGeometry(), GridSettings)
        {
            ProfileVisibility = _activeModelProfileViewState,
            ProfileElements = _activeModelProfileElementViewState,
            History = _history!.CaptureStatus()
        };
    private NativeActionGeometry? CaptureHostingPolicyGeometry() => _hostingState!.Guards.Geometry.Value.HasValue && _currentScene is not null
        ? Inceptus.DiagramEngine.Canvas2D.Interaction.DiagramGeometryResolver.Describe(CaptureStateUnderLock(), _document!.CaptureSnapshot(), _hostingState.Guards.Geometry.Value.Value)
        : null;
    private static ImmutableArray<TargetRef> PropertyTargets(PropertyTarget target) => target switch
    {
        PropertyTarget.Native native => [native.Target],
        PropertyTarget.Many many => many.Targets.IsDefault ? [] : many.Targets,
        PropertyTarget.Model { Target: { } model } => [model],
        _ => []
    };
    private static Inceptus.DiagramEngine.Contracts.Hosting.GeometryGuard? PropertyGeometry(PropertyTarget target) => target switch
    {
        PropertyTarget.Native native => native.Geometry,
        PropertyTarget.Many many => many.Geometry,
        PropertyTarget.Model model => model.Geometry,
        _ => null
    };
    private static OperationDiagnostic PropertyError(string code, string message) => new("DIAGRAM_" + code,
        DiagnosticSeverity.Error, DiagnosticPhase.Planning, message);

    ValueTask<Operation<PropertySheet>> IDiagramProperties.InspectAsync(PropertyTarget target, DocumentGuard expected, CancellationToken cancellationToken) =>
        UnderHostingGateAsync(() =>
        {
            lock (_sync) return ValueTask.FromResult(InspectHostingProperties(target, expected, cancellationToken));
        }, cancellationToken, () => Matches(expected));

    private Operation<PropertySheet> InspectHostingProperties(PropertyTarget target, DocumentGuard expected, CancellationToken cancellationToken)
    {
        PruneHostingResources();
        if (!Matches(expected)) return HostingResult<PropertySheet>(OperationStatus.Stale);
        var targets = PropertyTargets(target);
        if (targets.Length > _hostingOptions!.Limits.Targets) return HostingResult<PropertySheet>(OperationStatus.Rejected, reason: "LIMIT_EXCEEDED");
        if (targets.Any(t => t is null || !TargetExists(t)) || targets.Distinct().Count() != targets.Length)
            return HostingResult<PropertySheet>(OperationStatus.Rejected, reason: "INVALID_TARGET");
        if (PropertyGeometry(target) is { } geometry && !Matches(geometry)) return HostingResult<PropertySheet>(OperationStatus.Stale);
        try
        {
            var context = HostingPolicyContext(targets);
            var matches = _hostingOptions.Contributions.NativeProperties.Select(r => (Registration: r, Definition: r.Policy.Inspect(context, target)))
                .Where(x => x.Definition is not null).ToArray();
            if (matches.Length != 1) return HostingResult<PropertySheet>(matches.Length == 0 ? OperationStatus.Unavailable : OperationStatus.Rejected,
                reason: matches.Length == 0 ? "PROPERTIES_UNAVAILABLE" : "TARGET_AMBIGUOUS");
            var definition = matches[0].Definition!;
            if (definition.Fields.Length > _hostingOptions.Limits.ArgumentFields ||
                (!definition.SupportedPatchGroups.IsDefault && definition.SupportedPatchGroups.Length > _hostingOptions.Limits.ArgumentFields))
                return HostingResult<PropertySheet>(OperationStatus.Rejected, reason: "LIMIT_EXCEEDED");
            if (string.IsNullOrWhiteSpace(definition.SchemaId) || definition.SchemaVersion < 0 || definition.Fields.IsDefault ||
                definition.Fields.Select(f => f.Id).Distinct(StringComparer.Ordinal).Count() != definition.Fields.Length ||
                definition.Fields.Any(f => string.IsNullOrWhiteSpace(f.Id) || !Enum.IsDefined(f.Kind) || f.AllowedValues.IsDefault ||
                    f.AllowedValues.Any(v => v.Kind != f.Kind) || f.Minimum > f.Maximum || f.MaximumLength < 0) ||
                !definition.SupportedPatchGroups.IsDefault && (definition.SupportedPatchGroups.Select(g => g.Id).Distinct(StringComparer.Ordinal).Count() != definition.SupportedPatchGroups.Length ||
                    definition.SupportedPatchGroups.Any(g => string.IsNullOrWhiteSpace(g.Id) || g.FieldIds.IsDefault || g.FieldIds.Length > _hostingOptions.Limits.ArgumentFields ||
                        g.FieldIds.Distinct(StringComparer.Ordinal).Count() != g.FieldIds.Length || g.FieldIds.Any(id => !definition.Fields.Any(f => f.Id == id)))) ||
                definition.LabelFieldId is { } label && !definition.Fields.Any(f => f.Id == label && f.Kind == PropertyValueKind.Text))
                return HostingResult<PropertySheet>(OperationStatus.Failed, reason: "SCHEMA_INVALID");
            var readOnly = _hostingOptions.AccessMode == NativeAccessMode.ReadOnly;
            var writable = !readOnly && (definition.Fields.Any(f => !f.ReadOnly) || !definition.AllowedTypes.IsDefaultOrEmpty);
            if (writable && _hostingProperties.Count >= _hostingOptions.Limits.PropertyTokens)
                return HostingResult<PropertySheet>(OperationStatus.Rejected, reason: "LIMIT_EXCEEDED");
            cancellationToken.ThrowIfCancellationRequested();
            var token = writable ? new PropertyEditToken(expected, target, definition.SchemaId, definition.SchemaVersion,
                PropertyGeometry(target), HostingTimeProvider.GetTimestamp(), _hostingOptions.Limits.PropertyLifetime) : null;
            if (token is not null) _hostingProperties.Add(token, new(matches[0].Registration, definition));
            ScheduleHostingExpiry();
            return HostingResult<PropertySheet>(OperationStatus.Succeeded, new PropertySheet(target, expected, definition.SchemaId,
                definition.SchemaVersion, readOnly ? [.. definition.Fields.Select(f => f with { ReadOnly = true, ReadOnlyReason = "DIAGRAM_ACCESS_DENIED" })] : definition.Fields,
                definition.SupportedPatchGroups.IsDefault ? [] : definition.SupportedPatchGroups,
                readOnly || definition.AllowedTypes.IsDefault ? [] : definition.AllowedTypes, token));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        { return HostingResult<PropertySheet>(OperationStatus.Failed, reason: "PROPERTY_POLICY_FAILED"); }
    }
    private string? PropertyFailure(PropertyEditToken edit)
    {
        if (edit.Document.SessionId != _sessionIdentity || !Matches(edit.Document)) return "GUARD_STALE";
        if (Expired(edit.IssuedAt, edit.Lifetime)) return "TOKEN_EXPIRED";
        return edit.Retired || !_hostingProperties.ContainsKey(edit) || edit.Geometry is not null && !Matches(edit.Geometry) ? "GUARD_STALE" : null;
    }
    private static bool ValidPropertyValue(PropertyValue value, PropertyValueKind kind, ImmutableArray<PropertyValue> allowed,
        double? minimum, double? maximum, int? maximumLength)
    {
        if (value is null || value.Kind != kind || !allowed.IsDefaultOrEmpty && !allowed.Contains(value)) return false;
        if (kind == PropertyValueKind.Text && maximumLength is { } length && value.TextValue.Length > length) return false;
        var number = kind == PropertyValueKind.Number ? value.NumberValue : kind == PropertyValueKind.Integer ? value.IntegerValue : (double?)null;
        return number is null || (minimum is null || number >= minimum) && (maximum is null || number <= maximum);
    }
    private ImmutableArray<OperationDiagnostic> ValidateHostingPatch(NativePropertyDefinition definition, PropertyPatch patch)
    {
        if (patch.Fields.Count > _hostingOptions!.Limits.ArgumentFields) return [PropertyError("LIMIT_EXCEEDED", "The property patch exceeds the argument-field limit.")];
        var errors = ImmutableArray.CreateBuilder<OperationDiagnostic>();
        foreach (var field in patch.Fields.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var schema = definition.Fields.SingleOrDefault(f => StringComparer.Ordinal.Equals(f.Id, field.Key));
            if (schema is null || schema.ReadOnly || !ValidPropertyValue(field.Value, schema.Kind, schema.AllowedValues, schema.Minimum, schema.Maximum, schema.MaximumLength))
                errors.Add(PropertyError("PROPERTY_VALUE_INVALID", "A property field is unknown, read-only or outside its constraints."));
        }
        if (patch.Type is not null && (definition.AllowedTypes.IsDefaultOrEmpty || !definition.AllowedTypes.Contains(patch.Type)))
            errors.Add(PropertyError("PROPERTY_TYPE_INVALID", "The requested semantic type is not an allowed transition."));
        if ((!patch.Fields.IsEmpty || patch.Type is not null) && (definition.SupportedPatchGroups.IsDefaultOrEmpty ||
            !definition.SupportedPatchGroups.Any(g => patch.Fields.Keys.All(g.FieldIds.Contains) && (patch.Type is null || g.AllowsTypeChange))))
            errors.Add(PropertyError("PROPERTY_COMBINATION_UNSUPPORTED", "The requested property fields cannot be applied atomically together."));
        return errors.ToImmutable();
    }
    private NativeActionPlanResult PlanHostingProperties(PropertyEditToken edit, PropertyPatch patch)
    {
        var entry = _hostingProperties[edit];
        var errors = ValidateHostingPatch(entry.Definition, patch);
        if (!errors.IsEmpty) return new NativeActionPlanResult.Rejected(errors);
        try
        {
            var context = HostingPolicyContext(PropertyTargets(edit.Target));
            var current = entry.Registration.Policy.Inspect(context, edit.Target);
            if (current is null || current.SchemaId != edit.SchemaId || current.SchemaVersion != edit.SchemaVersion)
                return new NativeActionPlanResult.Rejected([PropertyError("SCHEMA_STALE", "The target property schema is no longer current.")]);
            errors = ValidateHostingPatch(current, patch);
            if (!errors.IsEmpty) return new NativeActionPlanResult.Rejected(errors);
            var planned = entry.Registration.Policy.Plan(context, edit.Target, patch);
            if (planned is NativeActionPlanResult.Ready { Plan: NativeActionPlan.Command { Completion: not null } })
                return new NativeActionPlanResult.Rejected([PropertyError("PROPERTY_PLAN_INVALID", "Property application cannot add a navigation or selection completion.")]);
            // Geometry property edits share managed body eligibility and containment with
            // Editing.Apply. The native command processor remains the final validator.
            if (edit.Geometry is not null && planned is NativeActionPlanResult.Ready { Plan: NativeActionPlan.Command native })
                return native.Value switch
                {
                    MoveVisualStateCommand move => Inceptus.DiagramEngine.Canvas2D.Interaction.Canvas2DNativeGeometryEditPlanner.Move(context.Document, CaptureStateUnderLock(),
                        [new(move.TargetVisualStateId, move.TargetPosition, move.RequestedPlacementMode)], _hostingOptions!.Contributions.SpatialEdits),
                    ResizeVisualStateCommand resize => Inceptus.DiagramEngine.Canvas2D.Interaction.Canvas2DNativeGeometryEditPlanner.Resize(context.Document, CaptureStateUnderLock(), resize.TargetVisualStateId, resize.TargetBounds),
                    _ => planned
                };
            return planned;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        { return new NativeActionPlanResult.Rejected([PropertyError("PROPERTY_POLICY_FAILED", "The property policy could not prepare the requested edit.")]); }
    }
    ValueTask<Operation<PropertyValidation>> IDiagramProperties.ValidateDraftAsync(PropertyEditToken edit, PropertyPatch patch, CancellationToken cancellationToken) =>
        UnderHostingGateAsync(() =>
        {
            lock (_sync)
            {
                PruneHostingResources();
                if (PropertyFailure(edit) is { } reason) return ValueTask.FromResult(HostingResult<PropertyValidation>(OperationStatus.Stale, reason: reason));
                var plan = PlanHostingProperties(edit, patch);
                var diagnostics = plan switch
                {
                    NativeActionPlanResult.Rejected rejected => rejected.Diagnostics,
                    NativeActionPlanResult.Unavailable unavailable => unavailable.Diagnostics,
                    NativeActionPlanResult.Ready { Plan: NativeActionPlan.Command command } => OperationDiagnostics.Copy(
                        _commandProcessor.ValidateAdvisory(command.Value, _document!.CaptureSnapshot()).Diagnostics, DiagnosticPhase.Command, _hostingOptions!.Limits.OperationDiagnostics),
                    NativeActionPlanResult.Ready { Plan: NativeActionPlan.NoChange } => [],
                    _ => ImmutableArray.Create(PropertyError("PROPERTY_PLAN_INVALID", "A property plan must be one atomic native command."))
                };
                return ValueTask.FromResult(HostingResult<PropertyValidation>(OperationStatus.Succeeded, new PropertyValidation(
                    !diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error), diagnostics)));
            }
        }, cancellationToken);

    ValueTask<Operation<CommitReceipt>> IDiagramProperties.ApplyAsync(PropertyEditToken edit, PropertyPatch patch, CancellationToken cancellationToken) =>
        UnderHostingGateAsync(() => ApplyHostingPropertiesUnderGateAsync(edit, patch, cancellationToken), cancellationToken);

    private async ValueTask<Operation<CommitReceipt>> ApplyHostingPropertiesUnderGateAsync(PropertyEditToken edit, PropertyPatch patch, CancellationToken cancellationToken)
    {
        ICommand command;
        lock (_sync)
        {
            PruneHostingResources();
            if (PropertyFailure(edit) is { } reason) return HostingResult<CommitReceipt>(OperationStatus.Stale, reason: reason);
            if (_hostingOptions!.AccessMode == NativeAccessMode.ReadOnly) return HostingResult<CommitReceipt>(OperationStatus.Rejected, reason: "ACCESS_DENIED");
            var plan = PlanHostingProperties(edit, patch);
            if (plan is NativeActionPlanResult.Rejected rejected) return HostingDiagnostics<CommitReceipt>(OperationStatus.Rejected, rejected.Diagnostics);
            if (plan is NativeActionPlanResult.Unavailable unavailable) return HostingDiagnostics<CommitReceipt>(OperationStatus.Unavailable, unavailable.Diagnostics);
            if (plan is NativeActionPlanResult.Ready { Plan: NativeActionPlan.NoChange }) return HostingResult<CommitReceipt>(OperationStatus.NoChange);
            if (plan is not NativeActionPlanResult.Ready { Plan: NativeActionPlan.Command prepared }) return HostingResult<CommitReceipt>(OperationStatus.Failed, reason: "PROPERTY_PLAN_INVALID");
            command = prepared.Value;
            if (PropertyFailure(edit) is { } finalReason) return HostingResult<CommitReceipt>(OperationStatus.Stale, reason: finalReason);
        }
        var result = await ExecuteHostingCommandUnderGateAsync(command, edit.Document, cancellationToken).ConfigureAwait(false);
        if (result.Commit.HasValue) lock (_sync)
        {
            edit.Retired = true;
            _hostingProperties.Remove(edit);
            PruneHostingResources();
            ScheduleHostingExpiry();
        }
        return result;
    }
    Operation<Unit> IDiagramProperties.Release(PropertyEditToken edit)
    {
        lock (_sync)
        {
            if (_closing || _closed) return HostingResult<Unit>(OperationStatus.Disposed);
            if (edit.Document.SessionId != _sessionIdentity) return HostingResult<Unit>(OperationStatus.Stale);
            var removed = _hostingProperties.Remove(edit);
            edit.Retired = true;
            ScheduleHostingExpiry();
            return HostingResult<Unit>(removed ? OperationStatus.Succeeded : OperationStatus.NoChange, new Unit());
        }
    }
}
