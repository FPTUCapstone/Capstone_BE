# Direct refund and legacy payout UAT scope

| Test case | Expected result |
| --- | --- |
| UC-42 F9-TC8 | N/A on Mobile. On Web, the Tour Operator reports the transfer on the direct refund case after the Traveler confirms the recipient account. |
| UC-42 F9-TC9 | N/A. The legacy refund reconciliation screen and its Confirm Receipt action are retired from Web. |
| UC-67 F2-TC9 | A verified PayOS transfer recorded after the booking deadline creates one direct refund case per payment transaction. Repeated notifications do not create extra cases. A timely transfer delivered late can still confirm a booking whose hold has not already been released. |
| UC-71 F5-TC8 | OperatorDirect bookings are excluded from payout candidates. The scheduled payout run and retry sweep are disabled. Monthly commission remains available. |
