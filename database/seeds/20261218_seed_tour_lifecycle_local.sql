-- LOCAL / UAT ONLY. Sample accounts and tour bookings that exercise the tour-lifecycle fixes:
--   * Tour Completion Service (a departure that already ended, booking still Confirmed)
--   * BR-158 partial cancellation (a fully paid 3-person booking 20 days out)
--   * sold-departure time lock + meeting-point notice (departures with sold seats)
--   * minimum participants: guaranteed badge and the 4-day low-enrolment operator warning
--   * participant detail correction before the 24-hour cutoff
-- Every account uses the shared test password Tripmate@1234 (ASP.NET Identity V3 hash below).
-- Dates are relative to the time the script runs. Idempotent: rows are keyed by email / code / title.
-- Never run against production. Guarded: run with sqlcmd -v TRIPMATE_LOCAL_SEED=yes
-- (without it sqlcmd stops on the undefined variable, and any other client hits the THROW).
IF N'$(TRIPMATE_LOCAL_SEED)' <> N'yes'
    THROW 51218, N'Local-only seed: pass -v TRIPMATE_LOCAL_SEED=yes to confirm this is not production.', 1;
GO
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
SET NOCOUNT ON;
BEGIN TRANSACTION;

DECLARE @now DATETIME2 = SYSUTCDATETIME();
DECLARE @today DATETIME2 = CAST(CAST(@now AS DATE) AS DATETIME2);
DECLARE @hash NVARCHAR(400) = N'AQAAAAIAAYagAAAAECs24tSYhleU+KPpt1CiVmMHzUluOwA3OAn68arjDPJfwMRsu0OwKDq7C67aaGW69g==';
DECLARE @policy NVARCHAR(500) =
    N'{"version":3,"atLeastSevenDaysPercent":100,"threeToSevenDaysPercent":50,"oneToThreeDaysPercent":0}';

------------------------------------------------------------------ accounts
DECLARE @accounts TABLE (email NVARCHAR(256), role VARCHAR(20), full_name NVARCHAR(150), phone NVARCHAR(20));
INSERT INTO @accounts VALUES
    (N'lc.admin@tripmate.test',     'Administrator', N'Quản trị viên LC', N'0900000001'),
    (N'lc.staff@tripmate.test',     'Staff',         N'Nhân viên kiểm duyệt LC', N'0900000002'),
    (N'lc.operator@tripmate.test',  'TourOperator',  N'Hội An Heritage Travel', N'0900000003'),
    (N'lc.traveler1@tripmate.test', 'Traveler',      N'Nguyễn Minh An', N'0900000004'),
    (N'lc.traveler2@tripmate.test', 'Traveler',      N'Trần Thu Hà', N'0900000005');

INSERT INTO dbo.Users (role, email, phone_number, password_hash, must_change_password, full_name, status,
                       email_verified_at, created_at, updated_at)
SELECT a.role, a.email, a.phone, @hash, 0, a.full_name, 'Active', @now, @now, @now
FROM @accounts AS a
WHERE NOT EXISTS (SELECT 1 FROM dbo.Users AS u WHERE u.email = a.email);

-- Re-running resets the shared password, so a changed local password never blocks the scenario.
UPDATE u SET u.password_hash = @hash, u.status = 'Active', u.failed_login_attempts = 0, u.lockout_end_utc = NULL
FROM dbo.Users AS u JOIN @accounts AS a ON a.email = u.email;

DECLARE @operator BIGINT = (SELECT user_id FROM dbo.Users WHERE email = N'lc.operator@tripmate.test');
DECLARE @t1 BIGINT = (SELECT user_id FROM dbo.Users WHERE email = N'lc.traveler1@tripmate.test');
DECLARE @t2 BIGINT = (SELECT user_id FROM dbo.Users WHERE email = N'lc.traveler2@tripmate.test');
DECLARE @admin BIGINT = (SELECT user_id FROM dbo.Users WHERE email = N'lc.admin@tripmate.test');

IF NOT EXISTS (SELECT 1 FROM dbo.OperatorProfiles WHERE user_id = @operator)
    INSERT INTO dbo.OperatorProfiles (user_id, company_name, tax_code, business_license_no, contact_phone,
                                      contact_address, commission_rate, approval_status, reviewed_by, reviewed_at,
                                      created_at, updated_at, contact_email)
    VALUES (@operator, N'Hội An Heritage Travel', N'4000000001', N'GP-LC-0001', N'0900000003',
            N'12 Trần Phú, Hội An, Quảng Nam', 10, 'Approved', @admin, @now, @now, @now, N'lc.operator@tripmate.test');

