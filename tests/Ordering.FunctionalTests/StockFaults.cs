using System.Threading;

using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace eShop.Ordering.FunctionalTests;

/// <summary>Injects a single retryable PostgreSQL failure on demand.</summary>
public sealed class StockFaults : DbCommandInterceptor, IDbTransactionInterceptor
{
    private int _failOutboxInsert;
    private int _failCommit;
    private int _triggered;

    public bool Triggered => Volatile.Read(ref _triggered) > 0;

    public void FailNextOutboxInsert()
    {
        Volatile.Write(ref _triggered, 0);
        Volatile.Write(ref _failOutboxInsert, 1);
    }

    public void FailNextCommit()
    {
        Volatile.Write(ref _triggered, 0);
        Volatile.Write(ref _failCommit, 1);
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        MaybeFailOutboxInsert(command);
        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        MaybeFailOutboxInsert(command);
        return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }

    public ValueTask<InterceptionResult> TransactionCommittingAsync(
        DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _failCommit, 0) == 1)
        {
            Interlocked.Increment(ref _triggered);
            throw Transient();
        }

        return ValueTask.FromResult(result);
    }

    private void MaybeFailOutboxInsert(DbCommand command)
    {
        if (command.CommandText.Contains("INSERT INTO ordering.\"IntegrationEventLog\"", StringComparison.Ordinal)
            && Interlocked.Exchange(ref _failOutboxInsert, 0) == 1)
        {
            Interlocked.Increment(ref _triggered);
            throw Transient();
        }
    }

    private static NpgsqlException Transient() => new("Injected transient failure", new TimeoutException());
}
