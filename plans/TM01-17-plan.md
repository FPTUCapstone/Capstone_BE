# Traveler QA fixes

Approved for TM01 and TM03–TM17 after the developer excluded TM02. Work on the two isolated fix/traveler-qa-tm01-17 branches. Preserve unrelated edits in the original working directories.

| Stage | Files to inspect and change as needed | Acceptance checks |
| --- | --- | --- |
| Chat state | GroupChatImagesController.cs, DirectChatHandlers.cs, DirectChatHub.cs, FriendshipHandlers.cs, useMessenger.ts, GroupChatHub.tsx, MessageActions.tsx | No recalled preview or exposed reply markers. Validate both participants, supported reactions, stale requests and pin state. |
| Booking | TourBookingPage.tsx, TourBookingView.tsx, GetTourDetailQueryHandler.cs, GetTravelerTripQueryHandler.cs, BookedTourItineraryTimeline.cs | Verify departure changes both ways, quote failures, bookability and timeline consistency using fixtures. Never fabricate missing times or destinations. |
| Preferences and reviews | TravelerPreferenceCatalog.cs, TravelPreferencesForm.tsx, CanonicalTripReviewPage.tsx | Distinct selections and counts after preset use and removal, meaningful examples, dirty navigation protection. |
| Services and controls | SupportChat.tsx, CommercialServicesCatalog.tsx, CommercialServiceDetailBooking.tsx, TravelerStays.tsx, WeatherLocationSearch.tsx, CreateExpenseModal.tsx, FriendsPanel.tsx | Exercise narrow UI, filter round trips, exact city matches, user input and invalid amounts. |

Use adjacent regression tests with Vitest and dotnet test filters. Review each change against the spec and existing contracts. Recheck npm test, lint, typecheck, build and dotnet test. Separate environment limitations from failed assertions. No production data edits or public deployment. Browser QA resumes only after implementation.
