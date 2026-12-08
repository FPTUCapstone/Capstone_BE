# Traveler tour contract implementation plan

1. Add the PDF version and booking acceptance tables using an idempotent SQL migration. Add scoped upload and download handlers and tests for ownership and version preservation.
2. Extend the tour booking quote and create request with PDF version and acceptance data. Persist the acceptance in the existing serializable create handler. Cover stale quotes, replaced PDFs, and idempotent retries.
3. Extend web booking proxy, checkout, operator tour editor and traveler booking detail. Verify with the frontend test, typecheck, lint and build commands.
4. Extend the mobile booking data source, cubit and checkout and add booking PDF access using the existing viewer. Verify with Flutter analysis and tests.
5. Run full-payment and deposit scenarios, payment retries, missing-PDF compatibility and cross-account access checks.
