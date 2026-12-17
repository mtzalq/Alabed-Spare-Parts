using Alabed.Application.Abstractions;

namespace Alabed.Infrastructure.Persistence;

/// <inheritdoc cref="IPostedEditGate"/>
public sealed class PostedEditGate(AlabedDbContext context) : IPostedEditGate
{
    public async Task RunAsync(Func<Task> work, CancellationToken ct = default)
    {
        // Edit owns a fresh database snapshot. Do not compute a diff against EF identity-map
        // values left over from opening the editor. All validation and mutations run in this tx.
        context.ChangeTracker.Clear();
        await using var tx = await context.Database.BeginTransactionAsync(ct);
        try
        {
            await PostedDocumentGuards.SuspendInvoiceGuardsAsync(context, ct);
            await work();
            await PostedDocumentGuards.RestoreInvoiceGuardsAsync(context, ct);
            await tx.CommitAsync(ct);
        }
        catch
        {
            await tx.RollbackAsync(ct); // also restores the triggers (DDL is transactional)
            context.ChangeTracker.Clear(); // nothing from the failed edit may linger in the context
            throw;
        }
    }
}