-- Seeded operators predate the e-contract gate: exempt them so they can sign in on Web.
IF OBJECT_ID(N'admin.OperatorContractLegacyExemptions', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM admin.OperatorContractLegacyExemptions WHERE operator_user_id = @operator)
    INSERT INTO admin.OperatorContractLegacyExemptions (operator_user_id, granted_at, reason)
    VALUES (@operator, @now, N'Local tour-lifecycle seed account');

------------------------------------------------------------------ catalogue
IF NOT EXISTS (SELECT 1 FROM catalog.POICategories WHERE name = N'Di sản')
    INSERT INTO catalog.POICategories (name, description) VALUES (N'Di sản', N'Di tích, phố cổ');
DECLARE @poiCategory INT = (SELECT TOP 1 category_id FROM catalog.POICategories WHERE name = N'Di sản');

IF NOT EXISTS (SELECT 1 FROM catalog.POIs WHERE name = N'Chùa Cầu (LC)')
    INSERT INTO catalog.POIs (category_id, name, description, latitude, longitude, address, city, indoor_outdoor,
                              avg_visit_duration_minutes, status, created_by, created_at, updated_at)
    VALUES (@poiCategory, N'Chùa Cầu (LC)', N'Biểu tượng phố cổ Hội An', 15.8770600, 108.3262800,
            N'Nguyễn Thị Minh Khai, Minh An, Hội An', N'Hội An', 'Outdoor', 60, 'Active', @admin, @now, @now);
IF NOT EXISTS (SELECT 1 FROM catalog.POIs WHERE name = N'Hội quán Phúc Kiến (LC)')
    INSERT INTO catalog.POIs (category_id, name, description, latitude, longitude, address, city, indoor_outdoor,
                              avg_visit_duration_minutes, status, created_by, created_at, updated_at)
    VALUES (@poiCategory, N'Hội quán Phúc Kiến (LC)', N'Hội quán người Hoa', 15.8772700, 108.3296300,
            N'46 Trần Phú, Minh An, Hội An', N'Hội An', 'Indoor', 45, 'Active', @admin, @now, @now);
DECLARE @poi1 BIGINT = (SELECT poi_id FROM catalog.POIs WHERE name = N'Chùa Cầu (LC)');
DECLARE @poi2 BIGINT = (SELECT poi_id FROM catalog.POIs WHERE name = N'Hội quán Phúc Kiến (LC)');

IF NOT EXISTS (SELECT 1 FROM catalog.Destinations WHERE name = N'Hội An')
    INSERT INTO catalog.Destinations (name) VALUES (N'Hội An');
DECLARE @destination BIGINT = (SELECT TOP 1 destination_id FROM catalog.Destinations WHERE name = N'Hội An');

IF NOT EXISTS (SELECT 1 FROM catalog.TourCategories WHERE code = 'CULTURE')
    INSERT INTO catalog.TourCategories (code, name, is_active) VALUES ('CULTURE', N'Văn hóa - Di sản', 1);
DECLARE @tourCategory INT = (SELECT TOP 1 category_id FROM catalog.TourCategories WHERE code = 'CULTURE');
DECLARE @policyTemplate BIGINT = (SELECT TOP 1 cancellation_policy_template_id FROM commerce.CancellationPolicyTemplates ORDER BY cancellation_policy_template_id);

------------------------------------------------------------------ tour
DECLARE @tourTitle NVARCHAR(200) = N'[LC] Phố cổ Hội An một ngày';
IF NOT EXISTS (SELECT 1 FROM commerce.Tours WHERE title = @tourTitle)
BEGIN
    INSERT INTO commerce.Tours (operator_user_id, version_no, category_id, title, description, destination, base_price,
                                duration_days, transport_mode, status, reviewed_by, reviewed_at, published_at,
                                submitted_at_utc, created_at, updated_at, time_zone_id, highlights, inclusions,
                                exclusions, cancellation_policy_template_id, destination_summary, allow_deposit)
    VALUES (@operator, 1, @tourCategory, @tourTitle,
            N'Tour đi bộ phố cổ Hội An dùng cho kiểm thử vòng đời đặt tour.', N'Hội An', 1000000, 1, 'Walking',
            'Published', @admin, @now, @now, @now, @now, @now, N'Asia/Ho_Chi_Minh',
            N'Chùa Cầu\nHội quán Phúc Kiến', N'Hướng dẫn viên\nVé tham quan', N'Ăn uống cá nhân',
            @policyTemplate, N'Hội An', 0);
