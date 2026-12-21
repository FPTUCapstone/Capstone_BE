# TM-253 · Regression plan

1. Test the cancellation and activation boundaries in ServiceBooking and the payment recovery handler. Run the corresponding domain and application test filters.
2. Test ServiceCapacity and ServiceOperations under delayed return and overlapping actions, then verify with the SQL Server integration fixture.
3. Test InAppNotificationChangeInterceptor for creation and committed delivery, suppress changes of read status, and check the Flutter push coordinator on startup and resumed sessions.
4. Test TravelerServiceRequestsPage and BookingDecisionOutcomeView for stale details and conflicts. Verify Web, Mobile and API results and provide a separate manual checklist for device, payment and outage testing.
