using Microsoft.EntityFrameworkCore;
using Rbs.Application.Abstractions;
using Rbs.Infrastructure.Persistence.Providers;

namespace Rbs.Infrastructure.Persistence;

public sealed class SequenceService(RbsDbContext db) : ISequenceService
{
    public Task<int> NextAsync(int outletId, string sequenceKey, string period, CancellationToken ct) =>
        NextBlockAsync(outletId, sequenceKey, period, 1, ct);

    public async Task<int> NextBlockAsync(int outletId, string sequenceKey, string period, int count, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Document numbers must be taken inside the transaction that saves the document.");
        var query = DatabaseProviders.Of(db) == DatabaseProvider.SqlServer
            ? db.Database.SqlQuery<int>($"""
                IF NOT EXISTS (SELECT 1 FROM DocumentSequences WITH (UPDLOCK, HOLDLOCK)
                               WHERE OutletId = {outletId} AND SequenceKey = {sequenceKey} AND Period = {period})
                    INSERT INTO DocumentSequences (OutletId, SequenceKey, Period, LastNo) VALUES ({outletId}, {sequenceKey}, {period}, 0);
                UPDATE DocumentSequences WITH (UPDLOCK, HOLDLOCK)
                   SET LastNo = LastNo + {count}
                OUTPUT inserted.LastNo AS [Value]
                 WHERE OutletId = {outletId} AND SequenceKey = {sequenceKey} AND Period = {period};
                """)
            : db.Database.SqlQuery<int>($"""
                INSERT INTO "DocumentSequences" ("OutletId", "SequenceKey", "Period", "LastNo")
                VALUES ({outletId}, {sequenceKey}, {period}, {count})
                ON CONFLICT ("OutletId", "SequenceKey", "Period")
                DO UPDATE SET "LastNo" = "DocumentSequences"."LastNo" + {count}
                RETURNING "LastNo" AS "Value"
                """);
        var last = (await query.ToListAsync(ct)).Single();
        return last - count + 1;
    }
}
