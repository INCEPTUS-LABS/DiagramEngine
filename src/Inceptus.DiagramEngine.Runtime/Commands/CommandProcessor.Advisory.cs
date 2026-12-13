using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Documents;

namespace Inceptus.DiagramEngine.Runtime.Commands;

public sealed partial class CommandProcessor
{
    internal CommandValidationResult ValidateAdvisory(ICommand command, DocumentSnapshot snapshot)
    {
        _handlers.TryGet(command.TypeId, out var handler);
        var envelope = _validation.ValidateEnvelope(command, snapshot, handler);
        return envelope.IsValid ? _validation.ValidateDelegated(command, snapshot, CancellationToken.None) : envelope;
    }
}
