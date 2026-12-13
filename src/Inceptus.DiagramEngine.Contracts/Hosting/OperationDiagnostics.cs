using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Diagnostics;

namespace Inceptus.DiagramEngine.Contracts.Hosting;

internal static class OperationDiagnostics
{
    internal static ImmutableArray<OperationDiagnostic> Copy(IEnumerable<Diagnostic>? source, DiagnosticPhase phase, int maximum = 32)
    {
        if (source is null) return [];
        var result = ImmutableArray.CreateBuilder<OperationDiagnostic>();
        var omitted = 0;
        foreach (var diagnostic in source)
        {
            if (result.Count == maximum) { omitted++; continue; }
            result.Add(new OperationDiagnostic(diagnostic.Code, diagnostic.Severity, phase,
                diagnostic.Message.Length > 2048 ? diagnostic.Message[..2048] : diagnostic.Message));
        }
        if (omitted > 0) result.Add(new OperationDiagnostic("DIAGRAM_DIAGNOSTIC_LIMIT", DiagnosticSeverity.Warning,
            phase, FormattableString.Invariant($"{omitted} additional operation diagnostics omitted; model validation remains separate.")));
        return result.ToImmutable();
    }
}
