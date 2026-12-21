# Execution and verification

1. Add tests for H14 to ServiceChangeTests and ServiceChanges UI. Wire StayInquiryHandler.Offers, ServiceBooking.Changes and ServiceChanges to retain guests independently of room inventory.
2. Test and validate provider settings in ProviderCommercialServiceHandler and Web provider management. Render terms before booking, including StayOfferContracts and TravelerOfferCard.
3. Test snapshot, late boundaries and return settlement in ServiceSettlementPolicyTests. Implement ServiceBooking.Fulfilment, ServiceBooking.Changes, ServiceOperations and ServiceOps.tsx. Confirm ServiceConfirmationSlip shows frozen values.
4. Run dotnet build/test, Web checks and tools/service-uat/next-uat2.cjs on isolated SQL via NextServiceHostTests and Chromium. Exercise new scenarios with separate accounts and rerun service regression. Record actual pass/fail per scenario. Keep credentials, screenshots and temporary data outside Git.