END;
DECLARE @tour BIGINT = (SELECT tour_id FROM commerce.Tours WHERE title = @tourTitle);

IF NOT EXISTS (SELECT 1 FROM commerce.TourDestinations WHERE tour_id = @tour)
    INSERT INTO commerce.TourDestinations (tour_id, destination_id, sequence_no) VALUES (@tour, @destination, 1);
IF NOT EXISTS (SELECT 1 FROM commerce.TourItineraryItems WHERE tour_id = @tour)
    INSERT INTO commerce.TourItineraryItems (tour_id, day_no, sequence_no, poi_id, planned_time, stay_duration_minutes,
                                             notes, is_required_for_weather, transport_mode_to_next)
    VALUES (@tour, 1, 1, @poi1, '08:00', 120, N'Tập trung và tham quan Chùa Cầu', 0, 'Walking'),
           (@tour, 1, 2, @poi2, '11:00', 90, N'Hội quán Phúc Kiến', 0, NULL);

------------------------------------------------------------------ departures
-- 07:30 to 17:00 Vietnam time (00:30 to 10:00 UTC) on the chosen day.
DECLARE @schedules TABLE (code VARCHAR(10), day_offset INT, minimum INT, total INT);
INSERT INTO @schedules VALUES
    ('ENDED', -2, 1, 20),     -- ended: Tour Completion Service closes it
    ('GROUP', 20, 6, 20),     -- 3-person paid booking: partial cancellation, 100% tier
    ('LOWENR', 4, 8, 20),     -- starts within 4 days, 2/8 participants: operator warning + badge
    ('OPEN', 30, 4, 20),      -- no sales: dates may still be edited
    ('TIER50', 12, 2, 20);    -- guaranteed (2/2), 50% tier, participant correction

INSERT INTO commerce.TourSchedules (tour_id, start_datetime, end_datetime, meeting_point, total_capacity,
                                    reserved_capacity, status, created_at, meeting_latitude, meeting_longitude,
                                    minimum_capacity, adult_price, child_price, infant_price)
SELECT @tour,
       DATEADD(MINUTE, 30, DATEADD(DAY, s.day_offset, @today)),
       DATEADD(HOUR, 10, DATEADD(DAY, s.day_offset, @today)),
       N'Cổng Chùa Cầu (' + s.code + N')', s.total, 0, 'Scheduled', @now, 15.8770600, 108.3262800,
       s.minimum, 1000000, 500000, 0
FROM @schedules AS s
WHERE NOT EXISTS (SELECT 1 FROM commerce.TourSchedules AS e
                  WHERE e.tour_id = @tour AND e.meeting_point = N'Cổng Chùa Cầu (' + s.code + N')');

------------------------------------------------------------------ bookings
DECLARE @bookings TABLE (code VARCHAR(30), schedule_code VARCHAR(10), traveler BIGINT, total DECIMAL(18,2));
INSERT INTO @bookings VALUES
    ('BK-UAT-LC-0001', 'ENDED',  @t1, 2000000),
    ('BK-UAT-LC-0002', 'GROUP',  @t1, 2500000),
    ('BK-UAT-LC-0003', 'LOWENR', @t2, 2000000),
    ('BK-UAT-LC-0004', 'TIER50', @t2, 2000000);

DECLARE @participants TABLE (booking_code VARCHAR(30), seq INT, full_name NVARCHAR(150), ptype VARCHAR(10),
                             price DECIMAL(18,2));
INSERT INTO @participants VALUES
    ('BK-UAT-LC-0001', 1, N'Nguyễn Minh An', 'Adult', 1000000),
    ('BK-UAT-LC-0001', 2, N'Lê Bảo Ngọc', 'Adult', 1000000),
    ('BK-UAT-LC-0002', 1, N'Nguyễn Minh An', 'Adult', 1000000),
    ('BK-UAT-LC-0002', 2, N'Phạm Quốc Huy', 'Adult', 1000000),
    ('BK-UAT-LC-0002', 3, N'Nguyễn Minh Khôi', 'Child', 500000),
    ('BK-UAT-LC-0003', 1, N'Trần Thu Hà', 'Adult', 1000000),
    ('BK-UAT-LC-0003', 2, N'Võ Thành Nam', 'Adult', 1000000),
    ('BK-UAT-LC-0004', 1, N'Trần Thu Hà', 'Adult', 1000000),
    ('BK-UAT-LC-0004', 2, N'Nguyen Van Nam', 'Adult', 1000000); -- name typo to correct (no diacritics)

