using Microsoft.EntityFrameworkCore;
using Rbs.Application.Abstractions;

namespace Rbs.Infrastructure.Persistence;

/// <summary>
/// Gap-free numbers (gap C2): the counter row is locked (ON CONFLICT DO UPDATE on PostgreSQL, UPDLOCK/HOLDLOCK on SQL Server)
/// and incremented inside the caller's transaction, so a rolled-back bill also rolls back its number and two cashiers can
/// never get the same one.
/// </summary>
public sealed class SequenceService(RbsDbContext db) : ISequenceService
{
    public async Task<int> NextAsync(int outletId, string sequenceKey, string period, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Document numbers must be taken inside the transaction that saves the document.");
        var query = DatabaseProviders.Of(db) == DatabaseProvider.SqlServer
            ? db.Database.SqlQuery<int>($"""
                IF NOT EXISTS (SELECT 1 FROM DocumentSequences WITH (UPDLOCK, HOLDLOCK)
                               WHERE OutletId = {outletId} AND SequenceKey = {sequenceKey} AND Period = {period})
                    INSERT INTO DocumentSequences (OutletId, SequenceKey, Period, LastNo) VALUES ({outletId}, {sequenceKey}, {period}, 0);
                UPDATE DocumentSequences WITH (UPDLOCK, HOLDLOCK)
                   SET LastNo = LastNo + 1
                OUTPUT inserted.LastNo AS [Value]
                 WHERE OutletId = {outletId} AND SequenceKey = {sequenceKey} AND Period = {period};
                """)
            : db.Database.SqlQuery<int>($"""
                INSERT INTO "DocumentSequences" ("OutletId", "SequenceKey", "Period", "LastNo")
                VALUES ({outletId}, {sequenceKey}, {period}, 1)
                ON CONFLICT ("OutletId", "SequenceKey", "Period")
                DO UPDATE SET "LastNo" = "DocumentSequences"."LastNo" + 1
                RETURNING "LastNo" AS "Value"
                """);
        var result = await query.ToListAsync(ct);
        return result.Single();
    }
}
