/* UC-10 fill prompt: the Traveler answered the spare-time prompt ("Add" or "No") for this request's draft, so no
   device asks again until an edit frees time or the draft is regenerated (fill_prompt_closed).
   Additive, idempotent, and rerunnable: existing rows get 0 (the prompt may be shown). */
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'planning.SchedulingRequests', N'U') IS NULL
    THROW 51215, 'planning.SchedulingRequests must exist before applying the fill prompt migration.', 1;

IF COL_LENGTH(N'planning.SchedulingRequests', N'fill_prompt_closed') IS NULL
    ALTER TABLE planning.SchedulingRequests ADD fill_prompt_closed BIT NOT NULL
        CONSTRAINT DF_SchedulingRequests_FillPromptClosed DEFAULT 0;

COMMIT TRANSACTION;