INSERT INTO commerce.Bookings (booking_code, traveler_user_id, tour_schedule_id, quantity, unit_price, discount_amount,
                               total_amount, status, payment_status, booked_at, payment_expires_at,
                               cancellation_policy_snapshot, payment_flow, payment_plan, balance_amount, paid_amount)
SELECT b.code, b.traveler, s.schedule_id,
       (SELECT COUNT(*) FROM @participants AS p WHERE p.booking_code = b.code),
       1000000, 0, b.total, 'Confirmed', 'Paid', DATEADD(DAY, -25, @now), DATEADD(MINUTE, 15, DATEADD(DAY, -25, @now)),
       @policy, 'PlatformCollectedLegacy', 'Full', 0, b.total
FROM @bookings AS b
JOIN commerce.TourSchedules AS s
    ON s.tour_id = @tour AND s.meeting_point = N'Cổng Chùa Cầu (' + b.schedule_code + N')'
WHERE NOT EXISTS (SELECT 1 FROM commerce.Bookings AS e WHERE e.booking_code = b.code);

INSERT INTO commerce.BookingParticipants (booking_id, full_name, phone_number, participant_type, list_price)
SELECT bk.booking_id, p.full_name, N'0900000099', p.ptype, p.price
FROM @participants AS p
JOIN commerce.Bookings AS bk ON bk.booking_code = p.booking_code
WHERE NOT EXISTS (SELECT 1 FROM commerce.BookingParticipants AS e WHERE e.booking_id = bk.booking_id)
ORDER BY p.booking_code, p.seq;

-- Seats held by the seeded bookings (recomputed so re-runs stay consistent).
UPDATE s
SET s.reserved_capacity = ISNULL((SELECT SUM(b.quantity) FROM commerce.Bookings AS b
                                  WHERE b.tour_schedule_id = s.schedule_id
                                    AND b.status IN ('PendingPayment', 'DepositPaid', 'Confirmed', 'Completed')), 0)
FROM commerce.TourSchedules AS s
WHERE s.tour_id = @tour;

INSERT INTO payment.PaymentTransactions (booking_id, gateway, gateway_transaction_ref, amount, currency,
                                         transaction_type, status, order_code, created_at, succeeded_at,
                                         updated_at, commission_rate_applied, installment_type)
SELECT bk.booking_id, 'Mock', CONCAT('MOCK-', bk.booking_code), bk.total_amount, 'VND', 'Payment', 'Success',
       900000000 + bk.booking_id, bk.booked_at, DATEADD(MINUTE, 2, bk.booked_at), @now, 10, 'Full'
FROM commerce.Bookings AS bk
WHERE bk.booking_code LIKE 'BK-UAT-LC-%'
  AND NOT EXISTS (SELECT 1 FROM payment.PaymentTransactions AS t
                  WHERE t.booking_id = bk.booking_id AND t.transaction_type = 'Payment');

INSERT INTO commerce.Tickets (booking_id, ticket_code, status, issued_at, expires_at)
SELECT bk.booking_id, CONCAT('TK-', SUBSTRING(bk.booking_code, 4, 20)), 'Valid', DATEADD(MINUTE, 3, bk.booked_at),
       DATEADD(DAY, 1, s.start_datetime)
FROM commerce.Bookings AS bk
JOIN commerce.TourSchedules AS s ON s.schedule_id = bk.tour_schedule_id
WHERE bk.booking_code LIKE 'BK-UAT-LC-%'
  AND NOT EXISTS (SELECT 1 FROM commerce.Tickets AS t WHERE t.booking_id = bk.booking_id);

COMMIT TRANSACTION;

SELECT u.email, u.role FROM dbo.Users AS u WHERE u.email LIKE N'lc.%@tripmate.test' ORDER BY u.user_id;
SELECT b.booking_id, b.booking_code, b.status, b.quantity, s.schedule_id, s.start_datetime, s.minimum_capacity
FROM commerce.Bookings AS b JOIN commerce.TourSchedules AS s ON s.schedule_id = b.tour_schedule_id
WHERE b.booking_code LIKE 'BK-UAT-LC-%' ORDER BY b.booking_id;
