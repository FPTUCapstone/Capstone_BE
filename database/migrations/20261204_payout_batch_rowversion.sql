/*
    QA-P0-TM82-TM106-TM110 (Task D1): adds an optimistic-concurrency token to
    payment.PayoutBatch.

    MarkPayoutBatchResolvedCommandHandler already catches DbUpdateConcurrencyException around
    its SaveChangesAsync call, but no concurrency column was ever added to this table — so that
    catch was unreachable. Two concurrent Administrator actions on the same batch (Retry vs.
    Retry, or Retry vs. Resolve) can silently race: whichever SaveChangesAsync commits last wins,
    with no exception and no audit trail of the lost update, and (addressed separately in Task
    D3) a concurrent Retry can send the gateway transfer twice.

    ROWVERSION (SQL Server's auto-incrementing binary timestamp) needs no application code to
    bump it — EF Core maps it with .IsRowVersion() and that mapping is all that is required for
    a second concurrent SaveChangesAsync to fail with DbUpdateConcurrencyException instead of
    silently overwriting the row.

    Non-destructive and idempotent: the ADD COLUMN is guarded by sys.columns.
*/
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.columns
    WHERE object_id = OBJECT_ID(N'payment.PayoutBatch') AND name = N'row_version')
BEGIN
    ALTER TABLE payment.PayoutBatch ADD row_version ROWVERSION NOT NULL;
END
GO
