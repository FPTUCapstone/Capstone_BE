/* UC-10 phase 1a: persist the Traveler's two flexibility choices (shorter visits, lunch break)
   on planning.SchedulingRequests so that editing and regenerating keep using them.
   Additive, idempotent, and rerunnable: existing rows and clients that send neither choice get 0. */
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'planning.SchedulingRequests', N'U') IS NULL
    THROW 51210, 'planning.SchedulingRequests must exist before applying the scheduling flexibility migration.', 1;

IF COL_LENGTH(N'planning.SchedulingRequests', N'allow_shorter_visits') IS NULL
    ALTER TABLE planning.SchedulingRequests ADD allow_shorter_visits BIT NOT NULL
        CONSTRAINT DF_SchedulingRequests_AllowShorterVisits DEFAULT 0;

IF COL_LENGTH(N'planning.SchedulingRequests', N'lunch_break') IS NULL
    ALTER TABLE planning.SchedulingRequests ADD lunch_break BIT NOT NULL
        CONSTRAINT DF_SchedulingRequests_LunchBreak DEFAULT 0;

COMMIT TRANSACTION;