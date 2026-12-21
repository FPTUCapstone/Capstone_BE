# Operator QA verification plan

1. Extend GetOperatorDashboardMetricsQueryHandlerTests.cs with ownership, payment state, departure window, limit, empty data and payout cases. Add fields to GetOperatorDashboardMetricsQuery.cs and query them in GetOperatorDashboardMetricsQueryHandler.cs. Run the dashboard tests and build.
2. Use the existing authenticated forwarding pattern in app/api/v1/operator/dashboard/metrics/route.ts. Test the dashboard summary and actions in OperatorDashboard.tsx and dashboard components, including failed and empty results.
3. In parallel verify OperatorTourListView, OperatorTourStatusBadge, BookingDetailPanel and OperatorCouponListView against OP01/04/05. Check AddDepartureModal, TourExtraFields and operatorTourService for OP02/03, preserving existing saved values.
4. Run operator regression suites, lint, type checking and build. Report limitations and keep both branches local.
