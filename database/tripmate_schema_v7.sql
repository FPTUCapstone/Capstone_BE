/* =====================================================================
   TripMate — Smart Travel Planner & Travel Services Platform
   Physical Database Design v7 (SQL Server / T-SQL)

   v7 changes vs v6:

     1. dbo.Messages.message_type CHECK constraint widened to add 'Alert'
        and 'PushNotification' — the real SRS §5.3 Application Messages
        List uses "Alert pop-up" and "Push notification" as distinct
        message types alongside the five already supported
        (InLine/ToastMessage/RedUnderTextbox/Modal/BottomSheet). "Alert
        pop-up" and "Push notification" map to the new 'Alert' and
        'PushNotification' values; "Confirmation pop-up" and "Modal
        dialog" both map to the existing 'Modal' value (no new value
        needed for those two).
     2. dbo.Messages seed data replaced: the v6 seed rows were 5
        illustrative placeholder rows copied from the SRS template before
        §5.3 was authored for TripMate. Replaced with the full, real
        130-row Application Messages List (MSG01–MSG130) from the
        authored SRS §5.3.
     3. TM-98 documentation clarification only (no DDL or seed-data
        change): TM-98 leaves catalog.POIs.scenic_score and photo_rating
        NULL on creation. Populating them later requires a separately
        approved aggregation flow.
     4. TM-70 adds commerce.Tours.destination as nullable NVARCHAR(300)
        using Vietnamese_100_CI_AS and enforces whole-VND base_price
        values. Existing v7 databases use the matching idempotent script
        in database/migrations/20260915_add_tour_search_fields.sql.

   v6 changes vs v5:

     1. REMOVED dbo.BusinessRules, dbo.Screens, dbo.ScreenMessageTriggers —
        this mapping (which screen shows which message, enforcing which
        business rule) is documentation, not a runtime query the app makes,
        so it moved to database/screen_message_business_rule_mapping.md
        instead. dbo.Messages is KEPT — message_code -> content_template
        lookup is a real runtime need.
     2. RE-ADDED dbo.LandingPageContents (removed in v4) — UC-66 "Update
        Landing Page Content" needs somewhere to write to; hard-coding the
        landing page in the frontend means every copy change needs a
        redeploy, which defeats having an Admin "update landing page"
        function at all.

   v5 changes vs v4:

     1. NEW dbo.BusinessRules, dbo.Screens, dbo.Messages,
        dbo.ScreenMessageTriggers (section 10) — a message catalog that
        ties a UI message (SRS §5.3 Application Messages List) to the
        screen that shows it and, where applicable, the business rule
        it enforces (SRS §5.1 Business Rules). ScreenMessageTriggers is
        the actual "trigger" table: one row = "on Screen X, Event Y
        fires Message Z (enforcing Rule R, if any)".

        IMPORTANT: SRS §5.1 and §5.3 are still template placeholder
        content (generic "cafeteria/asset" example rows, not authored
        for TripMate). Seed data below is illustrative only — copies
        the literal placeholder text from the spec so the table
        structure is demonstrable, NOT real TripMate copy. Replace
        with actual rule/message text once §5.1/§5.3 are written for
        TripMate, before relying on this table in the app.

   v4 changes vs v3 (design review pass):

     1. REMOVED dbo.OtpCodes — OTP lives a few minutes and is deleted on
        successful verification, so it belongs in a cache (Redis) with a
        TTL, not a relational table. No FK referenced this table.
     2. REMOVED dbo.LandingPageContents — not core to the system and
        deployed once. NOTE: this means UC-66 "Update Landing Page
        Content" can no longer be fulfilled through the database; landing
        page content becomes hard-coded in the frontend and requires a
        redeploy to change. Flagging this trade-off explicitly.
     3. NEW catalog.FavoritePOIs — lets a Traveler bookmark a POI.
     4. social.Reviews — added scenic_rating/photo_rating (only when
        target_type = 'POI'). The original Admin-seeded cold-start
        proposal was superseded by TM-98: catalog.POIs.scenic_score and
        photo_rating remain NULL on creation and may be populated only by
        a separately approved review-aggregation flow.
     5. commerce.BookingParticipants — added id_document_type,
        id_document_number, nationality for premium/international tours
        that require real identity verification. Contains PII — per
        Business Rule BR-33 (SRS §5.1), must be encrypted in transit and
        at rest.
     6. commerce.TourSchedules — added meeting_point (a specific dated
        departure's gathering point can differ from the tour's own POI
        stops).
     7. planning.ItineraryItems — added estimated_cost (per-stop CSP
        budget tracking) and recommendation_reason (explains why the CSP
        engine chose this stop).
     8. planning.SchedulingRequests — added search_radius_km ("explore
        around this area" requests).
     9. planning.Itineraries — added share_token + is_public, backing the
        "Shared Itinerary View" screen (public read-only itinerary link).

   v3 changes vs v2:

     1. rental.* (VehicleRentalProviders, Vehicles, VehicleBookings)
        replaced by commercial.* (ServiceProviders, Services,
        ServiceBookings, ServiceClickLogs) — one generic pattern shared
        by vehicle rental, hotel and restaurant partners instead of a
        separate 3-table set per vertical. See section 8 below.
     2. commercial.ServiceBookings.commission_amount +
        commercial.ServiceClickLogs — models TripMate's affiliate/
        commission revenue from 3rd-party service providers, which is
        a different revenue path from the Tour Operator commission
        already modeled via OperatorProfiles.commission_rate + Payouts.
     3. Documentation-only clarifications (no column changes):
          - trip.WeatherEvents is a short-retention cache/audit table,
            not a permanent archive — pair it with a purge job, not a
            schema change.
          - trip.OfflineSyncBatches/Items only reconcile data the
            mobile device COLLECTED while offline (GPS/state/check-in).
            Downloading POI/itinerary data FOR offline use (UC-16) is
            pure client-side caching and needs no backend table at all.

   v2 merged tripmate_schema.sql (schema-per-domain, semantic PKs,
   unified Itinerary, Vehicle Rental) with fixes ported from
   tripmate_schema_trial.dbml — see database/schema_comparison.md
   for that rationale. v2 additions carried into v3 unchanged:

     - commerce.TourSchedules            — recurring tour departures
     - commerce.BookingParticipants,
       commerce.Tickets, commerce.TicketQrCodes, commerce.CheckInLogs
                                          — per-person check-in (UC-43) +
                                            QR/signature table (Non-Screen
                                            Function: Dynamic QR Code
                                            Generation & Crypto Signer)
     - commerce.TourSearchRequests,
       commerce.TourRecommendationLogs   — UC-25 Tour Matching Algorithm
     - trip.OfflineSyncBatches/Items     — generic offline sync (UC-72)
     - dbo.RefreshTokens                 — JWT session management
     - social.GroupLocationSharing       — storage for location-sharing flag
     - trip.TripStateHistory             — FSM transition audit trail
     - commerce.Vouchers                 — max_discount_amount, usage_limit_per_user

   Everything else (schema-per-domain layout, BIGINT IDENTITY keys,
   Itinerary.source_type unification) is carried over unchanged.
   ===================================================================== */

-- CREATE DATABASE TripMateDb COLLATE Vietnamese_100_CI_AS;
-- GO
-- USE TripMateDb;
-- GO

-- Required when creating filtered indexes (including CMS draft uniqueness).
SET QUOTED_IDENTIFIER ON;
GO

CREATE SCHEMA catalog AUTHORIZATION dbo;
GO
CREATE SCHEMA commerce AUTHORIZATION dbo;
GO
CREATE SCHEMA planning AUTHORIZATION dbo;
GO
CREATE SCHEMA trip AUTHORIZATION dbo;
GO
CREATE SCHEMA payment AUTHORIZATION dbo;
GO
CREATE SCHEMA commercial AUTHORIZATION dbo;
GO
CREATE SCHEMA social AUTHORIZATION dbo;
GO
CREATE SCHEMA cms AUTHORIZATION dbo;
GO
CREATE SCHEMA admin AUTHORIZATION dbo;
GO

/* =====================================================================
   1. IDENTITY & ACCOUNTS  (dbo)
   Covers UC-01..UC-09, UC-34, UC-47..UC-51
   ===================================================================== */

CREATE TABLE dbo.Users (
    user_id             BIGINT IDENTITY(1,1) PRIMARY KEY,
    role                VARCHAR(20)   NOT NULL
        CONSTRAINT CK_Users_Role
        CHECK (role IN ('Traveler','TourOperator','Administrator','Staff','ServiceProvider')),
    email               NVARCHAR(256) NULL,
    phone_number        NVARCHAR(20)  NULL,
    password_hash       NVARCHAR(256) NULL,
    must_change_password BIT NOT NULL CONSTRAINT DF_Users_MustChangePassword DEFAULT (0),
    full_name           NVARCHAR(150) NOT NULL,
    avatar_url          NVARCHAR(500) NULL,
    status              VARCHAR(24)   NOT NULL DEFAULT 'Active'
        CHECK (status IN ('PendingEmailVerification','Active','Locked',
                           'PendingApproval','Rejected','Inactive')),
    status_before_lock  VARCHAR(24) NULL,
    locked_by_user_id   BIGINT NULL,
    locked_at_utc       DATETIME2 NULL,
    lock_reason         NVARCHAR(1000) NULL,
    email_verified_at   DATETIME2     NULL,
    phone_verified_at   DATETIME2     NULL,
    created_at          DATETIME2     NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at          DATETIME2     NOT NULL DEFAULT SYSUTCDATETIME(),
    last_login_at       DATETIME2     NULL,
    CONSTRAINT CK_Users_HasIdentifier CHECK (email IS NOT NULL OR phone_number IS NOT NULL),
    CONSTRAINT CK_Users_LockRecoveryState CHECK (
        (status <> 'Locked' AND status_before_lock IS NULL AND locked_by_user_id IS NULL
            AND locked_at_utc IS NULL AND lock_reason IS NULL)
        OR (status = 'Locked' AND (
            (status_before_lock IS NULL AND locked_by_user_id IS NULL AND locked_at_utc IS NULL AND lock_reason IS NULL)
            OR (status_before_lock IS NULL AND locked_by_user_id IS NULL
                AND locked_at_utc IS NOT NULL AND lock_reason IS NOT NULL
                AND LEN(LTRIM(RTRIM(lock_reason))) > 0)
            OR (status_before_lock IN ('PendingEmailVerification','Active','PendingApproval','Rejected','Inactive')
                AND locked_at_utc IS NOT NULL
                AND lock_reason IS NOT NULL AND LEN(LTRIM(RTRIM(lock_reason))) > 0)
        ))
    ),
    CONSTRAINT FK_Users_LockedBy FOREIGN KEY (locked_by_user_id)
        REFERENCES dbo.Users(user_id)
);
GO
CREATE UNIQUE INDEX UX_Users_Email ON dbo.Users(email) WHERE email IS NOT NULL;
CREATE UNIQUE INDEX UX_Users_Phone ON dbo.Users(phone_number) WHERE phone_number IS NOT NULL;
CREATE INDEX IX_Users_Role_Status ON dbo.Users(role, status);
GO

CREATE TABLE dbo.AuthProviders (
    auth_provider_id    BIGINT IDENTITY(1,1) PRIMARY KEY,
    user_id             BIGINT NOT NULL REFERENCES dbo.Users(user_id) ON DELETE CASCADE,
    provider            VARCHAR(20) NOT NULL CHECK (provider IN ('Google')),
    provider_user_id    NVARCHAR(255) NOT NULL,
    linked_at           DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_AuthProviders_Provider UNIQUE (provider, provider_user_id)
);
GO

-- NEW in v2 — UC-04/UC-05: JWT session issuance/revocation was previously untracked
CREATE TABLE dbo.RefreshTokens (
    refresh_token_id    BIGINT IDENTITY(1,1) PRIMARY KEY,
    user_id             BIGINT NOT NULL REFERENCES dbo.Users(user_id) ON DELETE CASCADE,
    token_hash          NVARCHAR(500) NOT NULL,
    expires_at          DATETIME2 NOT NULL,
    revoked_at          DATETIME2 NULL,
    device_info         NVARCHAR(300) NULL,
    created_at          DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO
CREATE INDEX IX_RefreshTokens_User ON dbo.RefreshTokens(user_id);
GO

CREATE TABLE admin.UserUnlockOperations (
    operation_id            BIGINT IDENTITY(1,1) PRIMARY KEY,
    administrator_user_id   BIGINT NOT NULL,
    idempotency_key         VARCHAR(128) NOT NULL,
    request_hash            VARCHAR(128) NOT NULL,
    target_user_id          BIGINT NOT NULL,
    restored_status         VARCHAR(24) NOT NULL,
    unlocked_at_utc         DATETIME2 NOT NULL,
    CONSTRAINT CK_UserUnlockOperations_RestoredStatus CHECK (
        restored_status IN ('PendingEmailVerification','Active','PendingApproval','Rejected','Inactive')
    ),
    CONSTRAINT FK_UserUnlockOperations_Administrator FOREIGN KEY (administrator_user_id)
        REFERENCES dbo.Users(user_id),
    CONSTRAINT FK_UserUnlockOperations_Target FOREIGN KEY (target_user_id)
        REFERENCES dbo.Users(user_id)
);
GO
CREATE UNIQUE INDEX UX_UserUnlockOperations_AdministratorKey
    ON admin.UserUnlockOperations(administrator_user_id, idempotency_key);
GO

-- v4: OtpCodes removed — OTP is short-lived (a few minutes) and deleted on
-- successful verification, so it belongs in a cache (Redis: key = user_id +
-- purpose, value = hashed code, TTL = expiry) rather than a SQL table.

CREATE TABLE dbo.TravelerProfiles (
    user_id                     BIGINT PRIMARY KEY
        REFERENCES dbo.Users(user_id) ON DELETE CASCADE,
    preferred_transport_mode   VARCHAR(20) NULL
        CHECK (preferred_transport_mode IN ('Walking','Motorbike','Car','PublicTransit')),
    travel_pace                VARCHAR(20) NULL CHECK (travel_pace IN ('Relaxed','Moderate','Fast')),
    risk_tolerance              VARCHAR(20) NULL CHECK (risk_tolerance IN ('Low','Medium','High')),
    food_preferences_json       NVARCHAR(1000) NULL,   -- JSON array, e.g. ["vegetarian","seafood"]
    interest_tags_json          NVARCHAR(1000) NULL,   -- JSON array of catalog.Tags.name
    updated_at                  DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO

CREATE TABLE dbo.OperatorProfiles (
    user_id             BIGINT PRIMARY KEY
        REFERENCES dbo.Users(user_id) ON DELETE CASCADE,
    company_name        NVARCHAR(200) NOT NULL,
    tax_code             NVARCHAR(50)  NOT NULL,
    business_license_no NVARCHAR(100) NOT NULL,
    contact_phone        NVARCHAR(20)  NULL,
    contact_address      NVARCHAR(300) NULL,
    commission_rate      DECIMAL(5,2)  NOT NULL DEFAULT 10.00
        CHECK (commission_rate BETWEEN 0 AND 100),
    approval_status      VARCHAR(20)   NOT NULL DEFAULT 'PendingApproval'
        CHECK (approval_status IN ('PendingApproval','Approved','Rejected')),
    rejection_reason     NVARCHAR(500) NULL,
    reviewed_by          BIGINT NULL REFERENCES dbo.Users(user_id),
    reviewed_at          DATETIME2 NULL,
    created_at           DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at           DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    -- UC-34: editable business profile (migrations/20261126_uc34_operator_profile_fields.sql).
    description          NVARCHAR(2000) NULL,
    contact_email        NVARCHAR(200)  NULL,
    website_url          NVARCHAR(300)  NULL,
    logo_url             NVARCHAR(500)  NULL,
    logo_public_id       NVARCHAR(300)  NULL,
    CONSTRAINT UQ_OperatorProfiles_TaxCode UNIQUE (tax_code)
);
GO

CREATE TABLE dbo.OperatorDocuments (
    document_id        BIGINT IDENTITY(1,1) PRIMARY KEY,
    operator_user_id   BIGINT NOT NULL REFERENCES dbo.OperatorProfiles(user_id) ON DELETE CASCADE,
    document_type      VARCHAR(30) NOT NULL
        CHECK (document_type IN ('BusinessLicense','TaxCertificate','Other')),
    file_url           NVARCHAR(500) NOT NULL,
    status             VARCHAR(20) NOT NULL DEFAULT 'Submitted'
        CHECK (status IN ('Submitted','Approved','Rejected')),
    uploaded_at        DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO
CREATE INDEX IX_OperatorDocuments_Operator ON dbo.OperatorDocuments(operator_user_id);
GO

-- UC-02: a committed cleanup reservation exists before each private Cloudinary upload.
-- The worker retries failed deletion and removes a reservation only after an asset is
-- absent or confirmed as a document of a committed registration.
CREATE TABLE dbo.OperatorDocumentCleanupOutbox (
    cleanup_id          BIGINT IDENTITY(1,1) PRIMARY KEY,
    public_id           NVARCHAR(500) NOT NULL,
    content_type        VARCHAR(32) NOT NULL
        CHECK (content_type IN ('application/pdf','image/jpeg','image/png')),
    expected_reference  NVARCHAR(500) NOT NULL,
    cleanup_status      VARCHAR(16) NOT NULL DEFAULT 'Pending'
        CHECK (cleanup_status IN ('Pending','Leased')),
    not_before_at       DATETIME2 NOT NULL,
    attempt_count       INT NOT NULL DEFAULT 0 CHECK (attempt_count >= 0),
    lease_token         UNIQUEIDENTIFIER NULL,
    lease_expires_at    DATETIME2 NULL,
    last_error_code     VARCHAR(100) NULL,
    created_at          DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at          DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_OperatorDocumentCleanupOutbox_Lease CHECK (
        (cleanup_status = 'Pending' AND lease_token IS NULL AND lease_expires_at IS NULL) OR
        (cleanup_status = 'Leased' AND lease_token IS NOT NULL AND lease_expires_at IS NOT NULL))
);
GO
CREATE UNIQUE INDEX UX_OperatorDocumentCleanupOutbox_PublicId
    ON dbo.OperatorDocumentCleanupOutbox(public_id);
GO
CREATE INDEX IX_OperatorDocumentCleanupOutbox_Due
    ON dbo.OperatorDocumentCleanupOutbox(cleanup_status, not_before_at, lease_expires_at, cleanup_id);
GO
CREATE INDEX IX_OperatorDocuments_FileUrl ON dbo.OperatorDocuments(file_url);
GO

CREATE TABLE dbo.SystemConfigs (
    config_key      VARCHAR(100) PRIMARY KEY,
    config_value    NVARCHAR(500) NOT NULL,
    description     NVARCHAR(500) NULL,
    updated_by      BIGINT NULL REFERENCES dbo.Users(user_id),
    updated_at      DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO

-- v6: RE-ADDED (removed in v4, restored here) — UC-66 "Update Landing Page
-- Content" needs somewhere to write to; hard-coding content in the frontend
-- means every copy change requires a redeploy, which defeats the point of
-- having an Admin-facing "update landing page" function at all.
CREATE TABLE dbo.LandingPageContents (
    content_id      BIGINT IDENTITY(1,1) PRIMARY KEY,
    section_key     VARCHAR(100) NOT NULL UNIQUE,   -- which landing-page block this row fills, e.g. 'Hero', 'FeaturedTours', 'AboutUs'
    title           NVARCHAR(200) NULL,
    body            NVARCHAR(MAX) NULL,
    media_url       NVARCHAR(500) NULL,
    is_published    BIT NOT NULL DEFAULT 1,
    updated_by      BIGINT NULL REFERENCES dbo.Users(user_id),
    updated_at      DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO

-- UC-66 authoring uses atomic JSON snapshots. The legacy section table above remains for
-- backward compatibility only; the API writes this versioned source of truth.
CREATE TABLE cms.LandingContentVersions (
    content_version_id BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_LandingContentVersions PRIMARY KEY,
    version_number INT NOT NULL,
    is_published BIT NOT NULL,
    base_version_number INT NULL,
    content_json NVARCHAR(MAX) NOT NULL,
    published_by_user_id BIGINT NULL REFERENCES dbo.Users(user_id),
    published_at DATETIME2 NULL,
    updated_by_user_id BIGINT NULL REFERENCES dbo.Users(user_id),
    updated_at DATETIME2 NOT NULL CONSTRAINT DF_LandingContentVersions_UpdatedAt DEFAULT SYSUTCDATETIME(),
    row_version ROWVERSION NOT NULL,
    CONSTRAINT CK_LandingContentVersions_State CHECK (
        (is_published = 1 AND version_number > 0 AND base_version_number IS NULL) OR
        (is_published = 0 AND version_number = 0 AND base_version_number IS NOT NULL)),
    CONSTRAINT FK_LandingContentVersions_PublishedBy FOREIGN KEY (published_by_user_id) REFERENCES dbo.Users(user_id),
    CONSTRAINT FK_LandingContentVersions_UpdatedBy FOREIGN KEY (updated_by_user_id) REFERENCES dbo.Users(user_id)
);
GO
CREATE UNIQUE INDEX UX_LandingContentVersions_Version
    ON cms.LandingContentVersions(version_number);
CREATE UNIQUE INDEX UX_LandingContentVersions_SingleDraft
    ON cms.LandingContentVersions(is_published) WHERE is_published = 0;
CREATE INDEX IX_LandingContentVersions_Published ON cms.LandingContentVersions(is_published);
GO
INSERT INTO cms.LandingContentVersions (version_number, is_published, content_json, updated_at)
VALUES (1, 1, N'{"hero":{"headline":"Discover Vietnam","subHeadline":"","backgroundImage":null,"ctaLabel":"Explore tours","ctaTarget":"/tours"},"destinations":[],"featuredTourIds":[],"banner":{"image":null,"link":"","displayStart":"","displayEnd":""}}', SYSUTCDATETIME());
GO

CREATE TABLE dbo.Notifications (
    notification_id     BIGINT IDENTITY(1,1) PRIMARY KEY,
    user_id              BIGINT NOT NULL REFERENCES dbo.Users(user_id) ON DELETE CASCADE,
    channel              VARCHAR(10) NOT NULL
        CONSTRAINT CK_Notifications_Channel CHECK (channel IN ('Push','Email','SMS','InApp')),
    type                 VARCHAR(40) NOT NULL,
    title                NVARCHAR(200) NULL,
    body                 NVARCHAR(1000) NULL,
    related_entity_type  VARCHAR(40) NULL,
    related_entity_id    BIGINT NULL,
    status               VARCHAR(10) NOT NULL DEFAULT 'Pending'
        CHECK (status IN ('Pending','Sent','Failed','Read')),
    created_at           DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    sent_at              DATETIME2 NULL,
    delivery_attempt_count INT NOT NULL CONSTRAINT DF_Notifications_DeliveryAttemptCount DEFAULT 0,
    delivery_lease_token UNIQUEIDENTIFIER NULL,
    delivery_lease_expires_at DATETIME2 NULL,
    next_delivery_attempt_at DATETIME2 NULL,
    delivery_last_error_code VARCHAR(100) NULL,
    CONSTRAINT CK_Notifications_DeliveryAttemptCount CHECK (delivery_attempt_count >= 0)
);
GO
CREATE INDEX IX_Notifications_User_Status ON dbo.Notifications(user_id, status);
GO
CREATE INDEX IX_Notifications_Delivery_Due ON dbo.Notifications(
    status, channel, type, next_delivery_attempt_at, delivery_lease_expires_at, notification_id);
GO

CREATE TABLE dbo.AuditLogs (
    audit_log_id        BIGINT IDENTITY(1,1) PRIMARY KEY,
    actor_user_id        BIGINT NULL REFERENCES dbo.Users(user_id),
    action_type          VARCHAR(50) NOT NULL,
    affected_entity       VARCHAR(80) NOT NULL,
    affected_entity_id   BIGINT NULL,
    before_data           NVARCHAR(MAX) NULL,
    after_data            NVARCHAR(MAX) NULL,
    result                VARCHAR(20) NULL CONSTRAINT CK_AuditLogs_Result CHECK (result IN ('Success', 'Failure')),
    reason                NVARCHAR(1000) NULL,
    ip_address            VARCHAR(45) NULL,
    created_at            DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO
CREATE INDEX IX_AuditLogs_Entity ON dbo.AuditLogs(affected_entity, affected_entity_id);
CREATE INDEX IX_AuditLogs_Actor_Date ON dbo.AuditLogs(actor_user_id, created_at DESC);
GO

/* =====================================================================
   2. CATALOG — POI & ROUTING  (catalog)
   Covers UC-12, UC-52..UC-56
   ===================================================================== */

CREATE TABLE catalog.POICategories (
    category_id     INT IDENTITY(1,1) PRIMARY KEY,
    name            NVARCHAR(100) NOT NULL UNIQUE,
    description     NVARCHAR(300) NULL
);
GO

CREATE TABLE catalog.POIs (
    poi_id                      BIGINT IDENTITY(1,1) PRIMARY KEY,
    category_id                 INT NOT NULL REFERENCES catalog.POICategories(category_id),
    name                        NVARCHAR(200) NOT NULL,
    description                 NVARCHAR(2000) NULL,
    latitude                    DECIMAL(9,6) NOT NULL,
    longitude                   DECIMAL(9,6) NOT NULL,
    address                     NVARCHAR(400) NULL,
    city                        NVARCHAR(100) COLLATE Vietnamese_100_CI_AS NULL, -- TM-248: Explore filter area
    indoor_outdoor               VARCHAR(10) NOT NULL DEFAULT 'Outdoor'
        CHECK (indoor_outdoor IN ('Indoor','Outdoor','Mixed')),
    indoor_outdoor_reviewed_at_utc DATETIME2 NULL,
    -- TM-98 leaves these nullable cold-start scores unset on creation.
    -- A later approved aggregation flow may populate them from
    -- social.Reviews.scenic_rating / photo_rating (target_type = 'POI').
    scenic_score                 DECIMAL(3,1) NULL CHECK (scenic_score BETWEEN 0 AND 10),
    photo_rating                 DECIMAL(3,1) NULL CHECK (photo_rating BETWEEN 0 AND 10),
    avg_visit_duration_minutes  INT NOT NULL DEFAULT 60 CHECK (avg_visit_duration_minutes > 0),
    has_shelter                  BIT NOT NULL DEFAULT 0,
    estimated_visit_cost         DECIMAL(12,2) NULL,
    source_url                   NVARCHAR(500) NULL,
    google_maps_url              NVARCHAR(2048) NULL,
    google_place_id              VARCHAR(255) NULL,
    search_aliases               NVARCHAR(500) NULL,
    -- UC-51/52 batch C: Verified = published hours, Estimated = a TripMate planning window.
    opening_hours_status         VARCHAR(10) NOT NULL CONSTRAINT DF_POIs_OpeningHoursStatus DEFAULT 'Verified'
        CONSTRAINT CK_POIs_OpeningHoursStatus CHECK (opening_hours_status IN ('Verified','Estimated')),
    tripadvisor_location_id      BIGINT NULL
        CONSTRAINT CK_POIs_TripadvisorLocationId CHECK (tripadvisor_location_id > 0),
    -- POI detail enrichment: public contact details, edited apart from the master data.
    phone_number                 NVARCHAR(30) NULL,
    website_url                  NVARCHAR(500) NULL
        CONSTRAINT CK_POIs_WebsiteUrl
        CHECK (website_url IS NULL OR website_url LIKE N'http://%' OR website_url LIKE N'https://%'),
    -- POI visit tips: practical advice (best time, parking, tickets), edited apart from the master data.
    visit_tips                   NVARCHAR(1000) NULL,
    verified_at                  DATETIME2 NULL,
    status                       VARCHAR(10) NOT NULL DEFAULT 'Active' CHECK (status IN ('Active','Inactive')),
    created_by                   BIGINT NULL REFERENCES dbo.Users(user_id),
    created_at                   DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at                   DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_POIs_EstimatedVisitCost_NonNegative
        CHECK (estimated_visit_cost IS NULL OR estimated_visit_cost >= 0)
);
GO
CREATE INDEX IX_POIs_Category ON catalog.POIs(category_id);
CREATE INDEX IX_POIs_LatLng ON catalog.POIs(latitude, longitude);
CREATE INDEX IX_POIs_City_Status ON catalog.POIs(city, status);
CREATE UNIQUE INDEX UX_POIs_TripadvisorLocationId
    ON catalog.POIs(tripadvisor_location_id)
    WHERE tripadvisor_location_id IS NOT NULL;
GO

CREATE TABLE catalog.POIOpeningHours (
    poi_id          BIGINT NOT NULL REFERENCES catalog.POIs(poi_id) ON DELETE CASCADE,
    day_of_week     TINYINT NOT NULL CHECK (day_of_week BETWEEN 0 AND 6),
    open_time       TIME NULL,
    close_time      TIME NULL,
    is_closed       BIT NOT NULL DEFAULT 0,
    CONSTRAINT PK_POIOpeningHours PRIMARY KEY (poi_id, day_of_week)
);
GO

-- UC-52 batch D: at most one lunch break per weekday.
CREATE TABLE catalog.POIOpeningBreaks (
    poi_id       BIGINT  NOT NULL,
    day_of_week  TINYINT NOT NULL,
    break_start  TIME    NOT NULL,
    break_end    TIME    NOT NULL,
    CONSTRAINT PK_POIOpeningBreaks PRIMARY KEY (poi_id, day_of_week),
    CONSTRAINT FK_POIOpeningBreaks_POIs FOREIGN KEY (poi_id) REFERENCES catalog.POIs(poi_id) ON DELETE CASCADE,
    CONSTRAINT CK_POIOpeningBreaks_Day CHECK (day_of_week BETWEEN 0 AND 6),
    CONSTRAINT CK_POIOpeningBreaks_Range CHECK (break_start < break_end)
);
GO

-- UC-52 batch D: special days that replace the weekday hours of one date.
CREATE TABLE catalog.POIOpeningExceptions (
    poi_id          BIGINT        NOT NULL,
    exception_date  DATE          NOT NULL,
    is_closed       BIT           NOT NULL,
    open_time       TIME          NULL,
    close_time      TIME          NULL,
    note            NVARCHAR(200) NULL,
    updated_by_id   BIGINT        NOT NULL,
    updated_at_utc  DATETIME2     NOT NULL,
    CONSTRAINT PK_POIOpeningExceptions PRIMARY KEY (poi_id, exception_date),
    CONSTRAINT FK_POIOpeningExceptions_POIs FOREIGN KEY (poi_id) REFERENCES catalog.POIs(poi_id) ON DELETE CASCADE,
    CONSTRAINT FK_POIOpeningExceptions_Users FOREIGN KEY (updated_by_id) REFERENCES dbo.Users(user_id),
    CONSTRAINT CK_POIOpeningExceptions_Hours CHECK (
        (is_closed = 1 AND open_time IS NULL AND close_time IS NULL)
        OR (is_closed = 0 AND open_time IS NOT NULL AND close_time IS NOT NULL AND open_time < close_time))
);
GO

CREATE TABLE catalog.POIPhotos (
    photo_id     BIGINT IDENTITY(1,1) PRIMARY KEY,
    poi_id       BIGINT NOT NULL REFERENCES catalog.POIs(poi_id) ON DELETE CASCADE,
    url          NVARCHAR(500) NOT NULL,
    caption      NVARCHAR(200) NULL,
    sort_order   INT NOT NULL DEFAULT 0
);
GO
CREATE INDEX IX_POIPhotos_POI ON catalog.POIPhotos(poi_id);
GO

IF OBJECT_ID(N'catalog.PoiGuideRevisions', N'U') IS NULL
BEGIN
    CREATE TABLE catalog.PoiGuideRevisions (
        revision_id BIGINT IDENTITY(1,1) PRIMARY KEY,
        poi_id BIGINT NOT NULL REFERENCES catalog.POIs(poi_id),
        version_no INT NOT NULL CHECK (version_no > 0),
        schema_version INT NOT NULL CHECK (schema_version > 0),
        payload_json NVARCHAR(MAX) NOT NULL CHECK (ISJSON(payload_json) = 1),
        status VARCHAR(12) NOT NULL CHECK (status IN ('Draft','Published','Archived')),
        editor_id BIGINT NOT NULL REFERENCES dbo.Users(user_id),
        reviewer_id BIGINT NULL REFERENCES dbo.Users(user_id),
        created_at DATETIME2 NOT NULL,
        published_at DATETIME2 NULL,
        row_version ROWVERSION NOT NULL,
        CONSTRAINT CK_PoiGuideRevisions_Publication CHECK (
            (status IN ('Draft','Archived') AND published_at IS NULL AND reviewer_id IS NULL)
            OR (status IN ('Published','Archived') AND published_at IS NOT NULL
                AND published_at >= created_at AND reviewer_id IS NOT NULL)
        )
    );
    CREATE UNIQUE INDEX UX_PoiGuideRevisions_Version ON catalog.PoiGuideRevisions(poi_id, version_no);
    CREATE UNIQUE INDEX UX_PoiGuideRevisions_Draft ON catalog.PoiGuideRevisions(poi_id) WHERE status = 'Draft';
    CREATE UNIQUE INDEX UX_PoiGuideRevisions_Published ON catalog.PoiGuideRevisions(poi_id) WHERE status = 'Published';
END;

IF OBJECT_ID(N'catalog.PoiGuideEvidence', N'U') IS NULL
BEGIN
    CREATE TABLE catalog.PoiGuideEvidence (
        evidence_id BIGINT IDENTITY(1,1) PRIMARY KEY,
        revision_id BIGINT NOT NULL REFERENCES catalog.PoiGuideRevisions(revision_id),
        field_path NVARCHAR(200) NOT NULL,
        source_url NVARCHAR(2048) NOT NULL,
        publisher NVARCHAR(300) NOT NULL,
        checked_at DATETIME2 NOT NULL,
        valid_until DATETIME2 NOT NULL,
        decision VARCHAR(12) NOT NULL CHECK (decision IN ('Pending','Approved')),
        -- Historical photo identifier. Keep the attribution after a master photo is removed.
        photo_id BIGINT NULL CHECK (photo_id > 0),
        rights NVARCHAR(500) NULL,
        credit NVARCHAR(500) NULL,
        CONSTRAINT CK_PoiGuideEvidence_Validity CHECK (valid_until > checked_at)
    );
    CREATE INDEX IX_PoiGuideEvidence_Field ON catalog.PoiGuideEvidence(revision_id, field_path);
    CREATE INDEX IX_PoiGuideEvidence_Expiry ON catalog.PoiGuideEvidence(valid_until);
END;
GO

CREATE TABLE catalog.Tags (
    tag_id   INT IDENTITY(1,1) PRIMARY KEY,
    name     NVARCHAR(60) NOT NULL UNIQUE
);
GO

CREATE TABLE catalog.POITagMap (
    poi_id  BIGINT NOT NULL REFERENCES catalog.POIs(poi_id) ON DELETE CASCADE,
    tag_id  INT NOT NULL REFERENCES catalog.Tags(tag_id) ON DELETE CASCADE,
    CONSTRAINT PK_POITagMap PRIMARY KEY (poi_id, tag_id)
);
GO

-- NEW in v4 — lets a Traveler bookmark a POI
CREATE TABLE catalog.FavoritePOIs (
    user_id      BIGINT NOT NULL REFERENCES dbo.Users(user_id) ON DELETE CASCADE,
    poi_id       BIGINT NOT NULL REFERENCES catalog.POIs(poi_id) ON DELETE CASCADE,
    created_at   DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT PK_FavoritePOIs PRIMARY KEY (user_id, poi_id)
);
GO

CREATE TABLE catalog.RouteSegments (
    segment_id             BIGINT IDENTITY(1,1) PRIMARY KEY,
    from_poi_id            BIGINT NOT NULL REFERENCES catalog.POIs(poi_id),
    to_poi_id              BIGINT NOT NULL REFERENCES catalog.POIs(poi_id),
    transport_mode         VARCHAR(20) NOT NULL
        CHECK (transport_mode IN ('Walking','Motorbike','Car','PublicTransit')),
    distance_km             DECIMAL(6,2) NOT NULL CHECK (distance_km > 0),
    est_duration_minutes   INT NOT NULL CHECK (est_duration_minutes > 0),
    difficulty              VARCHAR(10) NULL CHECK (difficulty IN ('Easy','Moderate','Hard')),
    slope_percent            DECIMAL(4,1) NULL,
    safety_score             DECIMAL(3,1) NULL CHECK (safety_score BETWEEN 0 AND 10),
    scenic_score              DECIMAL(3,1) NULL CHECK (scenic_score BETWEEN 0 AND 10),
    created_at                DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_RouteSegments_NoSelfLoop CHECK (from_poi_id <> to_poi_id),
    CONSTRAINT UQ_RouteSegments UNIQUE (from_poi_id, to_poi_id, transport_mode)
);
GO
CREATE INDEX IX_RouteSegments_From ON catalog.RouteSegments(from_poi_id);
CREATE INDEX IX_RouteSegments_To ON catalog.RouteSegments(to_poi_id);
GO

/* =====================================================================
   3. COMMERCE — TOURS & SCHEDULES  (commerce)
   Covers UC-35..UC-37, UC-60, UC-61
   ===================================================================== */

-- TM-70: TripMate-managed search regions; POIs and itinerary stops remain independent.
CREATE TABLE catalog.Destinations (
    destination_id BIGINT IDENTITY(1,1) NOT NULL
        CONSTRAINT PK_Destinations PRIMARY KEY,
    name NVARCHAR(300) COLLATE Vietnamese_100_CI_AS NOT NULL
);
GO
CREATE UNIQUE INDEX UX_Destinations_Name ON catalog.Destinations(name);
GO

-- TM-70 V2: server-owned, English Tour taxonomy. Production seed values are
-- intentionally deferred to Product/BA approval.
CREATE TABLE catalog.TourCategories (
    category_id INT IDENTITY(1,1) NOT NULL
        CONSTRAINT PK_TourCategories PRIMARY KEY,
    code VARCHAR(50) COLLATE Latin1_General_100_CI_AS NOT NULL,
    name NVARCHAR(100) COLLATE Latin1_General_100_CI_AS NOT NULL,
    is_active BIT NOT NULL
        CONSTRAINT DF_TourCategories_IsActive DEFAULT 1,
    CONSTRAINT CK_TourCategories_CodeNotBlank
        CHECK (LEN(LTRIM(RTRIM(code))) > 0),
    CONSTRAINT CK_TourCategories_NameNotBlank
        CHECK (LEN(LTRIM(RTRIM(name))) > 0)
);
GO
CREATE UNIQUE INDEX UX_TourCategories_Code ON catalog.TourCategories(code);
CREATE INDEX IX_TourCategories_ActiveName
    ON catalog.TourCategories(is_active, name, category_id);
GO

CREATE TABLE commerce.Tours (
    tour_id             BIGINT IDENTITY(1,1) PRIMARY KEY,
    operator_user_id    BIGINT NOT NULL REFERENCES dbo.OperatorProfiles(user_id),
    version_root_tour_id BIGINT NULL CONSTRAINT FK_Tours_VersionRoot REFERENCES commerce.Tours(tour_id),
    version_no           INT NOT NULL DEFAULT 1 CHECK (version_no > 0),
    category_id           INT NULL,
    title                NVARCHAR(200) NOT NULL,
    description           NVARCHAR(MAX) NULL,
    destination            NVARCHAR(300) COLLATE Vietnamese_100_CI_AS NULL, -- legacy draft data only; TM-70 reads TourDestinations
    base_price            DECIMAL(12,2) NOT NULL CHECK (base_price >= 0),
    duration_days           INT NOT NULL DEFAULT 1 CHECK (duration_days > 0),
    transport_mode           VARCHAR(20) NULL
        CONSTRAINT CK_Tours_TransportMode
        CHECK (transport_mode IS NULL OR transport_mode IN ('Walking','Motorbike','Car','PublicTransit')),
    status                  VARCHAR(12) NOT NULL DEFAULT 'Draft'
        CHECK (status IN ('Draft','Pending','Approved','Rejected','Inactive')),
    rejection_reason         NVARCHAR(500) NULL,
    reviewed_by               BIGINT NULL REFERENCES dbo.Users(user_id),
    reviewed_at                DATETIME2 NULL,
    published_at                DATETIME2 NULL,
    submitted_at_utc             DATETIME2 NULL,
    submission_note              NVARCHAR(4000) NULL,
    created_at                  DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at                  DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT FK_Tours_TourCategories FOREIGN KEY (category_id)
        REFERENCES catalog.TourCategories(category_id),
    CONSTRAINT CK_Tours_BasePriceWholeVnd
        CHECK (base_price = FLOOR(base_price))
    -- v2: slot_capacity/slots_booked moved to commerce.TourSchedules —
    -- a Tour is now a reusable template that can run on multiple dates.
);
GO
CREATE INDEX IX_Tours_Operator ON commerce.Tours(operator_user_id);
CREATE UNIQUE INDEX UX_Tours_VersionLineage ON commerce.Tours(version_root_tour_id, version_no)
    WHERE version_root_tour_id IS NOT NULL;
CREATE INDEX IX_Tours_Status ON commerce.Tours(status);
CREATE INDEX IX_Tours_Category ON commerce.Tours(category_id);
GO

-- TM-206: Tour-owned Cloudinary image metadata. Raw image binaries are never
-- stored in SQL Server. Normal media removal is represented by lifecycle soft
-- deletion; the cascade applies only when the parent Tour is physically deleted.
CREATE TABLE commerce.TourMedia (
    tour_media_id BIGINT IDENTITY(1,1) NOT NULL
        CONSTRAINT PK_TourMedia PRIMARY KEY,
    tour_id BIGINT NOT NULL,
    cloudinary_public_id NVARCHAR(500) NOT NULL,
    delivery_url NVARCHAR(1000) NOT NULL,
    caption NVARCHAR(500) NULL,
    sort_order INT NOT NULL,
    is_primary BIT NOT NULL
        CONSTRAINT DF_TourMedia_IsPrimary DEFAULT 0,
    lifecycle_status VARCHAR(16) NOT NULL
        CONSTRAINT DF_TourMedia_LifecycleStatus DEFAULT 'Active',
    created_at DATETIME2 NOT NULL
        CONSTRAINT DF_TourMedia_CreatedAt DEFAULT SYSUTCDATETIME(),
    updated_at DATETIME2 NOT NULL
        CONSTRAINT DF_TourMedia_UpdatedAt DEFAULT SYSUTCDATETIME(),
    deleted_at DATETIME2 NULL,
    alt_text NVARCHAR(500) COLLATE Vietnamese_100_CI_AS NOT NULL,
    CONSTRAINT FK_TourMedia_Tours FOREIGN KEY (tour_id)
        REFERENCES commerce.Tours(tour_id) ON DELETE CASCADE,
    CONSTRAINT CK_TourMedia_SortOrderPositive CHECK (sort_order > 0),
    CONSTRAINT CK_TourMedia_Lifecycle CHECK (
        lifecycle_status IN ('Active','Deleted')),
    CONSTRAINT CK_TourMedia_DeletedAt CHECK (
        (lifecycle_status = 'Active' AND deleted_at IS NULL)
        OR (lifecycle_status = 'Deleted' AND deleted_at IS NOT NULL))
);
GO
CREATE UNIQUE INDEX UX_TourMedia_ActiveSortOrder
    ON commerce.TourMedia(tour_id, sort_order)
    WHERE lifecycle_status = 'Active';
CREATE UNIQUE INDEX UX_TourMedia_ActivePrimary
    ON commerce.TourMedia(tour_id)
    WHERE lifecycle_status = 'Active' AND is_primary = 1;
CREATE INDEX IX_TourMedia_TourLifecycleOrder
    ON commerce.TourMedia(
        tour_id, lifecycle_status, sort_order, tour_media_id);
CREATE UNIQUE INDEX UX_TourMedia_CloudinaryPublicId
    ON commerce.TourMedia(cloudinary_public_id);
GO

-- TM-207 upload idempotency state. File bytes, provider credentials,
-- signatures, and raw Cloudinary responses are never persisted here.
CREATE TABLE commerce.TourMediaUploadOperations (
    upload_operation_id BIGINT IDENTITY(1,1) NOT NULL
        CONSTRAINT PK_TourMediaUploadOperations PRIMARY KEY,
    actor_user_id BIGINT NOT NULL,
    tour_id BIGINT NOT NULL,
    idempotency_key UNIQUEIDENTIFIER NOT NULL,
    payload_fingerprint CHAR(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
    cloudinary_public_id NVARCHAR(500) NOT NULL,
    operation_status VARCHAR(16) NOT NULL
        CONSTRAINT DF_TourMediaUploadOperations_Status DEFAULT 'Pending',
    tour_media_id BIGINT NULL,
    provider_uploaded_at DATETIME2 NULL,
    completed_at DATETIME2 NULL,
    created_at DATETIME2 NOT NULL
        CONSTRAINT DF_TourMediaUploadOperations_CreatedAt DEFAULT SYSUTCDATETIME(),
    updated_at DATETIME2 NOT NULL
        CONSTRAINT DF_TourMediaUploadOperations_UpdatedAt DEFAULT SYSUTCDATETIME(),
    CONSTRAINT FK_TourMediaUploadOperations_Actor FOREIGN KEY (actor_user_id)
        REFERENCES dbo.Users(user_id),
    CONSTRAINT FK_TourMediaUploadOperations_Tour FOREIGN KEY (tour_id)
        REFERENCES commerce.Tours(tour_id) ON DELETE CASCADE,
    CONSTRAINT CK_TourMediaUploadOperations_Fingerprint CHECK (
        LEN(payload_fingerprint) = 64
        AND payload_fingerprint NOT LIKE '%[^0-9A-F]%'
            COLLATE Latin1_General_100_BIN2),
    CONSTRAINT CK_TourMediaUploadOperations_Status CHECK (
        operation_status IN ('Pending','Uploaded','Completed')),
    CONSTRAINT CK_TourMediaUploadOperations_State CHECK (
        (operation_status = 'Pending'
            AND provider_uploaded_at IS NULL
            AND tour_media_id IS NULL
            AND completed_at IS NULL)
        OR (operation_status = 'Uploaded'
            AND provider_uploaded_at IS NOT NULL
            AND tour_media_id IS NULL
            AND completed_at IS NULL)
        OR (operation_status = 'Completed'
            AND provider_uploaded_at IS NOT NULL
            AND tour_media_id IS NOT NULL
            AND completed_at IS NOT NULL))
);
GO
CREATE UNIQUE INDEX UX_TourMediaUploadOperations_ActorTourKey
    ON commerce.TourMediaUploadOperations(
        actor_user_id, tour_id, idempotency_key);
CREATE UNIQUE INDEX UX_TourMediaUploadOperations_PublicId
    ON commerce.TourMediaUploadOperations(cloudinary_public_id);
CREATE INDEX IX_TourMediaUploadOperations_TourStatus
    ON commerce.TourMediaUploadOperations(
        tour_id, operation_status, upload_operation_id);
GO

-- TM-207 delayed Cloudinary cleanup. The media FK uses SET NULL so provider
-- cleanup survives a physical parent-Tour cascade.
CREATE TABLE commerce.TourMediaCleanupOutbox (
    cleanup_outbox_id BIGINT IDENTITY(1,1) NOT NULL
        CONSTRAINT PK_TourMediaCleanupOutbox PRIMARY KEY,
    tour_media_id BIGINT NULL,
    cloudinary_public_id NVARCHAR(500) NOT NULL,
    cleanup_status VARCHAR(16) NOT NULL
        CONSTRAINT DF_TourMediaCleanupOutbox_Status DEFAULT 'Pending',
    not_before_at DATETIME2 NOT NULL,
    attempt_count INT NOT NULL
        CONSTRAINT DF_TourMediaCleanupOutbox_AttemptCount DEFAULT 0,
    max_attempts INT NOT NULL
        CONSTRAINT DF_TourMediaCleanupOutbox_MaxAttempts DEFAULT 8,
    lease_token UNIQUEIDENTIFIER NULL,
    lease_expires_at DATETIME2 NULL,
    last_error_code NVARCHAR(100) NULL,
    created_at DATETIME2 NOT NULL
        CONSTRAINT DF_TourMediaCleanupOutbox_CreatedAt DEFAULT SYSUTCDATETIME(),
    updated_at DATETIME2 NOT NULL
        CONSTRAINT DF_TourMediaCleanupOutbox_UpdatedAt DEFAULT SYSUTCDATETIME(),
    completed_at DATETIME2 NULL,
    CONSTRAINT FK_TourMediaCleanupOutbox_TourMedia FOREIGN KEY (tour_media_id)
        REFERENCES commerce.TourMedia(tour_media_id) ON DELETE SET NULL,
    CONSTRAINT CK_TourMediaCleanupOutbox_Status CHECK (
        cleanup_status IN ('Pending','InProgress','Completed','Exhausted')),
    CONSTRAINT CK_TourMediaCleanupOutbox_Attempts CHECK (
        max_attempts BETWEEN 1 AND 100
        AND attempt_count BETWEEN 0 AND max_attempts),
    CONSTRAINT CK_TourMediaCleanupOutbox_State CHECK (
        (cleanup_status = 'Pending'
            AND lease_token IS NULL
            AND lease_expires_at IS NULL
            AND completed_at IS NULL)
        OR (cleanup_status = 'InProgress'
            AND lease_token IS NOT NULL
            AND lease_expires_at IS NOT NULL
            AND completed_at IS NULL
            AND attempt_count BETWEEN 1 AND max_attempts)
        OR (cleanup_status = 'Completed'
            AND lease_token IS NULL
            AND lease_expires_at IS NULL
            AND completed_at IS NOT NULL)
        OR (cleanup_status = 'Exhausted'
            AND lease_token IS NULL
            AND lease_expires_at IS NULL
            AND completed_at IS NOT NULL
            AND attempt_count BETWEEN 1 AND max_attempts))
);
GO
CREATE UNIQUE INDEX UX_TourMediaCleanupOutbox_PublicId
    ON commerce.TourMediaCleanupOutbox(cloudinary_public_id);
CREATE UNIQUE INDEX UX_TourMediaCleanupOutbox_Media
    ON commerce.TourMediaCleanupOutbox(tour_media_id)
    WHERE tour_media_id IS NOT NULL;
CREATE INDEX IX_TourMediaCleanupOutbox_Due
    ON commerce.TourMediaCleanupOutbox(
        cleanup_status, not_before_at, lease_expires_at, cleanup_outbox_id);
GO

CREATE TABLE commerce.TourMarketPriceReferences (
    reference_id BIGINT IDENTITY(1,1) NOT NULL
        CONSTRAINT PK_TourMarketPriceReferences PRIMARY KEY,
    tour_id BIGINT NOT NULL
        CONSTRAINT FK_TourMarketPriceReferences_Tour FOREIGN KEY
        REFERENCES commerce.Tours(tour_id) ON DELETE CASCADE,
    source_name NVARCHAR(80) NOT NULL,
    external_tour_title NVARCHAR(250) NOT NULL,
    external_url NVARCHAR(1000) NOT NULL,
    price_vnd DECIMAL(12,2) NOT NULL,
    duration_days INT NOT NULL
        CONSTRAINT DF_TourMarketPriceReferences_DurationDays DEFAULT 1,
    inclusions_summary NVARCHAR(500) NULL,
    notes NVARCHAR(500) NULL,
    observed_at_utc DATETIME2 NOT NULL,
    is_active BIT NOT NULL
        CONSTRAINT DF_TourMarketPriceReferences_IsActive DEFAULT 1,
    created_by BIGINT NULL
        CONSTRAINT FK_TourMarketPriceReferences_CreatedBy FOREIGN KEY
        REFERENCES dbo.Users(user_id),
    updated_by BIGINT NULL
        CONSTRAINT FK_TourMarketPriceReferences_UpdatedBy FOREIGN KEY
        REFERENCES dbo.Users(user_id),
    created_at DATETIME2 NOT NULL
        CONSTRAINT DF_TourMarketPriceReferences_CreatedAt DEFAULT SYSUTCDATETIME(),
    updated_at DATETIME2 NOT NULL
        CONSTRAINT DF_TourMarketPriceReferences_UpdatedAt DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_TourMarketPriceReferences_PriceVnd CHECK (price_vnd > 0),
    CONSTRAINT CK_TourMarketPriceReferences_DurationDays CHECK (duration_days BETWEEN 1 AND 60),
    CONSTRAINT CK_TourMarketPriceReferences_SourceName CHECK (LEN(LTRIM(RTRIM(source_name))) > 0),
    CONSTRAINT CK_TourMarketPriceReferences_ExternalTourTitle CHECK (LEN(LTRIM(RTRIM(external_tour_title))) > 0),
    CONSTRAINT CK_TourMarketPriceReferences_ExternalUrl CHECK (
        external_url LIKE N'https://%' OR external_url LIKE N'http://%')
);
GO
CREATE INDEX IX_TourMarketPriceReferences_Tour_Active
    ON commerce.TourMarketPriceReferences(tour_id, is_active, price_vnd, reference_id);
GO

CREATE TABLE commerce.TourDestinations (
    tour_id BIGINT NOT NULL,
    destination_id BIGINT NOT NULL,
    sequence_no INT NOT NULL,
    CONSTRAINT PK_TourDestinations PRIMARY KEY (tour_id, destination_id),
    CONSTRAINT FK_TourDestinations_Tours FOREIGN KEY (tour_id)
        REFERENCES commerce.Tours(tour_id) ON DELETE CASCADE,
    CONSTRAINT FK_TourDestinations_Destinations FOREIGN KEY (destination_id)
        REFERENCES catalog.Destinations(destination_id),
    CONSTRAINT CK_TourDestinations_SequencePositive CHECK (sequence_no > 0)
);
GO
CREATE UNIQUE INDEX UX_TourDestinations_TourSequence
    ON commerce.TourDestinations(tour_id, sequence_no);
CREATE INDEX IX_TourDestinations_Destination
    ON commerce.TourDestinations(destination_id);
GO

CREATE TABLE commerce.TourItineraryItems (
    tour_item_id            BIGINT IDENTITY(1,1) PRIMARY KEY,
    tour_id                  BIGINT NOT NULL REFERENCES commerce.Tours(tour_id) ON DELETE CASCADE,
    day_no                    INT NOT NULL DEFAULT 1 CHECK (day_no > 0),
    sequence_no                INT NOT NULL CHECK (sequence_no > 0),
    poi_id                      BIGINT NOT NULL REFERENCES catalog.POIs(poi_id),
    planned_time                 TIME NULL,
    stay_duration_minutes       INT NOT NULL DEFAULT 60 CHECK (stay_duration_minutes > 0),
    notes                         NVARCHAR(500) NULL,
    is_required_for_weather       BIT NULL,   -- UC-70: Operator-classified weather-critical stop; NULL = not yet reviewed
    transport_mode_to_next        VARCHAR(20) NULL
        CONSTRAINT CK_TourItineraryItems_TransportModeToNext
        CHECK (transport_mode_to_next IS NULL OR transport_mode_to_next IN ('Walking','Motorbike','Car','PublicTransit')),
    CONSTRAINT UQ_TourItineraryItems UNIQUE (tour_id, day_no, sequence_no)
);
GO

-- NEW in v2 — one Tour template can run on many dates, each with its own capacity
CREATE TABLE commerce.TourSchedules (
    schedule_id          BIGINT IDENTITY(1,1) PRIMARY KEY,
    tour_id                BIGINT NOT NULL REFERENCES commerce.Tours(tour_id),
    start_datetime            DATETIME2 NOT NULL,
    end_datetime                DATETIME2 NOT NULL,
    meeting_point                 NVARCHAR(500) NULL,   -- NEW in v4: this dated departure's gathering point (can differ from the tour's own POI stops)
    total_capacity                 INT NOT NULL CHECK (total_capacity > 0),
    reserved_capacity                 INT NOT NULL DEFAULT 0 CHECK (reserved_capacity >= 0),
    status                               VARCHAR(20) NOT NULL DEFAULT 'Scheduled'
        CONSTRAINT CK_TourSchedules_Status CHECK (status IN ('Scheduled','Cancelled','Completed','EmergencyStopped')),
    created_at                              DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    meeting_latitude                        DECIMAL(9,6) NULL,   -- UC-70: verified meeting coordinates for weather monitoring
    meeting_longitude                       DECIMAL(9,6) NULL,
    CONSTRAINT CK_TourSchedules_CapacityWithinLimit CHECK (reserved_capacity <= total_capacity),
    CONSTRAINT CK_TourSchedules_DateOrder CHECK (end_datetime > start_datetime),
    CONSTRAINT CK_TourSchedules_WeatherMeetingCoordinates CHECK (
        (meeting_latitude IS NULL AND meeting_longitude IS NULL)
        OR (meeting_latitude IS NOT NULL AND meeting_longitude IS NOT NULL
            AND meeting_latitude BETWEEN -90 AND 90
            AND meeting_longitude BETWEEN -180 AND 180))
);
GO
CREATE INDEX IX_TourSchedules_Tour ON commerce.TourSchedules(tour_id, start_datetime);
GO

/* =====================================================================
   4. PLANNING — CSP SCHEDULING & ITINERARIES  (planning)
   Covers UC-10, UC-11
   ===================================================================== */

CREATE TABLE planning.Trips (
    trip_id            BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Trips PRIMARY KEY,
    traveler_user_id   BIGINT NOT NULL CONSTRAINT FK_Trips_Traveler REFERENCES dbo.Users(user_id),
    title              NVARCHAR(200) NULL,
    start_date         DATE NOT NULL,
    day_count          INT NOT NULL CONSTRAINT CK_Trips_DayCount CHECK (day_count BETWEEN 2 AND 4),
    time_zone_id       VARCHAR(100) NOT NULL CONSTRAINT DF_Trips_TimeZoneId DEFAULT 'Asia/Ho_Chi_Minh',
    lodging_poi_id     BIGINT NULL CONSTRAINT FK_Trips_LodgingPoi REFERENCES catalog.POIs(poi_id),
    budget             DECIMAL(12,2) NULL,
    mandatory_poi_ids_json NVARCHAR(500) NOT NULL CONSTRAINT DF_Trips_MandatoryPoiIds DEFAULT (N'[]'),
    idempotency_key    UNIQUEIDENTIFIER NOT NULL,
    request_hash       CHAR(64) NOT NULL,
    status             VARCHAR(12) NOT NULL
        CONSTRAINT CK_Trips_Status CHECK (status IN ('Processing','Completed','Failed')),
    generation_owner_id UNIQUEIDENTIFIER NULL,
    generation_lease_expires_at DATETIME2 NULL,
    generation_attempt INT NOT NULL CONSTRAINT DF_Trips_GenerationAttempt DEFAULT 0,
    failure_code       VARCHAR(100) NULL,
    failure_message    NVARCHAR(500) NULL,
    created_at         DATETIME2 NOT NULL CONSTRAINT DF_Trips_CreatedAt DEFAULT SYSUTCDATETIME(),
    completed_at       DATETIME2 NULL,
    CONSTRAINT UQ_Trips_Traveler_Key UNIQUE (traveler_user_id, idempotency_key),
    CONSTRAINT CK_Trips_GenerationReservation CHECK (
        (status = 'Processing' AND generation_owner_id IS NOT NULL
            AND generation_lease_expires_at IS NOT NULL AND generation_attempt > 0)
        OR (status <> 'Processing' AND generation_owner_id IS NULL
            AND generation_lease_expires_at IS NULL AND generation_attempt >= 0))
);
GO

CREATE TABLE planning.SchedulingRequests (
    request_id                 BIGINT IDENTITY(1,1) PRIMARY KEY,
    traveler_user_id            BIGINT NOT NULL REFERENCES dbo.Users(user_id),
    idempotency_key             UNIQUEIDENTIFIER NOT NULL,
    request_hash                CHAR(64) NOT NULL,
    start_at                    DATETIME2 NOT NULL,
    time_zone_id                VARCHAR(100) NOT NULL
        CONSTRAINT DF_SchedulingRequests_TimeZoneId DEFAULT 'Asia/Ho_Chi_Minh',
    start_latitude                DECIMAL(9,6) NOT NULL,
    start_longitude               DECIMAL(9,6) NOT NULL,
    start_location_name           NVARCHAR(200) NULL,
    destination_latitude          DECIMAL(9,6) NOT NULL,
    destination_longitude         DECIMAL(9,6) NOT NULL,
    end_poi_id                    BIGINT NULL,
    return_to_start               BIT NOT NULL
        CONSTRAINT DF_SchedulingRequests_ReturnToStart DEFAULT 1,
    available_minutes             INT NOT NULL CHECK (available_minutes > 0),
    transport_mode                VARCHAR(20) NOT NULL
        CONSTRAINT DF_SchedulingRequests_TransportMode DEFAULT 'Walking'
        CONSTRAINT CK_SchedulingRequests_TransportMode
        CHECK (transport_mode IN ('Walking','Motorbike','Car','PublicTransit')),
    search_radius_km               DECIMAL(6,2) NOT NULL,   -- NEW in v4: bounds "explore around this area" requests
    budget                         DECIMAL(12,2) NULL,
    mandatory_poi_ids_json          NVARCHAR(500) NOT NULL
        CONSTRAINT DF_SchedulingRequests_MandatoryPoiIds DEFAULT (N'[]'),
    preferences_snapshot_json        NVARCHAR(MAX) NULL,
    rest_preference                VARCHAR(10) NOT NULL
        CONSTRAINT DF_SchedulingRequests_RestPreference DEFAULT 'Auto'
        CONSTRAINT CK_SchedulingRequests_RestPreference
        CHECK (rest_preference IN ('Auto','None','Frequent')),
    allow_shorter_visits           BIT NOT NULL
        CONSTRAINT DF_SchedulingRequests_AllowShorterVisits DEFAULT 0,
    lunch_break                    BIT NOT NULL
        CONSTRAINT DF_SchedulingRequests_LunchBreak DEFAULT 0,
    fill_dismissed_poi_ids_json    NVARCHAR(MAX) NULL,
    fill_prompt_closed             BIT NOT NULL
        CONSTRAINT DF_SchedulingRequests_FillPromptClosed DEFAULT 0,
    status                            VARCHAR(12) NOT NULL DEFAULT 'Pending'
        CHECK (status IN ('Pending','Processing','Completed','Failed')),
    requested_at                       DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    completed_at                        DATETIME2 NULL,
    failure_code                       VARCHAR(100) NULL,
    failure_message                    NVARCHAR(500) NULL,
    trip_id                            BIGINT NULL,
    day_no                             INT NULL,
    CONSTRAINT FK_SchedulingRequests_EndPoi
        FOREIGN KEY (end_poi_id) REFERENCES catalog.POIs(poi_id),
    CONSTRAINT CK_SchedulingRequests_EndChoice CHECK (
        (return_to_start = 1 AND end_poi_id IS NULL)
        OR (return_to_start = 0 AND end_poi_id IS NOT NULL)),
    CONSTRAINT FK_SchedulingRequests_Trip
        FOREIGN KEY (trip_id) REFERENCES planning.Trips(trip_id),
    CONSTRAINT CK_SchedulingRequests_TripDay CHECK (
        (trip_id IS NULL AND day_no IS NULL)
        OR (trip_id IS NOT NULL AND day_no IS NOT NULL AND day_no BETWEEN 1 AND 4))
);
GO
CREATE INDEX IX_SchedulingRequests_Traveler ON planning.SchedulingRequests(traveler_user_id);
CREATE UNIQUE INDEX UX_SchedulingRequests_Traveler_Key
    ON planning.SchedulingRequests(traveler_user_id, idempotency_key);
CREATE UNIQUE INDEX UX_SchedulingRequests_Trip_Day
    ON planning.SchedulingRequests(trip_id, day_no) WHERE trip_id IS NOT NULL;
GO

CREATE TABLE planning.Itineraries (
    itinerary_id            BIGINT IDENTITY(1,1) PRIMARY KEY,
    traveler_user_id         BIGINT NOT NULL REFERENCES dbo.Users(user_id),
    source_type               VARCHAR(14) NOT NULL
        CHECK (source_type IN ('CSPGenerated','BookedTour','Manual')),
    scheduling_request_id      BIGINT NULL REFERENCES planning.SchedulingRequests(request_id),
    source_tour_id              BIGINT NULL REFERENCES commerce.Tours(tour_id),
    source_booking_id           BIGINT NULL,
    title                         NVARCHAR(200) NULL,
    status                         VARCHAR(10) NOT NULL DEFAULT 'Draft'
        CHECK (status IN ('Draft','Active','Completed','Cancelled')),
    valid_from                     DATETIME2 NULL,
    valid_to                        DATETIME2 NULL,
    version                          INT NOT NULL DEFAULT 1 CHECK (version > 0),
    share_token                       NVARCHAR(64) NULL,   -- NEW in v4: token used in the public "Shared Itinerary View" link
    is_public                           BIT NOT NULL DEFAULT 0,   -- NEW in v4: whether this itinerary is viewable via share_token
    initial_travel_duration_minutes     INT NULL
        CONSTRAINT CK_Itineraries_InitialTravelDuration CHECK (initial_travel_duration_minutes >= 0),
    initial_travel_distance_meters      INT NULL
        CONSTRAINT CK_Itineraries_InitialTravelDistance CHECK (initial_travel_distance_meters >= 0),
    return_travel_duration_minutes      INT NULL
        CONSTRAINT CK_Itineraries_ReturnTravelDuration CHECK (return_travel_duration_minutes >= 0),
    return_travel_distance_meters       INT NULL
        CONSTRAINT CK_Itineraries_ReturnTravelDistance CHECK (return_travel_distance_meters >= 0),
    created_at                        DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at                        DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_Itineraries_SourceConsistency CHECK (
        (source_type = 'CSPGenerated' AND scheduling_request_id IS NOT NULL) OR
        (source_type = 'BookedTour'   AND source_tour_id IS NOT NULL) OR
        (source_type = 'Manual')
    )
);
GO
CREATE INDEX IX_Itineraries_Traveler ON planning.Itineraries(traveler_user_id, status);
CREATE UNIQUE INDEX UX_Itineraries_ShareToken ON planning.Itineraries(share_token) WHERE share_token IS NOT NULL;
GO

CREATE TABLE planning.ItineraryVersionOperations (
    operation_id             BIGINT IDENTITY(1,1) PRIMARY KEY,
    traveler_user_id         BIGINT NOT NULL REFERENCES dbo.Users(user_id),
    source_itinerary_id      BIGINT NOT NULL REFERENCES planning.Itineraries(itinerary_id),
    operation_type           VARCHAR(20) NOT NULL
        CHECK (operation_type IN ('Regenerate','Adjust')),
    idempotency_key          UNIQUEIDENTIFIER NOT NULL,
    request_hash             VARCHAR(128) NOT NULL,
    result_itinerary_id      BIGINT NULL REFERENCES planning.Itineraries(itinerary_id),
    created_at               DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_ItineraryVersionOperations_TravelerKey
        UNIQUE (traveler_user_id, idempotency_key)
);
GO
CREATE INDEX IX_ItineraryVersionOperations_Source
    ON planning.ItineraryVersionOperations(source_itinerary_id);
GO

CREATE TABLE planning.ItineraryItems (
    item_id                       BIGINT IDENTITY(1,1) PRIMARY KEY,
    itinerary_id                   BIGINT NOT NULL REFERENCES planning.Itineraries(itinerary_id) ON DELETE CASCADE,
    sequence_no                     INT NOT NULL CHECK (sequence_no > 0),
    poi_id                            BIGINT NULL REFERENCES catalog.POIs(poi_id),
    planned_arrival                    DATETIME2 NULL,
    planned_departure                   DATETIME2 NULL,
    stay_duration_minutes                INT NOT NULL DEFAULT 60 CHECK (stay_duration_minutes > 0),
    item_kind                          VARCHAR(10) NOT NULL
        CONSTRAINT DF_ItineraryItems_ItemKind DEFAULT 'Visit'
        CHECK (item_kind IN ('Visit','Rest')),
    is_mandatory                          BIT NOT NULL DEFAULT 0,
    estimated_cost                          DECIMAL(12,2) NULL,   -- NEW in v4: per-stop cost, lets the CSP engine track budget as it builds the itinerary
    recommendation_reason                     NVARCHAR(500) NULL,   -- NEW in v4: explains why the CSP engine chose this stop
    transport_mode_to_next                 VARCHAR(20) NULL
        CHECK (transport_mode_to_next IN ('Walking','Motorbike','Car','PublicTransit')),
    travel_duration_to_next_minutes         INT NULL,
    travel_distance_to_next_meters          INT NULL
        CONSTRAINT CK_ItineraryItems_TravelDistance CHECK (travel_distance_to_next_meters >= 0),
    status                                   VARCHAR(10) NOT NULL DEFAULT 'Planned'
        CHECK (status IN ('Planned','Visited','Skipped')),
    is_stay_custom                           BIT NOT NULL
        CONSTRAINT DF_ItineraryItems_IsStayCustom DEFAULT 0,
    added_by_fill                            BIT NOT NULL
        CONSTRAINT DF_ItineraryItems_AddedByFill DEFAULT 0,
    CONSTRAINT UQ_ItineraryItems UNIQUE (itinerary_id, sequence_no),
    CONSTRAINT CK_ItineraryItems_KindPoi CHECK (
        (item_kind = 'Visit' AND poi_id IS NOT NULL)
        OR (item_kind = 'Rest' AND is_mandatory = 0))
);
GO
CREATE INDEX IX_ItineraryItems_POI ON planning.ItineraryItems(poi_id);
GO

/* =====================================================================
   5. TRIP — LIVE EXECUTION (FSM), INCIDENTS, REROUTING & OFFLINE SYNC (trip)
   Covers UC-13..UC-16, UC-58, UC-59, UC-70, UC-72
   ===================================================================== */

CREATE TABLE trip.TripSessions (
    session_id           BIGINT IDENTITY(1,1) PRIMARY KEY,
    itinerary_id           BIGINT NOT NULL REFERENCES planning.Itineraries(itinerary_id),
    traveler_user_id        BIGINT NOT NULL REFERENCES dbo.Users(user_id),
    fsm_state                 VARCHAR(12) NOT NULL DEFAULT 'Planning'
        CHECK (fsm_state IN ('Planning','Navigating','Exploring','Interrupted','Completed')),
    current_latitude           DECIMAL(9,6) NULL,
    current_longitude           DECIMAL(9,6) NULL,
    started_at                    DATETIME2 NULL,
    ended_at                       DATETIME2 NULL,
    last_synced_at                  DATETIME2 NULL
);
GO
CREATE INDEX IX_TripSessions_Traveler ON trip.TripSessions(traveler_user_id, fsm_state);
CREATE INDEX IX_TripSessions_Itinerary ON trip.TripSessions(itinerary_id);
GO

-- NEW in v2 — FSM transition audit trail; TripSessions.fsm_state only ever held the current value
CREATE TABLE trip.TripStateHistory (
    history_id       BIGINT IDENTITY(1,1) PRIMARY KEY,
    session_id          BIGINT NOT NULL REFERENCES trip.TripSessions(session_id) ON DELETE CASCADE,
    from_state             VARCHAR(12) NULL,
    to_state                  VARCHAR(12) NOT NULL,
    reason                       NVARCHAR(500) NULL,
    triggered_by                    VARCHAR(20) NULL
        CHECK (triggered_by IN ('System','Traveler','Administrator')),
    changed_at                          DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO
CREATE INDEX IX_TripStateHistory_Session ON trip.TripStateHistory(session_id, changed_at);
GO

CREATE TABLE trip.TripLocationLogs (
    log_id                  BIGINT IDENTITY(1,1) PRIMARY KEY,
    session_id                BIGINT NOT NULL REFERENCES trip.TripSessions(session_id) ON DELETE CASCADE,
    latitude                    DECIMAL(9,6) NOT NULL,
    longitude                    DECIMAL(9,6) NOT NULL,
    recorded_at                    DATETIME2 NOT NULL,
    synced_at                       DATETIME2 NULL,
    is_offline_captured               BIT NOT NULL DEFAULT 0
);
GO
CREATE INDEX IX_TripLocationLogs_Session ON trip.TripLocationLogs(session_id, recorded_at);
GO

-- Short-retention cache/audit table, NOT a permanent weather archive.
-- Needed even though data comes from an external API because
-- trip.Incidents.weather_event_id must point at a stable row (so the
-- reroute reason stays explainable later) and to avoid re-calling the
-- external API for the same area/time window. Pair with a periodic
-- purge job (e.g. delete rows older than 90 days with no Incidents
-- referencing them) instead of growing this table forever.
CREATE TABLE trip.WeatherEvents (
    weather_event_id       BIGINT IDENTITY(1,1) PRIMARY KEY,
    region_name               NVARCHAR(150) NULL,
    latitude                     DECIMAL(9,6) NULL,
    longitude                     DECIMAL(9,6) NULL,
    event_type                     VARCHAR(40) NOT NULL,
    severity                         VARCHAR(10) NOT NULL
        CHECK (severity IN ('Low','Moderate','Severe','Extreme')),
    description                       NVARCHAR(1000) NULL,
    valid_from                          DATETIME2 NOT NULL,
    valid_to                             DATETIME2 NULL,
    source                                 VARCHAR(50) NOT NULL DEFAULT 'WeatherAPI',
    ingested_at                             DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    provider                              VARCHAR(50) NULL,
    provider_event_id                     VARCHAR(150) NULL,
    original_authority                    NVARCHAR(200) NULL,
    official_vietnam_risk_level           INT NULL
        CONSTRAINT CK_WeatherEvents_RiskLevel CHECK (official_vietnam_risk_level IS NULL OR (official_vietnam_risk_level BETWEEN 1 AND 5)),
    verified_directive                    VARCHAR(50) NULL,
    is_withdrawn                          BIT NOT NULL CONSTRAINT DF_WeatherEvents_IsWithdrawn DEFAULT 0,
    updated_at                            DATETIME2 NULL
);
GO
CREATE INDEX IX_WeatherEvents_Window ON trip.WeatherEvents(valid_from, valid_to);
GO
CREATE UNIQUE NONCLUSTERED INDEX UX_WeatherEvents_ProviderEvent
ON trip.WeatherEvents(provider, provider_event_id)
WHERE provider IS NOT NULL AND provider_event_id IS NOT NULL;
GO

CREATE TABLE trip.WeatherAlertInboxItems (
    inbox_id BIGINT IDENTITY(1,1) NOT NULL
        CONSTRAINT PK_WeatherAlertInboxItems PRIMARY KEY,
    provider VARCHAR(50) NOT NULL,
    provider_notification_id VARCHAR(150) NULL,
    payload NVARCHAR(MAX) NOT NULL,
    status VARCHAR(30) NOT NULL
        CONSTRAINT DF_WeatherAlertInboxItems_Status DEFAULT 'Pending',
    attempt_count INT NOT NULL
        CONSTRAINT DF_WeatherAlertInboxItems_Attempts DEFAULT 0,
    max_attempts INT NOT NULL
        CONSTRAINT DF_WeatherAlertInboxItems_MaxAttempts DEFAULT 3,
    lease_expires_at DATETIME2 NULL,
    leased_by VARCHAR(100) NULL,
    last_error NVARCHAR(1000) NULL,
    received_at DATETIME2 NOT NULL,
    processed_at DATETIME2 NULL,
    CONSTRAINT CK_WeatherAlertInboxItems_Status CHECK (
        status IN ('Pending', 'Processing', 'Processed', 'Failed', 'Discarded')),
    CONSTRAINT CK_WeatherAlertInboxItems_Attempts CHECK (
        attempt_count >= 0 AND max_attempts > 0)
);
GO
CREATE UNIQUE NONCLUSTERED INDEX UX_WeatherAlertInboxItems_ProviderNotification
ON trip.WeatherAlertInboxItems (provider, provider_notification_id)
WHERE provider_notification_id IS NOT NULL;
GO
CREATE NONCLUSTERED INDEX IX_WeatherAlertInboxItems_StatusLease
ON trip.WeatherAlertInboxItems (status, lease_expires_at);
GO

CREATE TABLE trip.WeatherLocationMappings (
    location_mapping_id BIGINT IDENTITY(1,1) NOT NULL
        CONSTRAINT PK_WeatherLocationMappings PRIMARY KEY,
    trip_mate_location_key VARCHAR(100) NOT NULL,
    tomorrow_location_id VARCHAR(100) NOT NULL,
    latitude DECIMAL(9,6) NOT NULL,
    longitude DECIMAL(9,6) NOT NULL,
    name NVARCHAR(200) NULL,
    last_departure_end_at DATETIME2 NULL,
    is_active BIT NOT NULL
        CONSTRAINT DF_WeatherLocationMappings_IsActive DEFAULT 1,
    created_at DATETIME2 NOT NULL,
    updated_at DATETIME2 NOT NULL,
    CONSTRAINT CK_WeatherLocationMappings_Coordinates CHECK (
        latitude BETWEEN -90 AND 90 AND longitude BETWEEN -180 AND 180)
);
GO
CREATE UNIQUE NONCLUSTERED INDEX UX_WeatherLocationMappings_Key
ON trip.WeatherLocationMappings (trip_mate_location_key);
GO
CREATE UNIQUE NONCLUSTERED INDEX UX_WeatherLocationMappings_TomorrowId
ON trip.WeatherLocationMappings (tomorrow_location_id);
GO

CREATE TABLE trip.Incidents (
    incident_id       BIGINT IDENTITY(1,1) PRIMARY KEY,
    session_id           BIGINT NOT NULL REFERENCES trip.TripSessions(session_id) ON DELETE CASCADE,
    incident_type          VARCHAR(20) NOT NULL
        CHECK (incident_type IN ('SevereWeather','WeatherAdvisory','ScheduleDelay','RouteDeviation','POIClosure')),
    weather_event_id          BIGINT NULL REFERENCES trip.WeatherEvents(weather_event_id),
    description                 NVARCHAR(500) NULL,
    weather_basis               VARCHAR(30) NULL,
    weather_at_utc              DATETIME2 NULL,
    rain_intensity_mm_per_hour FLOAT NULL,
    detected_at                   DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    resolved_at                     DATETIME2 NULL
);
GO
CREATE INDEX IX_Incidents_Session ON trip.Incidents(session_id);
GO

CREATE TABLE trip.ReroutingEvents (
    rerouting_id                  BIGINT IDENTITY(1,1) PRIMARY KEY,
    incident_id                     BIGINT NOT NULL REFERENCES trip.Incidents(incident_id) ON DELETE CASCADE,
    session_id                        BIGINT NOT NULL REFERENCES trip.TripSessions(session_id),
    proposed_itinerary_snapshot          NVARCHAR(MAX) NOT NULL,
    status                                  VARCHAR(10) NOT NULL DEFAULT 'Proposed'
        CHECK (status IN ('Proposed','Accepted','Rejected','Expired')),
    proposed_at                              DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    decided_at                                 DATETIME2 NULL
);
GO
CREATE INDEX IX_ReroutingEvents_Session ON trip.ReroutingEvents(session_id);
GO

-- Generic offline sync inbox — UPLOAD direction only (device -> server).
-- Covers UC-72: GPS trail + trip-state changes + check-in attempts collected
-- while the phone had no connectivity. Items are staged here, then reconciled
-- into TripLocationLogs / TripStateHistory / CheckInLogs by data_type once the
-- backend processes the batch.
--
-- This is NOT where "offline map/itinerary" data lives (UC-16, DOWNLOAD
-- direction). Downloading POIs/itinerary for offline use on the phone is a
-- pure mobile-client concern (e.g. a local SQLite/Drift cache in the Flutter
-- app) — the backend already holds that data in catalog.POIs /
-- planning.Itineraries, so no backend table is needed for the download side.
CREATE TABLE trip.OfflineSyncBatches (
    batch_id           BIGINT IDENTITY(1,1) PRIMARY KEY,
    user_id               BIGINT NOT NULL REFERENCES dbo.Users(user_id),
    device_id                NVARCHAR(150) NOT NULL,
    batch_uuid                  NVARCHAR(100) NOT NULL UNIQUE,
    total_items                    INT NOT NULL DEFAULT 0,
    success_items                     INT NOT NULL DEFAULT 0,
    failed_items                         INT NOT NULL DEFAULT 0,
    status                                   VARCHAR(10) NOT NULL DEFAULT 'Pending'
        CHECK (status IN ('Pending','Processing','Completed','Failed')),
    created_at                                  DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    synced_at                                      DATETIME2 NULL
);
GO
CREATE INDEX IX_OfflineSyncBatches_User ON trip.OfflineSyncBatches(user_id, status);
GO

CREATE TABLE trip.OfflineSyncItems (
    item_id                BIGINT IDENTITY(1,1) PRIMARY KEY,
    batch_id                  BIGINT NOT NULL REFERENCES trip.OfflineSyncBatches(batch_id) ON DELETE CASCADE,
    data_type                    VARCHAR(20) NOT NULL
        CHECK (data_type IN ('GpsLog','TripStateChange','CheckIn','Other')),
    client_record_id                NVARCHAR(100) NULL,
    payload                            NVARCHAR(MAX) NOT NULL,
    client_timestamp                      DATETIME2 NULL,
    sync_status                              VARCHAR(10) NOT NULL DEFAULT 'Pending'
        CHECK (sync_status IN ('Pending','Applied','Failed')),
    error_message                                NVARCHAR(1000) NULL,
    synced_at                                       DATETIME2 NULL
);
GO
CREATE INDEX IX_OfflineSyncItems_Batch ON trip.OfflineSyncItems(batch_id, sync_status);
GO

/* =====================================================================
   6. COMMERCE — TOUR MATCHING, VOUCHERS & BOOKINGS  (commerce)
   Covers UC-24..UC-29, UC-38..UC-43
   ===================================================================== */

-- NEW in v2 — UC-25 Tour Matching Algorithm was previously unmodeled
CREATE TABLE commerce.TourSearchRequests (
    search_request_id    BIGINT IDENTITY(1,1) PRIMARY KEY,
    traveler_user_id        BIGINT NOT NULL REFERENCES dbo.Users(user_id),
    destination_text           NVARCHAR(300) NULL,
    start_date                     DATE NULL,
    end_date                          DATE NULL,
    min_budget                            DECIMAL(12,2) NULL,
    max_budget                               DECIMAL(12,2) NULL,
    interest_tags_json                          NVARCHAR(1000) NULL,
    requested_at                                   DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO

CREATE TABLE commerce.TourRecommendationLogs (
    recommendation_id      BIGINT IDENTITY(1,1) PRIMARY KEY,
    search_request_id         BIGINT NOT NULL REFERENCES commerce.TourSearchRequests(search_request_id) ON DELETE CASCADE,
    tour_id                      BIGINT NOT NULL REFERENCES commerce.Tours(tour_id),
    similarity_score                DECIMAL(5,2) NOT NULL CHECK (similarity_score BETWEEN 0 AND 100),
    is_recommended                     BIT NOT NULL,   -- true when similarity_score > the configured 80% threshold
    recommended_at                        DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    matching_reasons             NVARCHAR(MAX) NULL   -- JSON array of strings, e.g. ["Destination","Budget"]
);
GO
CREATE INDEX IX_TourRecommendationLogs_Search ON commerce.TourRecommendationLogs(search_request_id);
GO

CREATE TABLE commerce.Vouchers (
    voucher_id                BIGINT IDENTITY(1,1) PRIMARY KEY,
    owner_operator_user_id      BIGINT NULL REFERENCES dbo.OperatorProfiles(user_id),
    code                          VARCHAR(30) NOT NULL UNIQUE,
    name                          NVARCHAR(120) NOT NULL,
    discount_type                   VARCHAR(10) NOT NULL CHECK (discount_type IN ('Percentage','Flat')),
    discount_value                    DECIMAL(12,2) NOT NULL CHECK (discount_value > 0),
    max_discount_amount                 DECIMAL(12,2) NULL,   -- NEW in v2: caps a Percentage discount's absolute value
    min_order_amount                      DECIMAL(12,2) NOT NULL DEFAULT 0,
    usage_limit                             INT NULL,
    usage_limit_per_user                      INT NULL,   -- NEW in v2: per-traveler cap, independent of the global usage_limit
    used_count                                  INT NOT NULL DEFAULT 0,
    valid_from                                    DATETIME2 NOT NULL,
    valid_to                                        DATETIME2 NOT NULL,
    status                                            VARCHAR(10) NOT NULL DEFAULT 'Active'
        CHECK (status IN ('Active','Expired','Disabled')),
    created_at                                          DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at                                          DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_Vouchers_ValidWindow CHECK (valid_to > valid_from),
    CONSTRAINT CK_Vouchers_UsageWithinLimit CHECK (usage_limit IS NULL OR used_count <= usage_limit)
);
GO

CREATE TABLE commerce.VoucherApplicableTours (
    voucher_id   BIGINT NOT NULL REFERENCES commerce.Vouchers(voucher_id) ON DELETE CASCADE,
    tour_id       BIGINT NOT NULL REFERENCES commerce.Tours(tour_id) ON DELETE CASCADE,
    CONSTRAINT PK_VoucherApplicableTours PRIMARY KEY (voucher_id, tour_id)
);
GO

-- v2: booking now points at a specific TourSchedule (a dated departure) instead of
-- the Tour template directly; qr_code_token/checked_in_at/checked_in_by moved out
-- to commerce.Tickets + commerce.TicketQrCodes since check-in is now per-person.
CREATE TABLE commerce.Bookings (
    booking_id               BIGINT IDENTITY(1,1) PRIMARY KEY,
    booking_code                VARCHAR(30) NOT NULL UNIQUE,   -- human-readable reference shown to the traveler
    traveler_user_id              BIGINT NOT NULL REFERENCES dbo.Users(user_id),
    tour_schedule_id                BIGINT NULL REFERENCES commerce.TourSchedules(schedule_id),
    itinerary_id                       BIGINT NULL REFERENCES planning.Itineraries(itinerary_id),
    voucher_id                            BIGINT NULL REFERENCES commerce.Vouchers(voucher_id),
    quantity                                 INT NOT NULL DEFAULT 1 CHECK (quantity > 0),
    unit_price                                 DECIMAL(12,2) NOT NULL CHECK (unit_price >= 0),
    discount_amount                               DECIMAL(12,2) NOT NULL DEFAULT 0 CHECK (discount_amount >= 0),
    total_amount                                    DECIMAL(12,2) NOT NULL CHECK (total_amount >= 0),
    status                                             VARCHAR(14) NOT NULL DEFAULT 'PendingPayment'
        CONSTRAINT CK_Bookings_Status CHECK (status IN ('PendingPayment','DepositPaid','Confirmed','Cancelled','Completed','Expired','Interrupted')),
    payment_status                                        VARCHAR(16) NOT NULL DEFAULT 'Unpaid'
        CHECK (payment_status IN ('Unpaid','Paid','Refunded','PartiallyRefunded')),
    booked_at                                                DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    payment_expires_at                                          DATETIME2 NULL,
    cancelled_at                                                   DATETIME2 NULL,
    cancel_reason                                                     NVARCHAR(300) NULL,
    emergency_notice_acknowledged_at                                  DATETIME2 NULL,
    cancellation_policy_snapshot                                      NVARCHAR(500) NOT NULL
        CONSTRAINT DF_Bookings_CancellationPolicySnapshot DEFAULT
        (N'{"atLeastSevenDaysPercent":100,"threeToSevenDaysPercent":70,"oneToThreeDaysPercent":30}')
);
GO
CREATE INDEX IX_Bookings_Traveler ON commerce.Bookings(traveler_user_id, status);
CREATE INDEX IX_Bookings_TourSchedule ON commerce.Bookings(tour_schedule_id, status);
CREATE INDEX IX_Bookings_ExpiryScan ON commerce.Bookings(status, payment_expires_at)
    WHERE status = 'PendingPayment';
GO

ALTER TABLE planning.Itineraries ADD CONSTRAINT FK_Itineraries_SourceBooking
    FOREIGN KEY (source_booking_id) REFERENCES commerce.Bookings(booking_id);
GO
CREATE UNIQUE INDEX IX_Itineraries_SourceBookingId ON planning.Itineraries(source_booking_id)
    WHERE source_booking_id IS NOT NULL;
GO

CREATE TABLE commerce.BookingCancellationOperations (
    operation_id       BIGINT IDENTITY(1,1) NOT NULL
        CONSTRAINT PK_BookingCancellationOperations PRIMARY KEY,
    booking_id           BIGINT NOT NULL,
    actor_user_id          BIGINT NOT NULL,
    actor                    VARCHAR(12) NOT NULL,
    idempotency_key           UNIQUEIDENTIFIER NOT NULL,
    request_hash                 CHAR(64) NOT NULL,
    refund_amount                 DECIMAL(12,2) NOT NULL,
    cancelled_at                    DATETIME2 NOT NULL,
    CONSTRAINT UX_BookingCancellationOperations_ActorKey UNIQUE (actor_user_id, idempotency_key),
    CONSTRAINT FK_BookingCancellationOperations_Booking FOREIGN KEY (booking_id)
        REFERENCES commerce.Bookings(booking_id),
    CONSTRAINT FK_BookingCancellationOperations_ActorUser FOREIGN KEY (actor_user_id)
        REFERENCES dbo.Users(user_id),
    CONSTRAINT CK_BookingCancellationOperations_Actor
        CHECK (actor IN ('Traveler','TourOperator')),
    CONSTRAINT CK_BookingCancellationOperations_RefundAmount
        CHECK (refund_amount >= 0)
);
GO
CREATE INDEX IX_BookingCancellationOperations_Booking
    ON commerce.BookingCancellationOperations(booking_id);
GO

-- UC-70: one committed emergency cancellation/emergency-stop decision per departure.
-- Mirrors database/migrations/20261028_uc70_emergency_cancellation.sql.
CREATE TABLE commerce.EmergencyTourCancellationOperations (
    operation_id BIGINT IDENTITY(1,1) NOT NULL
        CONSTRAINT PK_EmergencyTourCancellationOperations PRIMARY KEY,
    tour_schedule_id BIGINT NOT NULL,
    actor_user_id BIGINT NOT NULL,
    command_id UNIQUEIDENTIFIER NOT NULL,
    request_hash CHAR(64) NOT NULL,
    action VARCHAR(24) NOT NULL,
    reason_category VARCHAR(40) NOT NULL,
    reason_details NVARCHAR(1000) NOT NULL,
    immediate_instructions NVARCHAR(1000) NULL,
    emergency_contact NVARCHAR(100) NULL,
    evidence_reference NVARCHAR(500) NULL,
    evidence_url NVARCHAR(1000) NULL,
    authority_reference NVARCHAR(200) NULL,
    evidence_provenance VARCHAR(20) NOT NULL
        CONSTRAINT DF_EmergencyTourCancellationOperations_Provenance DEFAULT 'OperatorProvided',
    evidence_added_later BIT NOT NULL
        CONSTRAINT DF_EmergencyTourCancellationOperations_AddedLater DEFAULT 0,
    affected_booking_count INT NOT NULL,
    committed_at DATETIME2 NOT NULL,
    CONSTRAINT FK_EmergencyTourCancellationOperations_Schedule
        FOREIGN KEY (tour_schedule_id) REFERENCES commerce.TourSchedules(schedule_id),
    CONSTRAINT FK_EmergencyTourCancellationOperations_Actor
        FOREIGN KEY (actor_user_id) REFERENCES dbo.Users(user_id),
    CONSTRAINT CK_EmergencyTourCancellationOperations_Counts CHECK (
        affected_booking_count >= 0),
    CONSTRAINT UX_EmergencyTourCancellationOperations_Schedule UNIQUE (tour_schedule_id),
    CONSTRAINT UX_EmergencyTourCancellationOperations_ActorCommand UNIQUE (actor_user_id, command_id)
);
GO

CREATE TABLE trip.WeatherSafetyReviews (
    review_id BIGINT IDENTITY(1,1) NOT NULL
        CONSTRAINT PK_WeatherSafetyReviews PRIMARY KEY,
    tour_schedule_id BIGINT NOT NULL
        CONSTRAINT FK_WeatherSafetyReviews_TourSchedule
        REFERENCES commerce.TourSchedules(schedule_id),
    provider VARCHAR(50) NOT NULL,
    provider_event_id VARCHAR(150) NOT NULL,
    status VARCHAR(30) NOT NULL
        CONSTRAINT DF_WeatherSafetyReviews_Status DEFAULT 'PendingAcknowledgement',
    urgent_notice_sent_at DATETIME2 NOT NULL,
    acknowledgement_deadline DATETIME2 NOT NULL,
    acknowledged_at DATETIME2 NULL,
    acknowledged_by_operator_id BIGINT NULL
        CONSTRAINT FK_WeatherSafetyReviews_Operator
        REFERENCES dbo.Users(user_id),
    escalated_at DATETIME2 NULL,
    escalation_contact NVARCHAR(200) NULL,
    immediate_instructions NVARCHAR(1000) NULL,
    created_at DATETIME2 NOT NULL,
    CONSTRAINT CK_WeatherSafetyReviews_Status CHECK (
        status IN ('PendingAcknowledgement', 'Acknowledged', 'Escalated', 'Closed'))
);
GO
CREATE UNIQUE NONCLUSTERED INDEX UX_WeatherSafetyReviews_ScheduleEvent
ON trip.WeatherSafetyReviews (tour_schedule_id, provider, provider_event_id);
GO
-- The escalation sweep: status = 'PendingAcknowledgement' AND acknowledgement_deadline <= now.
CREATE NONCLUSTERED INDEX IX_WeatherSafetyReviews_StatusDeadline
ON trip.WeatherSafetyReviews (status, acknowledgement_deadline);
GO

-- NEW in v2 — named ticket-holders per booking, required to issue individual Tickets
-- v4: added identity-verification fields for premium/international tours.
-- id_document_number holds PII — per Business Rule BR-33 (SRS §5.1), must be
-- encrypted in transit and at rest (encrypt at the application layer; do not
-- rely on column-level plaintext storage).
CREATE TABLE commerce.BookingParticipants (
    participant_id     BIGINT IDENTITY(1,1) PRIMARY KEY,
    booking_id            BIGINT NOT NULL REFERENCES commerce.Bookings(booking_id) ON DELETE CASCADE,
    full_name               NVARCHAR(150) NOT NULL,
    phone_number               NVARCHAR(20) NULL,
    email                          NVARCHAR(256) NULL,
    participant_type                  VARCHAR(10) NULL CHECK (participant_type IN ('Adult','Child','Infant')),
    id_document_type                     VARCHAR(20) NULL CHECK (id_document_type IN ('CCCD','Passport','Other')),
    id_document_number                      NVARCHAR(512) NULL,  -- encrypted PII — see note above
    nationality                                CHAR(3) NULL   -- ISO 3166-1 alpha-3 country code
);
GO
CREATE INDEX IX_BookingParticipants_Booking ON commerce.BookingParticipants(booking_id);
GO

-- NEW in v2 — one ticket per seat/person (fixes: v1's single qr_code_token per
-- Booking couldn't check quantity > 1 in independently, breaking UC-43 for group bookings)
CREATE TABLE commerce.Tickets (
    ticket_id           BIGINT IDENTITY(1,1) PRIMARY KEY,
    booking_id             BIGINT NOT NULL REFERENCES commerce.Bookings(booking_id) ON DELETE CASCADE,
    participant_id            BIGINT NULL REFERENCES commerce.BookingParticipants(participant_id),
    ticket_code                  VARCHAR(30) NOT NULL UNIQUE,
    status                          VARCHAR(10) NOT NULL DEFAULT 'Valid'
        CHECK (status IN ('Valid','Used','Cancelled','Expired')),
    issued_at                          DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    expires_at                            DATETIME2 NULL,
    checked_in_at                            DATETIME2 NULL
);
GO
CREATE INDEX IX_Tickets_Booking ON commerce.Tickets(booking_id);
GO

-- NEW in v2 — the actual QR payload/signature, split out from Tickets so a QR can be
-- rotated (revoked + re-issued) without touching ticket status. Maps directly to the
-- SRS Non-Screen Function "Dynamic QR Code Generation & Cryptographic Signer".
CREATE TABLE commerce.TicketQrCodes (
    qr_code_id         BIGINT IDENTITY(1,1) PRIMARY KEY,
    ticket_id             BIGINT NOT NULL REFERENCES commerce.Tickets(ticket_id) ON DELETE CASCADE,
    qr_token                NVARCHAR(500) NOT NULL UNIQUE,   -- encrypted payload encoded into the QR image
    signature                  NVARCHAR(500) NOT NULL,          -- cryptographic signature, prevents ticket forgery
    status                        VARCHAR(10) NOT NULL DEFAULT 'Active'
        CHECK (status IN ('Active','Consumed','Revoked','Expired')),
    issued_at                       DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    expires_at                        DATETIME2 NULL,
    consumed_at                          DATETIME2 NULL
);
GO
CREATE UNIQUE INDEX UX_TicketQrCodes_OneActivePerTicket
    ON commerce.TicketQrCodes(ticket_id) WHERE status = 'Active';
GO

-- NEW in v2 — append-only scan audit trail (supports UC-43's "invalid/previously used
-- tickets are handled according to check-in rules" — failed scans are recorded too)
CREATE TABLE commerce.CheckInLogs (
    checkin_log_id       BIGINT IDENTITY(1,1) PRIMARY KEY,
    ticket_id               BIGINT NOT NULL REFERENCES commerce.Tickets(ticket_id),
    qr_code_id                 BIGINT NULL REFERENCES commerce.TicketQrCodes(qr_code_id),
    checked_in_by                 BIGINT NULL REFERENCES dbo.Users(user_id),   -- operator who scanned
    scan_result                      VARCHAR(12) NOT NULL
        CHECK (scan_result IN ('Success','AlreadyUsed','Invalid','Expired')),
    latitude                            DECIMAL(9,6) NULL,
    longitude                             DECIMAL(9,6) NULL,
    checked_in_at                           DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO
CREATE INDEX IX_CheckInLogs_Ticket ON commerce.CheckInLogs(ticket_id, checked_in_at);
GO

CREATE TABLE commerce.VoucherRedemptions (
    redemption_id     BIGINT IDENTITY(1,1) PRIMARY KEY,
    voucher_id           BIGINT NOT NULL REFERENCES commerce.Vouchers(voucher_id),
    booking_id             BIGINT NOT NULL UNIQUE REFERENCES commerce.Bookings(booking_id),
    discount_amount           DECIMAL(12,2) NOT NULL,
    redeemed_at                 DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO

/* =====================================================================
   7. PAYMENT — TRANSACTIONS, REFUNDS, PAYOUTS  (payment)
   Covers UC-28, UC-42, UC-46, UC-62..UC-65, UC-71
   Unchanged from v1.
   ===================================================================== */

CREATE TABLE payment.PaymentTransactions (
    transaction_id               BIGINT IDENTITY(1,1) PRIMARY KEY,
    booking_id                   BIGINT NOT NULL REFERENCES commerce.Bookings(booking_id),
    refund_id                    BIGINT NULL,
    gateway                      VARCHAR(20) NOT NULL CHECK (gateway IN ('VNPAY','MoMo','PayOS','Stripe','Mock')),
    gateway_transaction_ref      NVARCHAR(150) NULL,
    amount                       DECIMAL(12,2) NOT NULL CHECK (amount > 0),
    currency                     CHAR(3) NOT NULL DEFAULT 'VND',
    transaction_type             VARCHAR(10) NOT NULL CHECK (transaction_type IN ('Payment','Refund')),
    status                       VARCHAR(10) NOT NULL DEFAULT 'Pending'
        CHECK (status IN ('Pending','Success','Cancelled','Expired','Failed')),
    order_code                   BIGINT NOT NULL DEFAULT (0),
    payment_link_id              NVARCHAR(100) NULL,
    checkout_url                 NVARCHAR(1000) NULL,
    qr_code                      NVARCHAR(MAX) NULL,
    expires_at                   DATETIME2 NULL,
    updated_at                   DATETIME2 NULL,
    raw_response                 NVARCHAR(MAX) NULL,
    created_at                   DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO
CREATE INDEX IX_PaymentTransactions_Booking ON payment.PaymentTransactions(booking_id);
GO
CREATE UNIQUE INDEX UX_PaymentTransactions_OrderCode ON payment.PaymentTransactions(order_code) WHERE order_code > 0;
GO
CREATE UNIQUE INDEX UX_PaymentTransactions_Booking_Pending ON payment.PaymentTransactions(booking_id) WHERE status = 'Pending';
GO

CREATE TABLE payment.Refunds (
    refund_id            BIGINT IDENTITY(1,1) PRIMARY KEY,
    booking_id              BIGINT NOT NULL REFERENCES commerce.Bookings(booking_id),
    transaction_id             BIGINT NULL REFERENCES payment.PaymentTransactions(transaction_id),
    cancellation_operation_id    BIGINT NULL,
    reason                        NVARCHAR(500) NULL,
    amount                          DECIMAL(12,2) NOT NULL CHECK (amount > 0),
    initiated_by                      VARCHAR(14) NOT NULL
        CHECK (initiated_by IN ('System','TourOperator','Administrator')),
    status                              VARCHAR(20) NOT NULL DEFAULT 'Pending'
        CHECK (status IN ('Pending','Processing','RetryPending','ManualReview','Processed','Failed','Rejected')),
    requested_at                          DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    processed_at                            DATETIME2 NULL,
    gateway_reference                      NVARCHAR(150) NULL,
    attempt_count                          INT NOT NULL CONSTRAINT DF_Refunds_AttemptCount DEFAULT (0)
        CHECK (attempt_count >= 0),
    last_attempt_at                        DATETIME2 NULL,
    next_attempt_at                        DATETIME2 NULL,
    last_error_code                        NVARCHAR(100) NULL,
    last_error_message                     NVARCHAR(1000) NULL,
    CONSTRAINT FK_Refunds_CancellationOperation FOREIGN KEY (cancellation_operation_id)
        REFERENCES commerce.BookingCancellationOperations(operation_id)
);
GO
CREATE INDEX IX_Refunds_Booking ON payment.Refunds(booking_id);
CREATE INDEX IX_Refunds_Due ON payment.Refunds(status, next_attempt_at);
CREATE UNIQUE INDEX UX_Refunds_CancellationOperation ON payment.Refunds(cancellation_operation_id)
    WHERE cancellation_operation_id IS NOT NULL;
GO
ALTER TABLE payment.PaymentTransactions ADD CONSTRAINT FK_PaymentTransactions_Refund
    FOREIGN KEY (refund_id) REFERENCES payment.Refunds(refund_id);
GO

CREATE TABLE payment.RefundManualCompletionOperations (
    operation_id         BIGINT IDENTITY(1,1) PRIMARY KEY,
    refund_id            BIGINT NOT NULL REFERENCES payment.Refunds(refund_id),
    actor_user_id        BIGINT NOT NULL REFERENCES dbo.Users(user_id),
    idempotency_key      UNIQUEIDENTIFIER NOT NULL,
    request_hash         CHAR(64) NOT NULL,
    gateway_reference    NVARCHAR(150) NOT NULL,
    completed_at         DATETIME2 NOT NULL,
    CONSTRAINT UX_RefundManualCompletionOperations_ActorKey UNIQUE (actor_user_id, idempotency_key),
    CONSTRAINT UX_RefundManualCompletionOperations_Refund UNIQUE (refund_id)
);
GO

CREATE TABLE payment.Payouts (
    payout_id              BIGINT IDENTITY(1,1) PRIMARY KEY,
    operator_user_id          BIGINT NOT NULL REFERENCES dbo.OperatorProfiles(user_id),
    period_start                DATE NOT NULL,
    period_end                    DATE NOT NULL,
    gross_revenue                   DECIMAL(14,2) NOT NULL CHECK (gross_revenue >= 0),
    commission_amount                 DECIMAL(14,2) NOT NULL CHECK (commission_amount >= 0),
    net_amount                          DECIMAL(14,2) NOT NULL CHECK (net_amount >= 0),
    status                                 VARCHAR(24) NOT NULL CONSTRAINT DF_Payouts_Status DEFAULT 'PendingReview'
        CONSTRAINT CK_Payouts_Status CHECK (status IN ('PendingReview','ApprovedForSettlement','SettlementProcessing','Settled','SettlementFailed','Rejected')),
    requested_at                             DATETIME2 NULL,
    reviewed_by                              BIGINT NULL REFERENCES dbo.Users(user_id),
    reviewed_at                              DATETIME2 NULL,
    rejection_reason                         NVARCHAR(500) NULL,
    settlement_authorized_by                 BIGINT NULL REFERENCES dbo.Users(user_id),
    settlement_authorized_at                 DATETIME2 NULL,
    gateway_reference                        NVARCHAR(200) NULL,
    gateway_failure_reason                   NVARCHAR(500) NULL,
    gateway_attempt_count                    INT NOT NULL CONSTRAINT DF_Payouts_GatewayAttemptCount DEFAULT 0,
    last_gateway_attempt_at                  DATETIME2 NULL,
    CONSTRAINT CK_Payouts_PeriodOrder CHECK (period_end >= period_start),
    CONSTRAINT CK_Payouts_NetAmount CHECK (net_amount = gross_revenue - commission_amount),
    CONSTRAINT CK_Payouts_LifecycleState CHECK (
        gateway_attempt_count >= 0
        AND ((status = 'PendingReview' AND reviewed_by IS NULL AND reviewed_at IS NULL AND rejection_reason IS NULL
              AND settlement_authorized_by IS NULL AND settlement_authorized_at IS NULL AND gateway_reference IS NULL
              AND gateway_failure_reason IS NULL AND gateway_attempt_count = 0 AND last_gateway_attempt_at IS NULL)
          OR (status = 'ApprovedForSettlement' AND reviewed_by IS NOT NULL AND reviewed_at IS NOT NULL AND rejection_reason IS NULL
              AND settlement_authorized_by IS NULL AND settlement_authorized_at IS NULL AND gateway_reference IS NULL
              AND gateway_failure_reason IS NULL AND gateway_attempt_count = 0 AND last_gateway_attempt_at IS NULL)
          OR (status = 'Rejected' AND reviewed_by IS NOT NULL AND reviewed_at IS NOT NULL AND rejection_reason IS NOT NULL
              AND settlement_authorized_by IS NULL AND settlement_authorized_at IS NULL AND gateway_reference IS NULL
              AND gateway_failure_reason IS NULL AND gateway_attempt_count = 0 AND last_gateway_attempt_at IS NULL)
          OR (status = 'SettlementProcessing' AND reviewed_by IS NOT NULL AND reviewed_at IS NOT NULL AND rejection_reason IS NULL
              AND settlement_authorized_by IS NOT NULL AND settlement_authorized_at IS NOT NULL AND gateway_failure_reason IS NULL)
          OR (status = 'Settled' AND reviewed_by IS NOT NULL AND reviewed_at IS NOT NULL AND rejection_reason IS NULL
              AND settlement_authorized_by IS NOT NULL AND settlement_authorized_at IS NOT NULL AND gateway_reference IS NOT NULL
              AND gateway_failure_reason IS NULL AND gateway_attempt_count >= 1 AND last_gateway_attempt_at IS NOT NULL)
          OR (status = 'SettlementFailed' AND reviewed_by IS NOT NULL AND reviewed_at IS NOT NULL AND rejection_reason IS NULL
              AND settlement_authorized_by IS NOT NULL AND settlement_authorized_at IS NOT NULL AND gateway_failure_reason IS NOT NULL
              AND gateway_attempt_count >= 1 AND last_gateway_attempt_at IS NOT NULL))
    )
);
GO
CREATE INDEX IX_Payouts_Operator ON payment.Payouts(operator_user_id, status);
GO
CREATE UNIQUE INDEX UX_Payouts_ActiveOperatorPeriod
    ON payment.Payouts(operator_user_id, period_start, period_end)
    WHERE status IN ('PendingReview','ApprovedForSettlement','SettlementProcessing');
GO

CREATE TABLE payment.PayoutItems (
    payout_item_id     BIGINT IDENTITY(1,1) PRIMARY KEY,
    payout_id             BIGINT NOT NULL REFERENCES payment.Payouts(payout_id) ON DELETE CASCADE,
    booking_id               BIGINT NOT NULL REFERENCES commerce.Bookings(booking_id),
    amount                     DECIMAL(12,2) NOT NULL CHECK (amount >= 0),
    CONSTRAINT UQ_PayoutItems UNIQUE (payout_id, booking_id)
);
GO

/* =====================================================================
   8. COMMERCIAL SERVICES — VEHICLE RENTAL / HOTEL / RESTAURANT  (commercial)
   Covers UC-30, UC-31, and generalizes the same pattern to hotel and
   restaurant partners so future verticals don't each need their own
   3-table set.

   One ServiceProvider (an external partner business) offers one or more
   Services (a bookable item: a specific vehicle, a room type, a table/menu
   slot). A traveler books a Service via ServiceBookings. Because these
   providers are NOT platform accounts (no OperatorProfiles/commission_rate,
   unlike Tour Operators), TripMate's revenue from them is recorded directly
   as commission_amount per booking rather than run through payment.Payouts
   — Payouts pays money OUT to Tour Operators, this is money TripMate earns
   IN from external partners, a different direction.
   ===================================================================== */

CREATE TABLE commercial.ServiceProviders (
    provider_id         BIGINT IDENTITY(1,1) PRIMARY KEY,
    user_id             BIGINT NULL,
    name                   NVARCHAR(150) COLLATE Vietnamese_100_CI_AS NOT NULL,
    service_category          VARCHAR(20) NOT NULL
        CHECK (service_category IN ('Vehicle','Hotel','Restaurant')),
    contact_email                NVARCHAR(200) NULL,
    contact_phone                   NVARCHAR(20) NULL,
    api_endpoint                       NVARCHAR(300) NULL,   -- set when the provider is integrated via API rather than manual admin entry
    commission_rate                       DECIMAL(5,2) NULL
        CHECK (commission_rate IS NULL OR commission_rate BETWEEN 0 AND 100),   -- negotiated affiliate rate, if any
    status                                    VARCHAR(10) NOT NULL DEFAULT 'Active' CHECK (status IN ('Active','Inactive')),
    CONSTRAINT FK_ServiceProviders_User FOREIGN KEY (user_id) REFERENCES dbo.Users(user_id)
);
GO
CREATE INDEX IX_ServiceProviders_Category ON commercial.ServiceProviders(service_category);
CREATE UNIQUE INDEX UX_ServiceProviders_User ON commercial.ServiceProviders(user_id) WHERE user_id IS NOT NULL;
GO

CREATE TABLE commercial.ProviderPoiLinks (
    provider_id BIGINT NOT NULL,
    poi_id BIGINT NOT NULL,
    CONSTRAINT PK_ProviderPoiLinks PRIMARY KEY (provider_id, poi_id),
    CONSTRAINT FK_ProviderPoiLinks_Provider FOREIGN KEY (provider_id)
        REFERENCES commercial.ServiceProviders(provider_id),
    CONSTRAINT FK_ProviderPoiLinks_Poi FOREIGN KEY (poi_id) REFERENCES catalog.POIs(poi_id)
);
GO
CREATE UNIQUE INDEX UX_ProviderPoiLinks_Poi ON commercial.ProviderPoiLinks(poi_id);
GO

-- The bookable item/listing: a specific vehicle, room type, or restaurant table/menu slot
CREATE TABLE commercial.Services (
    service_id            BIGINT IDENTITY(1,1) PRIMARY KEY,
    provider_id              BIGINT NOT NULL REFERENCES commercial.ServiceProviders(provider_id),
    service_category            VARCHAR(20) NOT NULL
        CHECK (service_category IN ('Vehicle','Hotel','Restaurant')),
    name                            NVARCHAR(200) COLLATE Vietnamese_100_CI_AS NOT NULL,   -- e.g. "Honda Wave", "Deluxe Room", "Set Menu for 2"
    description                        NVARCHAR(2000) NULL,
    poi_id                                 BIGINT NULL REFERENCES catalog.POIs(poi_id),   -- physical venue on the map, if any (Hotel/Restaurant; usually NULL for a Vehicle fleet)
    price_amount                              DECIMAL(12,2) NOT NULL CHECK (price_amount >= 0),
    price_unit                                    VARCHAR(12) NOT NULL
        CHECK (price_unit IN ('PerDay','PerNight','PerItem','PerPerson')),
    capacity                                          INT NULL,   -- seats/rooms/vehicles available, generic across categories
    attributes_json                                       NVARCHAR(1000) NULL,   -- category-specific fields, e.g. Vehicle:{seats,transmission}, Hotel:{room_type,beds}, Restaurant:{cuisine,table_size}
    availability_status                                       VARCHAR(14) NOT NULL DEFAULT 'Available'
        CHECK (availability_status IN ('Available','Unavailable')),
    currency_code                                             VARCHAR(3) NOT NULL
        CONSTRAINT DF_Services_CurrencyCode DEFAULT 'VND'
        CONSTRAINT CK_Services_CurrencyCode CHECK (currency_code = 'VND'),
    price_includes_tax                                           BIT NOT NULL
        CONSTRAINT DF_Services_PriceIncludesTax DEFAULT 0,
    refundable_deposit_amount                              DECIMAL(12,2) NULL
        CONSTRAINT CK_Services_RefundableDepositNonNegative
            CHECK (refundable_deposit_amount IS NULL OR refundable_deposit_amount >= 0),
    cover_image_url                                      NVARCHAR(500) NULL
        CONSTRAINT CK_Services_CoverImageHttps
            CHECK (cover_image_url IS NULL OR cover_image_url LIKE 'https://%'),
    fulfilment_location_label                            NVARCHAR(300) NULL,
    pickup_or_arrival_instructions                      NVARCHAR(1000) NULL
        CONSTRAINT CK_Services_PickupInstructionsLength
            CHECK (pickup_or_arrival_instructions IS NULL
                OR LEN(pickup_or_arrival_instructions) <= 1000),
    cancellation_policy_summary                           NVARCHAR(500) NULL
        CONSTRAINT CK_Services_CancellationSummaryLength
            CHECK (cancellation_policy_summary IS NULL
                OR LEN(cancellation_policy_summary) <= 500),
    last_updated_at                                           DATETIME2 NOT NULL
        CONSTRAINT DF_Services_LastUpdatedAt DEFAULT SYSUTCDATETIME(),
    created_at                                                    DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO
CREATE INDEX IX_Services_Provider ON commercial.Services(provider_id);
CREATE INDEX IX_Services_Category ON commercial.Services(service_category, availability_status);
GO

CREATE OR ALTER TRIGGER commercial.TR_Services_SetLastUpdatedAt
ON commercial.Services
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF UPDATE(provider_id) OR UPDATE(service_category) OR UPDATE(name) OR UPDATE(description)
        OR UPDATE(poi_id) OR UPDATE(price_amount) OR UPDATE(price_unit)
        OR UPDATE(capacity) OR UPDATE(attributes_json) OR UPDATE(availability_status)
        OR UPDATE(currency_code) OR UPDATE(price_includes_tax)
        OR UPDATE(refundable_deposit_amount) OR UPDATE(cover_image_url)
        OR UPDATE(fulfilment_location_label) OR UPDATE(pickup_or_arrival_instructions)
        OR UPDATE(cancellation_policy_summary)
    BEGIN
        UPDATE service
        SET last_updated_at = SYSUTCDATETIME()
        FROM commercial.Services AS service
        INNER JOIN inserted AS changed ON changed.service_id = service.service_id;
    END;
END;
GO

CREATE TABLE commercial.ServiceCommissionStatements (
    statement_id BIGINT IDENTITY(1,1) PRIMARY KEY,
    statement_code NVARCHAR(32) NOT NULL,
    provider_id BIGINT NOT NULL,
    period VARCHAR(7) NOT NULL,
    total_requests INT NOT NULL,
    total_actual_amount DECIMAL(14,2) NOT NULL,
    commission_rate DECIMAL(5,2) NOT NULL DEFAULT 10.00,
    commission_amount DECIMAL(14,2) NOT NULL,
    issue_date DATE NOT NULL,
    due_date DATE NOT NULL,
    status VARCHAR(20) NOT NULL DEFAULT 'Issued',
    bank_transfer_reference NVARCHAR(100) NULL,
    reported_at DATETIME2 NULL,
    confirmed_by_user_id BIGINT NULL,
    confirmed_at DATETIME2 NULL,
    receipt_number NVARCHAR(50) NULL,
    created_at DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    row_version ROWVERSION,
    CONSTRAINT FK_ServiceCommissionStatements_Provider FOREIGN KEY (provider_id)
        REFERENCES commercial.ServiceProviders(provider_id),
    CONSTRAINT FK_ServiceCommissionStatements_Staff FOREIGN KEY (confirmed_by_user_id)
        REFERENCES dbo.Users(user_id),
    CONSTRAINT UQ_ServiceCommissionStatements_StatementCode UNIQUE (statement_code),
    CONSTRAINT UQ_ServiceCommissionStatements_Provider_Period UNIQUE (provider_id, period),
    CONSTRAINT CK_ServiceCommissionStatements_TotalRequests CHECK (total_requests > 0),
    CONSTRAINT CK_ServiceCommissionStatements_TotalActualAmount CHECK (total_actual_amount >= 0),
    CONSTRAINT CK_ServiceCommissionStatements_CommissionAmount CHECK (commission_amount >= 0),
    CONSTRAINT CK_ServiceCommissionStatements_Status CHECK (status IN ('Issued', 'PaymentReported', 'Paid', 'Overdue'))
);
GO
CREATE INDEX IX_ServiceCommissionStatements_Provider ON commercial.ServiceCommissionStatements(provider_id);
CREATE INDEX IX_ServiceCommissionStatements_Period ON commercial.ServiceCommissionStatements(period);
CREATE INDEX IX_ServiceCommissionStatements_Status ON commercial.ServiceCommissionStatements(status);
GO

CREATE TABLE commercial.ServiceAvailability (
    service_id BIGINT NOT NULL REFERENCES commercial.Services(service_id),
    starts_at DATETIME2 NOT NULL,
    quantity INT NOT NULL CHECK (quantity >= 0),
    CONSTRAINT PK_ServiceAvailability PRIMARY KEY (service_id, starts_at)
);
GO

CREATE TABLE commercial.StayOwnershipClaims (
    claim_id BIGINT IDENTITY(1,1) PRIMARY KEY,
    poi_id BIGINT NOT NULL REFERENCES catalog.POIs(poi_id),
    applicant_id BIGINT NOT NULL REFERENCES dbo.Users(user_id),
    evidence NVARCHAR(1000) NOT NULL,
    status VARCHAR(20) NOT NULL,
    submitted_at DATETIME2 NOT NULL,
    reviewer_id BIGINT NULL REFERENCES dbo.Users(user_id),
    review_note NVARCHAR(1000) NULL,
    CONSTRAINT CK_StayOwnershipClaims_Status CHECK (status IN ('Pending','Approved','Rejected'))
);
CREATE UNIQUE INDEX UX_StayOwnershipClaims_Pending ON commercial.StayOwnershipClaims(poi_id, applicant_id) WHERE status = 'Pending';

CREATE TABLE commercial.StayListings (
    poi_id BIGINT NOT NULL PRIMARY KEY REFERENCES catalog.POIs(poi_id),
    description NVARCHAR(2000) NULL,
    published BIT NOT NULL,
    accepting_requests BIT NOT NULL,
    CONSTRAINT CK_StayListings_Publication CHECK (published = 1 OR accepting_requests = 0)
);

CREATE TABLE commercial.StayInquiries (
    inquiry_id BIGINT IDENTITY(1,1) PRIMARY KEY,
    poi_id BIGINT NOT NULL REFERENCES catalog.POIs(poi_id),
    traveler_id BIGINT NOT NULL REFERENCES dbo.Users(user_id),
    itinerary_id BIGINT NULL REFERENCES planning.Itineraries(itinerary_id),
    arrival DATE NOT NULL,
    departure DATE NOT NULL,
    guests INT NOT NULL,
    contact_name NVARCHAR(150) NOT NULL,
    contact NVARCHAR(254) NOT NULL,
    note NVARCHAR(1000) NULL,
    submit_key UNIQUEIDENTIFIER NOT NULL,
    submit_hash VARCHAR(64) NOT NULL,
    created_at DATETIME2 NOT NULL,
    status VARCHAR(20) NOT NULL,
    reply NVARCHAR(1000) NULL,
    CONSTRAINT CK_StayInquiries_Dates CHECK (departure > arrival),
    CONSTRAINT CK_StayInquiries_Guests CHECK (guests > 0),
    CONSTRAINT CK_StayInquiries_Status CHECK (status IN ('Sent','Replied','Declined'))
);
CREATE UNIQUE INDEX UX_StayInquiries_SubmitKey ON commercial.StayInquiries(traveler_id, submit_key);
CREATE INDEX IX_StayInquiries_Poi ON commercial.StayInquiries(poi_id, inquiry_id);

CREATE TABLE commercial.ServiceBookings (
    service_booking_id       BIGINT IDENTITY(1,1) PRIMARY KEY,
    traveler_user_id            BIGINT NOT NULL REFERENCES dbo.Users(user_id),
    service_id                     BIGINT NOT NULL REFERENCES commercial.Services(service_id),
    start_datetime                    DATETIME2 NOT NULL,   -- rental pickup / hotel check-in / restaurant reservation time
    end_datetime                          DATETIME2 NULL,        -- rental return / hotel check-out; NULL for a point-in-time restaurant reservation
    quantity                                  INT NOT NULL DEFAULT 1 CHECK (quantity > 0),   -- vehicles / rooms / seats
    total_price                                  DECIMAL(12,2) NOT NULL CHECK (total_price >= 0),
    commission_amount                                DECIMAL(12,2) NULL CHECK (commission_amount IS NULL OR commission_amount >= 0),   -- revenue TripMate recognizes on this booking
    status                                               VARCHAR(24) NOT NULL DEFAULT 'Pending'
        CONSTRAINT CK_ServiceBookings_RequestStatus CHECK (status IN
            ('Pending','Confirmed','Cancelled','Completed','PendingConfirmation','Rejected','Expired','NoShow')),
    provider_reference                                       NVARCHAR(150) NULL,   -- booking reference returned by the external provider's system
    created_at                                                   DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    request_submitted_at DATETIME2 NULL,
    actual_amount DECIMAL(12,2) NULL,
    rejection_reason NVARCHAR(1000) NULL,
    responded_by_user_id BIGINT NULL,
    responded_at DATETIME2 NULL,
    outcome_by_user_id BIGINT NULL,
    outcome_at DATETIME2 NULL,
    is_auto_completed BIT NOT NULL CONSTRAINT DF_ServiceBookings_AutoCompleted DEFAULT 0,
    row_version ROWVERSION NOT NULL,
    itinerary_id BIGINT NULL,
    service_option NVARCHAR(200) NULL,
    submit_key UNIQUEIDENTIFIER NULL,
    submit_hash CHAR(64) NULL,
    contact_name NVARCHAR(150) NULL,
    contact_phone NVARCHAR(20) NULL,
    contact_email NVARCHAR(256) NULL,
    special_request NVARCHAR(1000) NULL,
    commission_statement_id BIGINT NULL REFERENCES commercial.ServiceCommissionStatements(statement_id),
    CONSTRAINT FK_ServiceBookings_RespondedBy FOREIGN KEY (responded_by_user_id) REFERENCES dbo.Users(user_id),
    CONSTRAINT FK_ServiceBookings_OutcomeBy FOREIGN KEY (outcome_by_user_id) REFERENCES dbo.Users(user_id),
    CONSTRAINT FK_ServiceBookings_Itinerary FOREIGN KEY (itinerary_id) REFERENCES planning.Itineraries(itinerary_id),
    CONSTRAINT CK_ServiceBookings_DateOrder CHECK (end_datetime IS NULL OR end_datetime >= start_datetime)
);
GO
CREATE INDEX IX_ServiceBookings_Traveler ON commercial.ServiceBookings(traveler_user_id);
CREATE INDEX IX_ServiceBookings_Service ON commercial.ServiceBookings(service_id, status);
CREATE INDEX IX_ServiceBookings_RequestLifecycle
    ON commercial.ServiceBookings(status, request_submitted_at, start_datetime)
    WHERE request_submitted_at IS NOT NULL;
CREATE INDEX IX_ServiceBookings_CommissionStatementId ON commercial.ServiceBookings(commission_statement_id);
CREATE UNIQUE INDEX UX_ServiceBookings_TravelerSubmitKey ON commercial.ServiceBookings(traveler_user_id, submit_key) WHERE submit_key IS NOT NULL;
GO

CREATE OR ALTER TRIGGER commercial.TR_ServiceBookings_NotifyProvider
ON commercial.ServiceBookings
AFTER INSERT
AS
BEGIN
    SET NOCOUNT ON;

    -- Same recipient as the Provider booking requests workspace (UC-78).
    INSERT INTO dbo.Notifications
        (user_id, channel, type, title, body, related_entity_type, related_entity_id, status, created_at)
    SELECT recipient.user_id, 'InApp', 'MSG205', N'New service booking request',
        CONCAT(N'New booking request SR-', booking.service_booking_id, N' for ', service.name,
            N' on ', CONVERT(char(10), DATEADD(hour, 7, booking.start_datetime), 23),
            N'. Please respond within 24 hours.'),
        'ServiceBooking', booking.service_booking_id, 'Pending', booking.request_submitted_at
    FROM inserted AS booking
    INNER JOIN commercial.Services AS service ON service.service_id = booking.service_id
    INNER JOIN commercial.ProviderPoiLinks AS link ON link.poi_id = service.poi_id
    INNER JOIN commercial.ServiceProviders AS provider ON provider.provider_id = link.provider_id
    INNER JOIN dbo.Users AS recipient ON recipient.user_id = provider.user_id
    WHERE booking.status = 'PendingConfirmation'
      AND booking.request_submitted_at IS NOT NULL
      AND provider.status = 'Active'
      AND recipient.role = 'ServiceProvider'
      AND recipient.status = 'Active'
      AND recipient.must_change_password = 0;
END;
GO

CREATE TABLE commercial.ServiceProviderRequestOperations (
    operation_id BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ServiceProviderRequestOperations PRIMARY KEY,
    service_booking_id BIGINT NOT NULL,
    actor_user_id BIGINT NOT NULL,
    idempotency_key UNIQUEIDENTIFIER NOT NULL,
    operation_type VARCHAR(10) NOT NULL,
    request_hash CHAR(64) NOT NULL,
    response_json NVARCHAR(MAX) NOT NULL,
    created_at DATETIME2 NOT NULL,
    CONSTRAINT FK_ServiceProviderRequestOperations_Booking FOREIGN KEY (service_booking_id)
        REFERENCES commercial.ServiceBookings(service_booking_id),
    CONSTRAINT FK_ServiceProviderRequestOperations_Actor FOREIGN KEY (actor_user_id) REFERENCES dbo.Users(user_id),
    CONSTRAINT CK_ServiceProviderRequestOperations_Type CHECK (operation_type IN ('Decision','Outcome')),
    CONSTRAINT CK_ServiceProviderRequestOperations_Response CHECK (ISJSON(response_json) = 1)
);
GO
CREATE UNIQUE INDEX UX_ServiceProviderRequestOperations_ActorKey
    ON commercial.ServiceProviderRequestOperations(actor_user_id, idempotency_key);
GO

-- Ad-link / click-through revenue tracking — a click doesn't require a booking
-- to have value (impression/click-based affiliate deals), so this is logged
-- independently of ServiceBookings; resulted_in_booking_id is filled in later
-- if the click did convert, to measure click-to-booking conversion rate.
CREATE TABLE commercial.ServiceClickLogs (
    click_id                 BIGINT IDENTITY(1,1) PRIMARY KEY,
    traveler_user_id             BIGINT NULL REFERENCES dbo.Users(user_id),   -- NULL when a guest (not signed in) clicks
    service_id                       BIGINT NOT NULL REFERENCES commercial.Services(service_id),
    clicked_at                           DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    resulted_in_booking_id                   BIGINT NULL REFERENCES commercial.ServiceBookings(service_booking_id)
);
GO
CREATE INDEX IX_ServiceClickLogs_Service ON commercial.ServiceClickLogs(service_id, clicked_at);
GO

/* =====================================================================
   9. SOCIAL — GROUP TRAVEL & REVIEWS  (social)
   Covers UC-17..UC-23, UC-33
   ===================================================================== */

CREATE TABLE social.TravelGroups (
    group_id         BIGINT IDENTITY(1,1) PRIMARY KEY,
    itinerary_id        BIGINT NOT NULL REFERENCES planning.Itineraries(itinerary_id),
    host_user_id           BIGINT NOT NULL REFERENCES dbo.Users(user_id),
    name                      NVARCHAR(150) NULL,
    avatar_url                NVARCHAR(500) NULL,
    created_at                  DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    trip_id                     BIGINT NULL,
    CONSTRAINT FK_TravelGroups_Trip
        FOREIGN KEY (trip_id) REFERENCES planning.Trips(trip_id)
);
GO

CREATE TABLE social.TravelGroupCreationRequests (
    request_id              BIGINT IDENTITY(1,1) PRIMARY KEY,
    traveler_user_id        BIGINT NOT NULL REFERENCES dbo.Users(user_id),
    idempotency_key         UNIQUEIDENTIFIER NOT NULL,
    itinerary_id            BIGINT NOT NULL REFERENCES planning.Itineraries(itinerary_id),
    group_name              NVARCHAR(150) NOT NULL,
    group_id                BIGINT NOT NULL REFERENCES social.TravelGroups(group_id) ON DELETE CASCADE,
    created_at              DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_TravelGroupCreationRequests_TravelerKey
        UNIQUE (traveler_user_id, idempotency_key)
);
GO

CREATE TABLE social.GroupMembers (
    group_id                     BIGINT NOT NULL REFERENCES social.TravelGroups(group_id) ON DELETE CASCADE,
    user_id                         BIGINT NOT NULL REFERENCES dbo.Users(user_id),
    location_sharing_enabled          BIT NOT NULL DEFAULT 0,
    location_sharing_updated_at       DATETIME2(7) NULL,
    status                               VARCHAR(10) NOT NULL DEFAULT 'Active'
        CHECK (status IN ('Active','Removed','Left')),
    joined_at                              DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    left_at                                  DATETIME2 NULL,
    CONSTRAINT PK_GroupMembers PRIMARY KEY (group_id, user_id)
);
GO

CREATE TABLE social.GroupInvitations (
    invitation_id        BIGINT IDENTITY(1,1) PRIMARY KEY,
    group_id                 BIGINT NOT NULL REFERENCES social.TravelGroups(group_id) ON DELETE CASCADE,
    invite_code                  VARCHAR(20) NOT NULL UNIQUE,
    created_by                     BIGINT NOT NULL REFERENCES dbo.Users(user_id),
    expires_at                        DATETIME2 NOT NULL,
    max_uses                            INT NOT NULL DEFAULT 1 CHECK (max_uses > 0),
    used_count                            INT NOT NULL DEFAULT 0,
    created_at                              DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_GroupInvitations_UsageWithinLimit CHECK (used_count <= max_uses)
);
GO

CREATE TABLE social.GroupInvitationOperations (
    operation_id         BIGINT IDENTITY(1,1) PRIMARY KEY,
    traveler_user_id     BIGINT NOT NULL REFERENCES dbo.Users(user_id),
    group_id             BIGINT NOT NULL REFERENCES social.TravelGroups(group_id),
    operation_type       VARCHAR(20) NOT NULL
        CHECK (operation_type IN ('GetOrCreate', 'Regenerate')),
    idempotency_key      UNIQUEIDENTIFIER NOT NULL,
    invitation_id        BIGINT NOT NULL REFERENCES social.GroupInvitations(invitation_id) ON DELETE CASCADE,
    created_at           DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_GroupInvitationOperations_TravelerKey
        UNIQUE (traveler_user_id, idempotency_key)
);
GO

CREATE TABLE social.GroupJoinOperations (
    join_operation_id    BIGINT IDENTITY(1,1) PRIMARY KEY,
    traveler_user_id     BIGINT NOT NULL REFERENCES dbo.Users(user_id),
    group_id             BIGINT NOT NULL REFERENCES social.TravelGroups(group_id),
    invitation_id        BIGINT NOT NULL REFERENCES social.GroupInvitations(invitation_id) ON DELETE CASCADE,
    invitation_code      VARCHAR(20) NOT NULL,
    idempotency_key      UNIQUEIDENTIFIER NOT NULL,
    created_at           DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_GroupJoinOperations_TravelerKey
        UNIQUE (traveler_user_id, idempotency_key)
);
GO

-- NEW in v2 — actual storage for members' shared location; GroupMembers.location_sharing_enabled
-- was previously just a flag with nowhere for the location itself to land
CREATE TABLE social.GroupLocationSharing (
    location_id        BIGINT IDENTITY(1,1) PRIMARY KEY,
    group_id              BIGINT NOT NULL REFERENCES social.TravelGroups(group_id) ON DELETE CASCADE,
    user_id                  BIGINT NOT NULL REFERENCES dbo.Users(user_id),
    latitude                    DECIMAL(9,6) NOT NULL,
    longitude                     DECIMAL(9,6) NOT NULL,
    recorded_at                      DATETIME2 NOT NULL
);
GO
CREATE INDEX IX_GroupLocationSharing_Group ON social.GroupLocationSharing(group_id, recorded_at DESC);
GO

-- TM-79 Task 3a: parent-only staged schema; legacy Reviews remain unchanged.
CREATE TABLE social.TripReviews (
    trip_review_id BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TripReviews PRIMARY KEY,
    booking_id BIGINT NULL CONSTRAINT FK_TripReviews_Booking REFERENCES commerce.Bookings(booking_id),
    service_booking_id BIGINT NULL CONSTRAINT FK_TripReviews_ServiceBooking REFERENCES commercial.ServiceBookings(service_booking_id),
    traveler_user_id BIGINT NOT NULL CONSTRAINT FK_TripReviews_Traveler REFERENCES dbo.Users(user_id),
    tour_id BIGINT NULL CONSTRAINT FK_TripReviews_Tour REFERENCES commerce.Tours(tour_id),
    itinerary_id BIGINT NULL CONSTRAINT FK_TripReviews_Itinerary REFERENCES planning.Itineraries(itinerary_id),
    poi_id BIGINT NULL CONSTRAINT FK_TripReviews_Poi REFERENCES catalog.POIs(poi_id),
    overall_rating TINYINT NOT NULL,
    title NVARCHAR(200) COLLATE Vietnamese_100_CI_AS NOT NULL,
    content NVARCHAR(1000) COLLATE Vietnamese_100_CI_AS NOT NULL,
    route_pacing VARCHAR(9) NULL,
    csp_rating TINYINT NULL,
    publish_display_name BIT NOT NULL,
    public_display_name NVARCHAR(MAX) COLLATE Vietnamese_100_CI_AS NOT NULL,
    publication_status VARCHAR(9) NOT NULL,
    policy_version NVARCHAR(MAX) COLLATE Vietnamese_100_CI_AS NULL,
    created_at DATETIME2(7) NOT NULL,
    edit_deadline DATETIME2(7) NOT NULL,
    updated_at DATETIME2(7) NOT NULL,
    version ROWVERSION NOT NULL,
    CONSTRAINT CK_TripReviews_Overall CHECK (overall_rating BETWEEN 1 AND 5),
    CONSTRAINT CK_TripReviews_Csp CHECK (csp_rating BETWEEN 1 AND 5),
    CONSTRAINT CK_TripReviews_Pacing CHECK (route_pacing IN ('tooTight','wellPaced','tooLoose')),
    CONSTRAINT CK_TripReviews_Parent CHECK (
        (booking_id IS NOT NULL AND service_booking_id IS NULL) OR
        (booking_id IS NULL AND service_booking_id IS NOT NULL)),
    CONSTRAINT CK_TripReviews_Subject CHECK (
        (booking_id IS NOT NULL AND service_booking_id IS NULL AND poi_id IS NULL
            AND ((tour_id IS NOT NULL AND itinerary_id IS NULL)
                OR (tour_id IS NULL AND itinerary_id IS NOT NULL)))
        OR
        (booking_id IS NULL AND service_booking_id IS NOT NULL
            AND tour_id IS NULL AND itinerary_id IS NULL AND poi_id IS NOT NULL)),
    CONSTRAINT CK_TripReviews_Publication CHECK (publication_status = 'Published'),
    CONSTRAINT CK_TripReviews_Title CHECK (LEN(title) > 0),
    CONSTRAINT CK_TripReviews_Content CHECK (LEN(content) > 0),
    -- NULL denotes unscreened text; reject the .NET whitespace set for non-null versions.
    CONSTRAINT CK_TripReviews_Policy CHECK (policy_version IS NULL OR LEN(TRIM(
        NCHAR(9)+NCHAR(10)+NCHAR(11)+NCHAR(12)+NCHAR(13)+NCHAR(32)+NCHAR(133)+NCHAR(160)+
        NCHAR(5760)+NCHAR(8192)+NCHAR(8193)+NCHAR(8194)+NCHAR(8195)+NCHAR(8196)+NCHAR(8197)+
        NCHAR(8198)+NCHAR(8199)+NCHAR(8200)+NCHAR(8201)+NCHAR(8202)+NCHAR(8232)+NCHAR(8233)+
        NCHAR(8239)+NCHAR(8287)+NCHAR(12288) FROM policy_version COLLATE Latin1_General_100_BIN2)) > 0),
    CONSTRAINT CK_TripReviews_Display CHECK (LEN(public_display_name) > 0),
    CONSTRAINT CK_TripReviews_Deadline CHECK (edit_deadline = DATEADD(day, 7, created_at))
);
CREATE UNIQUE INDEX UX_TripReviews_CommerceBooking
    ON social.TripReviews(booking_id) WHERE booking_id IS NOT NULL;
CREATE UNIQUE INDEX UX_TripReviews_ServiceBooking
    ON social.TripReviews(service_booking_id) WHERE service_booking_id IS NOT NULL;
CREATE INDEX IX_TripReviews_TourPublicationRating
    ON social.TripReviews(tour_id, publication_status)
    INCLUDE (overall_rating)
    WHERE tour_id IS NOT NULL;
GO

CREATE TABLE social.TripReviewMediaOperations (
 operation_id UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_TripReviewMediaOperations PRIMARY KEY,
 batch_id UNIQUEIDENTIFIER NOT NULL,
 booking_id BIGINT NULL CONSTRAINT FK_TripReviewMediaOperations_Booking REFERENCES commerce.Bookings(booking_id),
 service_booking_id BIGINT NULL CONSTRAINT FK_TripReviewMediaOperations_ServiceBooking REFERENCES commercial.ServiceBookings(service_booking_id),
 traveler_user_id BIGINT NOT NULL CONSTRAINT FK_TripReviewMediaOperations_Traveler REFERENCES dbo.Users(user_id),
 sort_order TINYINT NOT NULL,
 public_id VARCHAR(255) COLLATE Latin1_General_100_BIN2 NOT NULL,
 state VARCHAR(16) COLLATE Latin1_General_100_BIN2 NOT NULL,
 content_type VARCHAR(10) COLLATE Latin1_General_100_BIN2 NOT NULL,
 extension VARCHAR(5) COLLATE Latin1_General_100_BIN2 NOT NULL,
 input_byte_length BIGINT NOT NULL,
 stored_byte_length BIGINT NULL,
 width INT NOT NULL, height INT NOT NULL,
 delivery_url NVARCHAR(2048) COLLATE Vietnamese_100_CI_AS NULL,
 created_at DATETIME2(7) NOT NULL, updated_at DATETIME2(7) NOT NULL,
 uploaded_at DATETIME2(7) NULL, adopted_at DATETIME2(7) NULL, cleaned_at DATETIME2(7) NULL,
 version ROWVERSION NOT NULL,
 CONSTRAINT CK_TripReviewMediaOperations_Parent CHECK(
  (booking_id IS NOT NULL AND service_booking_id IS NULL)
  OR (booking_id IS NULL AND service_booking_id IS NOT NULL)),
 CONSTRAINT CK_TripReviewMediaOperations_Slot CHECK(sort_order BETWEEN 0 AND 4),
 CONSTRAINT CK_TripReviewMediaOperations_PublicId CHECK(LEN(TRIM(CHAR(9)+CHAR(10)+CHAR(13)+CHAR(32) FROM public_id))>0),
 CONSTRAINT CK_TripReviewMediaOperations_Format CHECK(
  (content_type='image/jpeg' AND extension='.jpg') OR
  (content_type='image/png' AND extension='.png') OR
  (content_type='image/webp' AND extension='.webp')),
 CONSTRAINT CK_TripReviewMediaOperations_Bytes CHECK(input_byte_length BETWEEN 1 AND 5000000 AND (stored_byte_length IS NULL OR stored_byte_length>0)),
 CONSTRAINT CK_TripReviewMediaOperations_Pixels CHECK(width>0 AND height>0 AND CONVERT(BIGINT,width)*height<=24000000),
 CONSTRAINT CK_TripReviewMediaOperations_Url CHECK(delivery_url IS NULL OR LEN(TRIM(NCHAR(9)+NCHAR(10)+NCHAR(13)+NCHAR(32) FROM delivery_url))>0),
 CONSTRAINT CK_TripReviewMediaOperations_State CHECK(
  (state='Reserved' AND delivery_url IS NULL AND stored_byte_length IS NULL AND uploaded_at IS NULL AND adopted_at IS NULL AND cleaned_at IS NULL)
  OR (state='Uploaded' AND delivery_url IS NOT NULL AND stored_byte_length IS NOT NULL AND uploaded_at IS NOT NULL AND adopted_at IS NULL AND cleaned_at IS NULL)
  OR (state='Adopted' AND delivery_url IS NOT NULL AND stored_byte_length IS NOT NULL AND uploaded_at IS NOT NULL AND adopted_at IS NOT NULL AND cleaned_at IS NULL)
  OR (state IN ('CleanupPending','Cleaned') AND adopted_at IS NULL
    AND ((delivery_url IS NULL AND stored_byte_length IS NULL AND uploaded_at IS NULL)
      OR (delivery_url IS NOT NULL AND stored_byte_length IS NOT NULL AND uploaded_at IS NOT NULL))
    AND ((state='CleanupPending' AND cleaned_at IS NULL) OR (state='Cleaned' AND cleaned_at IS NOT NULL))))
);
CREATE UNIQUE INDEX UX_TripReviewMediaOperations_PublicId ON social.TripReviewMediaOperations(public_id);
CREATE UNIQUE INDEX UX_TripReviewMediaOperations_BatchSlot ON social.TripReviewMediaOperations(batch_id,sort_order);
CREATE INDEX IX_TripReviewMediaOperations_Recovery ON social.TripReviewMediaOperations(state,updated_at,operation_id);
CREATE INDEX IX_TripReviewMediaOperations_CommerceBooking ON social.TripReviewMediaOperations(booking_id) WHERE booking_id IS NOT NULL;
CREATE INDEX IX_TripReviewMediaOperations_ServiceBooking ON social.TripReviewMediaOperations(service_booking_id) WHERE service_booking_id IS NOT NULL;
CREATE TABLE social.TripReviewMedia (
 media_id BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TripReviewMedia PRIMARY KEY,
 trip_review_id BIGINT NOT NULL CONSTRAINT FK_TripReviewMedia_Review REFERENCES social.TripReviews(trip_review_id),
 operation_id UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_TripReviewMedia_Operation REFERENCES social.TripReviewMediaOperations(operation_id),
 sort_order TINYINT NOT NULL CONSTRAINT CK_TripReviewMedia_Slot CHECK(sort_order BETWEEN 0 AND 4),
 created_at DATETIME2(7) NOT NULL
);
CREATE UNIQUE INDEX UX_TripReviewMedia_Operation ON social.TripReviewMedia(operation_id);
CREATE UNIQUE INDEX UX_TripReviewMedia_ReviewSlot ON social.TripReviewMedia(trip_review_id,sort_order);
CREATE TABLE social.TripReviewMediaRecovery (
 operation_id UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_TripReviewMediaRecovery PRIMARY KEY,
 upload_fence UNIQUEIDENTIFIER NULL,
 upload_lease_until DATETIME2(7) NULL,
 upload_outcome VARCHAR(16) COLLATE Latin1_General_100_BIN2 NOT NULL,
 cleanup_fence UNIQUEIDENTIFIER NULL,
 cleanup_lease_until DATETIME2(7) NULL,
 attempts INT NOT NULL CONSTRAINT DF_TripReviewMediaRecovery_Attempts DEFAULT(0),
 next_attempt_at DATETIME2(7) NULL,
 exhausted BIT NOT NULL CONSTRAINT DF_TripReviewMediaRecovery_Exhausted DEFAULT(0),
 last_failure_code VARCHAR(24) COLLATE Latin1_General_100_BIN2 NULL,
 last_failure_at DATETIME2(7) NULL,
 version ROWVERSION NOT NULL,
 CONSTRAINT FK_TripReviewMediaRecovery_Operation FOREIGN KEY(operation_id) REFERENCES social.TripReviewMediaOperations(operation_id),
 CONSTRAINT CK_TripReviewMediaRecovery_Upload CHECK(upload_outcome IN ('NeverDispatched','Unknown','Succeeded','Rejected')),
 CONSTRAINT CK_TripReviewMediaRecovery_UploadFence CHECK((upload_fence IS NULL AND upload_lease_until IS NULL) OR (upload_fence IS NOT NULL AND upload_lease_until IS NOT NULL)),
 CONSTRAINT CK_TripReviewMediaRecovery_CleanupFence CHECK((cleanup_fence IS NULL AND cleanup_lease_until IS NULL) OR (cleanup_fence IS NOT NULL AND cleanup_lease_until IS NOT NULL)),
 CONSTRAINT CK_TripReviewMediaRecovery_Attempts CHECK(attempts BETWEEN 0 AND 8),
 CONSTRAINT CK_TripReviewMediaRecovery_Exhausted CHECK(exhausted=0 OR next_attempt_at IS NULL),
 CONSTRAINT CK_TripReviewMediaRecovery_Failure CHECK((last_failure_code IS NULL AND last_failure_at IS NULL) OR (last_failure_code IS NOT NULL AND last_failure_at IS NOT NULL AND last_failure_code IN ('Transient','Permanent','Configuration','OutcomeUnknown')))
);
CREATE INDEX IX_TripReviewMediaRecovery_Due ON social.TripReviewMediaRecovery(exhausted,next_attempt_at,operation_id);
GO

CREATE TABLE social.Reviews (
    review_id            BIGINT IDENTITY(1,1) PRIMARY KEY,
    traveler_user_id         BIGINT NOT NULL REFERENCES dbo.Users(user_id),
    target_type                 VARCHAR(14) NOT NULL CHECK (target_type IN ('Tour','POI','RouteSegment','Operator')),
    target_id                     BIGINT NOT NULL,
    booking_id                       BIGINT NULL REFERENCES commerce.Bookings(booking_id),
    rating                              TINYINT NOT NULL CHECK (rating BETWEEN 1 AND 5),
    scenic_rating                         TINYINT NULL CHECK (scenic_rating BETWEEN 1 AND 5),   -- NEW in v4: POI-only, feeds catalog.POIs.scenic_score aggregation
    photo_rating                            TINYINT NULL CHECK (photo_rating BETWEEN 1 AND 5),   -- NEW in v4: POI-only, feeds catalog.POIs.photo_rating aggregation
    comment                               NVARCHAR(1000) NULL,
    created_at                              DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_Reviews_PoiOnlyRatings CHECK (
        target_type = 'POI' OR (scenic_rating IS NULL AND photo_rating IS NULL)
    )
);
GO
CREATE INDEX IX_Reviews_Target ON social.Reviews(target_type, target_id);
GO

/* =====================================================================
   10. REFERENCE — UI MESSAGE CATALOG  (dbo)
   v6: BusinessRules/Screens/ScreenMessageTriggers removed — that mapping
   (which screen shows which message, enforcing which business rule) turned
   out to be documentation, not something the app queries at runtime, so it
   moved to database/screen_message_business_rule_mapping.md instead. This
   table stays because message_code -> content_template lookup IS a real
   runtime need (frontend/backend resolve a code to display text, e.g. for
   i18n), unlike the screen/rule mapping.
   ===================================================================== */

CREATE TABLE dbo.Messages (
    message_code      VARCHAR(10) PRIMARY KEY,   -- e.g. 'MSG01', matches SRS §5.3 Message code column
    message_type      VARCHAR(30) NOT NULL
        CHECK (message_type IN ('InLine','ToastMessage','RedUnderTextbox','Modal','BottomSheet',
                                 'Alert','PushNotification')),
    content_template  NVARCHAR(500) NOT NULL,   -- may contain {placeholder} tokens, e.g. {email_address}, {max_length}
    created_at        DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO

/* =====================================================================
   Seed data
   ===================================================================== */

INSERT INTO dbo.SystemConfigs (config_key, config_value, description) VALUES
    ('CSP.BufferTimeMinutes', '15', 'Buffer time inserted between consecutive itinerary stops'),
    ('CSP.DefaultTravelSpeedKmh', '30', 'Default motorbike travel speed used when a RouteSegment has no measured duration'),
    ('Rerouting.SearchRadiusKm', '5', 'Radius used by the Rerouting Engine to look for alternative POIs'),
    ('Weather.AlertThresholdSeverity', 'Severe', 'Minimum WeatherEvents.severity that triggers an Incident'),
    ('Booking.PaymentExpiryMinutes', '15', 'Minutes a PendingPayment booking is held before auto-expiration'),
    ('Tour.RecommendationSimilarityThreshold', '80', 'Minimum similarity_score (%) for a TourRecommendationLogs row to be marked is_recommended'),
    ('Ticket.QrTokenExpiryHours', '24', 'Hours a generated TicketQrCodes.qr_token remains valid before the client must request a fresh one'),
    ('CommercialService.DefaultCommissionRate', '8', 'Fallback affiliate commission (%) applied to a ServiceBooking when the provider has no negotiated commission_rate');
GO

-- The real, authored SRS §5.3 Application Messages List (MSG01–MSG130).
-- See database/screen_message_business_rule_mapping.md for which screen
-- shows each message and which business rule (if any) it enforces.
--
-- message_type mapping from the SRS "Message Type" column: "In red, under
-- text" -> RedUnderTextbox; "In line" -> InLine; "Toast message" ->
-- ToastMessage; "Confirmation pop-up" and "Modal dialog" -> Modal (one DB
-- value covers both — a confirmation dialog is a modal); "Alert pop-up" ->
-- Alert; "Push notification" -> PushNotification. MSG127 was listed as
-- "Alert / In line" (contextual); stored as Alert, its more prominent form.

INSERT INTO dbo.Messages (message_code, message_type, content_template) VALUES
    ('MSG01', 'RedUnderTextbox', 'This field is required.'),
    ('MSG02', 'RedUnderTextbox', 'Invalid email format. Please enter a valid email address (e.g., user@example.com).'),
    ('MSG03', 'InLine', 'An account with this email already exists. Please sign in or use another email.'),
    ('MSG04', 'RedUnderTextbox', 'Invalid phone number. Phone number must be 10 digits starting with 0.'),
    ('MSG05', 'RedUnderTextbox', 'Password must be at least 8 characters, containing uppercase, lowercase, number, and special character.'),
    ('MSG06', 'RedUnderTextbox', 'Passwords do not match. Please re-enter.'),
    ('MSG07', 'ToastMessage', 'Account registered successfully! Please verify your email/OTP to activate your account.'),
    ('MSG08', 'ToastMessage', 'Your business profile has been submitted for verification. Admin review takes 1-2 business days.'),
    ('MSG09', 'InLine', 'Incorrect email or password. Please try again.'),
    ('MSG10', 'InLine', 'Your Tour Operator account is pending verification. You will be notified once approved.'),
    ('MSG11', 'InLine', 'Your account has been locked due to policy violations. Please contact support@tripmate.com.'),
    ('MSG12', 'ToastMessage', 'Welcome back to TripMate! Signed in successfully.'),
    ('MSG13', 'ToastMessage', 'Signed out successfully.'),
    ('MSG14', 'InLine', 'Invalid or expired verification code. Please request a new OTP.'),
    ('MSG15', 'ToastMessage', 'A new 6-digit verification code has been sent to your email/phone.'),
    ('MSG16', 'ToastMessage', 'Your password has been reset successfully. Please sign in with your new password.'),
    ('MSG17', 'RedUnderTextbox', 'Current password does not match our records.'),
    ('MSG18', 'ToastMessage', 'Password updated successfully.'),
    ('MSG19', 'ToastMessage', 'Profile updated successfully.'),
    ('MSG20', 'RedUnderTextbox', 'Avatar must be JPG, PNG or WEBP format and under 5MB.'),
    ('MSG21', 'ToastMessage', 'Your travel preferences have been saved. TripMate will personalize your recommendations!'),
    ('MSG22', 'InLine', 'Please select at least one preferred travel style and budget level.'),
    ('MSG23', 'Modal', 'You have unsaved changes. Are you sure you want to leave without saving?'),
    ('MSG24', 'InLine', 'No points of interest (POIs) found matching your criteria.'),
    ('MSG25', 'ToastMessage', 'POI added to the master catalog successfully.'),
    ('MSG26', 'ToastMessage', 'POI details updated successfully.'),
    ('MSG27', 'Modal', 'Are you sure you want to deactivate POI "{POI_Name}"? It will be hidden from new itineraries.'),
    ('MSG28', 'InLine', 'Cannot delete POI: It is referenced in active tours or user itineraries. Soft deactivation applied.'),
    ('MSG29', 'RedUnderTextbox', 'Invalid latitude (-90 to 90) or longitude (-180 to 180).'),
    ('MSG30', 'ToastMessage', 'Category created successfully.'),
    ('MSG31', 'RedUnderTextbox', 'End date must be on or after the start date.'),
    ('MSG32', 'RedUnderTextbox', 'Trip budget must be at least 100,000 VND.'),
    ('MSG33', 'InLine', 'Unable to fit all selected mandatory locations into the given timeframe. Please adjust schedule or remove some locations.'),
    ('MSG34', 'ToastMessage', 'Smart itinerary generated successfully! Optimized based on your preferences.'),
    ('MSG35', 'Alert', 'Generating optimized route using fast heuristic mode due to high complexity.'),
    ('MSG36', 'ToastMessage', 'Itinerary saved to My Trips.'),
    ('MSG37', 'Modal', 'Are you sure you want to delete itinerary "{Itinerary_Title}"? This action cannot be undone.'),
    ('MSG38', 'ToastMessage', 'Itinerary deleted successfully.'),
    ('MSG39', 'ToastMessage', 'Trip started! Real-time GPS navigation and tracking is active.'),
    ('MSG40', 'Alert', 'You have deviated from the planned route by over 500m. Would you like to recalculate the route?'),
    ('MSG41', 'PushNotification', 'Welcome to {POI_Name}! Enjoy your visit. Estimated stay duration: {Duration} mins.'),
    ('MSG42', 'ToastMessage', 'Checked in at {POI_Name} successfully.'),
    ('MSG43', 'Alert', 'You are running {Delay_Minutes} minutes behind schedule. Upcoming locations may close soon.'),
    ('MSG44', 'Modal', 'Are you sure you want to complete this trip? Tracking will stop and trip summary will be saved.'),
    ('MSG45', 'ToastMessage', 'Congratulations on completing your trip! View your trip summary and photos.'),
    ('MSG46', 'InLine', 'Location permission is required for real-time navigation and trip tracking. Please enable it in Settings.'),
    ('MSG47', 'Alert', 'Severe weather warning: Heavy rainfall ({Rainfall_Rate} mm/h) detected along your route. Rerouting recommended.'),
    ('MSG48', 'Modal', 'Bad weather ahead! TripMate recommends rerouting to suitable indoor locations within {Rerouting_Radius} km. Accept the new route?'),
    ('MSG49', 'ToastMessage', 'Itinerary updated with weather-safe route and indoor shelters.'),
    ('MSG50', 'ToastMessage', 'Reroute declined. Continuing on current itinerary. Please stay safe!'),
    ('MSG51', 'PushNotification', 'Notice: Tour "{Tour_Title}" on {Date} has been cancelled due to severe weather alerts. Refund processing has been initiated according to the applicable refund policy.'),
    ('MSG52', 'InLine', '{POI_Name} is currently closed. Opening hours: {Open_Time} - {Close_Time}.'),
    ('MSG53', 'ToastMessage', 'Navigating to nearest indoor shelter: {Shelter_Name}.'),
    ('MSG54', 'ToastMessage', 'Travel group created! You are the Group Host. Share the invite code to add members.'),
    ('MSG55', 'ToastMessage', 'Invite code "{Invite_Code}" copied to clipboard.'),
    ('MSG56', 'InLine', 'This invitation is invalid, expired, or no longer available. Please check the invitation and try again.'),
    ('MSG57', 'InLine', 'You are already a member of this travel group.'),
    ('MSG58', 'ToastMessage', 'You have joined "{Group_Name}"!'),
    ('MSG59', 'Modal', 'Are you sure you want to remove {Member_Name} from this group?'),
    ('MSG60', 'ToastMessage', '{Member_Name} has been removed from the group.'),
    ('MSG61', 'Modal', 'You are the Group Host. Leaving will transfer Host privileges to {Next_Member_Name}. Confirm leave?'),
    ('MSG62', 'ToastMessage', 'Live location sharing is now active with group members.'),
    ('MSG63', 'ToastMessage', 'Live location sharing disabled.'),
    ('MSG64', 'InLine', 'No tour packages found matching your destination and dates.'),
    ('MSG65', 'InLine', 'This tour package is currently unavailable for booking.'),
    ('MSG66', 'ToastMessage', 'Tour added to your Saved Tours.'),
    ('MSG67', 'ToastMessage', 'Tour removed from Saved Tours.'),
    ('MSG68', 'InLine', 'Matching score: {Score}% based on your travel style and preferences.'),
    ('MSG69', 'ToastMessage', 'Tour draft saved successfully.'),
    ('MSG70', 'InLine', 'Please complete itinerary timeline, pricing, and slot capacity before submitting for approval.'),
    ('MSG71', 'ToastMessage', 'Tour package submitted for approval! Status changed to Pending.'),
    ('MSG72', 'InLine', 'Tour rejected: "{Rejection_Reason}". Please edit required information and resubmit.'),
    ('MSG73', 'ToastMessage', 'Congratulations! Your tour "{Tour_Title}" is now live and bookable.'),
    ('MSG74', 'Modal', 'Are you sure you want to pause this tour? It will be hidden from search results.'),
    ('MSG75', 'ToastMessage', 'Tour is now paused and hidden from public search.'),
    ('MSG76', 'RedUnderTextbox', 'Departure date must be in the future.'),
    ('MSG77', 'InLine', 'Only {Remaining_Slots} seats left for this tour. Please reduce passenger count.'),
    ('MSG78', 'RedUnderTextbox', 'Passenger full name and valid ID/Passport number are required.'),
    ('MSG79', 'ToastMessage', 'Booking created! Please complete payment within 15 minutes to secure your seats.'),
    ('MSG80', 'Alert', 'Your booking reservation has expired due to non-payment within 15 minutes. Seats released.'),
    ('MSG81', 'Modal', 'Are you sure you want to cancel booking #{Booking_ID}? Refund will follow cancellation policy.'),
    ('MSG82', 'ToastMessage', 'Booking #{Booking_ID} cancelled successfully.'),
    ('MSG83', 'InLine', 'This booking can no longer be cancelled under the applicable cancellation policy.'),
    ('MSG84', 'InLine', 'Access denied. You can only view and manage bookings for your own tours.'),
    ('MSG85', 'ToastMessage', 'Redirecting to secure VNPay payment gateway...'),
    ('MSG86', 'ToastMessage', 'Payment successful! Your booking is confirmed and e-tickets have been issued.'),
    ('MSG87', 'Alert', 'Payment was cancelled or failed. Please try again or choose another payment method.'),
    ('MSG88', 'InLine', 'This booking has already been paid. Duplicate payment blocked.'),
    ('MSG89', 'Alert', 'Payment gateway is taking longer than usual. Please check your banking app before retrying.'),
    ('MSG90', 'ToastMessage', 'Refund request of {Refund_Amount} VND submitted successfully. Processing time: 3-5 days.'),
    ('MSG91', 'ToastMessage', 'Refund of {Refund_Amount} VND successfully returned to original payment account.'),
    ('MSG92', 'InLine', 'Transaction rejected due to invalid payment amount verification.'),
    ('MSG93', 'ToastMessage', 'Your encrypted QR ticket is ready. Present this code at the tour gate.'),
    ('MSG94', 'ToastMessage', 'Check-in successful! Ticket verified for passenger: {Passenger_Name}.'),
    ('MSG95', 'Alert', 'Check-in failed: This QR ticket was already used at {Checkin_Time}.'),
    ('MSG96', 'Alert', 'Invalid QR code. Signature verification failed. Ticket is not genuine.'),
    ('MSG97', 'Alert', 'Check-in failed: This ticket belongs to a cancelled booking #{Booking_ID}.'),
    ('MSG98', 'InLine', 'This ticket is valid only on departure date: {Departure_Date}.'),
    ('MSG99', 'ToastMessage', 'Promotion voucher "{Voucher_Code}" created successfully.'),
    ('MSG100', 'ToastMessage', 'Voucher "{Voucher_Code}" applied! You saved {Discount_Amount} VND.'),
    ('MSG101', 'InLine', 'Invalid or expired voucher code. Please check code or minimum order condition.'),
    ('MSG102', 'InLine', 'Minimum order spend of {Min_Amount} VND required to use this voucher.'),
    ('MSG103', 'ToastMessage', 'Voucher removed from current order.'),
    ('MSG104', 'ToastMessage', 'Downloading offline trip package (itinerary, POIs, map tiles)...'),
    ('MSG105', 'ToastMessage', 'Trip package downloaded! Itinerary is now available offline without internet.'),
    ('MSG106', 'Alert', 'Download interrupted due to connection loss. Partial download discarded. Please retry.'),
    ('MSG107', 'Alert', 'Insufficient storage space. At least 150MB free space required for offline map data.'),
    ('MSG108', 'ToastMessage', 'Internet connection restored. {Count} offline check-ins and GPS logs synced to server.'),
    ('MSG109', 'ToastMessage', 'Tour completed! {Net_Amount} VND (after {Rate}% platform fee) released to Withdrawable Balance.'),
    ('MSG110', 'ToastMessage', 'Withdrawal request of {Payout_Amount} VND submitted. Admin processing in 24 hours.'),
    ('MSG111', 'InLine', 'Requested amount exceeds your available balance of {Available_Balance} VND.'),
    ('MSG112', 'ToastMessage', 'Payout of {Payout_Amount} VND has been transferred to bank account: {Bank_Account}.'),
    ('MSG113', 'InLine', 'Please configure your verified bank account details before requesting payout.'),
    ('MSG114', 'ToastMessage', 'Tour Operator "{Company_Name}" approved. Account activated.'),
    ('MSG115', 'Modal', 'Please enter specific rejection reason to send to applicant:'),
    ('MSG116', 'ToastMessage', 'Application rejected. Notification sent to operator.'),
    ('MSG117', 'ToastMessage', 'Algorithm parameters (buffer time, default travel speed, rerouting search radius, and weather thresholds) updated successfully.'),
    ('MSG118', 'RedUnderTextbox', 'Parameter value out of allowed range (e.g., buffer time must be 5-60 mins).'),
    ('MSG119', 'ToastMessage', 'System configuration change recorded in Audit Log.'),
    ('MSG120', 'ToastMessage', 'Thank you for your feedback! Your review has been published.'),
    ('MSG121', 'InLine', 'You can only review trips that have been completed.'),
    ('MSG122', 'InLine', 'You have already reviewed this trip.'),
    ('MSG123', 'RedUnderTextbox', 'Review comment cannot exceed 500 characters.'),
    ('MSG124', 'ToastMessage', 'Review removed successfully.'),
    ('MSG125', 'InLine', 'Your session has expired. Please sign in again to continue.'),
    ('MSG126', 'InLine', 'You do not have permission to access this function.'),
    ('MSG127', 'Alert', 'TripMate is temporarily unable to process your request. Please check your connection and try again.'),
    ('MSG128', 'InLine', 'No records found matching your criteria.'),
    ('MSG129', 'ToastMessage', 'Operation completed successfully.'),
    ('MSG130', 'Modal', 'Are you sure you want to continue? This action may not be reversible.');
GO

-- Direct Messenger MVP schema (DM only).
-- Approved direct 1:1 Messenger MVP. No runtime data or seed rows.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lockResult int;
EXEC @lockResult = sys.sp_getapplock @Resource = N'TripMate.DirectChat.Schema',
    @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 30000;
IF @lockResult < 0 THROW 51000, 'Cannot acquire direct chat schema lock.', 1;
IF SCHEMA_ID(N'social') IS NULL EXEC(N'CREATE SCHEMA social');

IF OBJECT_ID(N'social.DirectConversations', N'U') IS NULL
BEGIN
    CREATE TABLE social.DirectConversations (
        conversation_id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_DirectConversations PRIMARY KEY,
        lower_user_id bigint NOT NULL,
        upper_user_id bigint NOT NULL,
        created_at datetime2(7) NOT NULL,
        lower_read_through_message_id bigint NOT NULL CONSTRAINT DF_DirectConversations_LowerRead DEFAULT (0),
        upper_read_through_message_id bigint NOT NULL CONSTRAINT DF_DirectConversations_UpperRead DEFAULT (0),
        CONSTRAINT CK_DirectConversations_OrderedPair CHECK (lower_user_id < upper_user_id),
        CONSTRAINT CK_DirectConversations_ReadCursors CHECK (lower_read_through_message_id >= 0 AND upper_read_through_message_id >= 0),
        CONSTRAINT FK_DirectConversations_LowerUser FOREIGN KEY (lower_user_id) REFERENCES dbo.Users(user_id),
        CONSTRAINT FK_DirectConversations_UpperUser FOREIGN KEY (upper_user_id) REFERENCES dbo.Users(user_id)
    );
END;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'social.DirectConversations') AND name = N'UX_DirectConversations_Pair')
    CREATE UNIQUE INDEX UX_DirectConversations_Pair ON social.DirectConversations(lower_user_id, upper_user_id);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'social.DirectConversations') AND name = N'IX_DirectConversations_Upper')
    CREATE INDEX IX_DirectConversations_Upper ON social.DirectConversations(upper_user_id, conversation_id);

IF OBJECT_ID(N'social.DirectMessages', N'U') IS NULL
BEGIN
    CREATE TABLE social.DirectMessages (
        message_id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_DirectMessages PRIMARY KEY,
        conversation_id bigint NOT NULL,
        sender_user_id bigint NOT NULL,
        content nvarchar(4000) NOT NULL,
        client_message_id uniqueidentifier NOT NULL,
        created_at datetime2(7) NOT NULL,
        CONSTRAINT CK_DirectMessages_Content CHECK (LEN(LTRIM(RTRIM(content))) >= 1),
        CONSTRAINT CK_DirectMessages_ClientKey CHECK (client_message_id <> '00000000-0000-0000-0000-000000000000'),
        CONSTRAINT FK_DirectMessages_Conversation FOREIGN KEY (conversation_id) REFERENCES social.DirectConversations(conversation_id) ON DELETE CASCADE,
        CONSTRAINT FK_DirectMessages_Sender FOREIGN KEY (sender_user_id) REFERENCES dbo.Users(user_id)
    );
END;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'social.DirectMessages') AND name = N'UX_DirectMessages_ClientKey')
    CREATE UNIQUE INDEX UX_DirectMessages_ClientKey ON social.DirectMessages(conversation_id, sender_user_id, client_message_id);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'social.DirectMessages') AND name = N'IX_DirectMessages_History')
    CREATE INDEX IX_DirectMessages_History ON social.DirectMessages(conversation_id, message_id);
COMMIT TRANSACTION;
GO

GO
-- Real group chat schema: canonical parity with upgrade scripts.
/* Travel Group Chat & Interaction Hub Migration: Messages, Read Receipts, Roll Call, Split Bill Payments, Poll Votes */
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'social.GroupMessages', N'U') IS NULL
BEGIN
    CREATE TABLE social.GroupMessages (
        message_id BIGINT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_GroupMessages PRIMARY KEY,
        group_id BIGINT NOT NULL,
        sender_user_id BIGINT NOT NULL,
        message_type VARCHAR(20) NOT NULL,
        content NVARCHAR(MAX) NOT NULL,
        metadata_json NVARCHAR(MAX) NULL,
        created_at DATETIME2 NOT NULL
            CONSTRAINT DF_GroupMessages_CreatedAt DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT CK_GroupMessages_Type
            CHECK (message_type IN ('text', 'broadcast', 'roll_call', 'split_bill', 'poll')),
        CONSTRAINT FK_GroupMessages_Group
            FOREIGN KEY (group_id) REFERENCES social.TravelGroups(group_id) ON DELETE CASCADE,
        CONSTRAINT FK_GroupMessages_Sender
            FOREIGN KEY (sender_user_id) REFERENCES dbo.Users(user_id)
    );

    CREATE NONCLUSTERED INDEX IX_GroupMessages_GroupId_CreatedAt
        ON social.GroupMessages (group_id, created_at DESC)
        INCLUDE (sender_user_id, message_type);
END;

IF OBJECT_ID(N'social.GroupMessageReadReceipts', N'U') IS NULL
BEGIN
    CREATE TABLE social.GroupMessageReadReceipts (
        receipt_id BIGINT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_GroupMessageReadReceipts PRIMARY KEY,
        message_id BIGINT NOT NULL,
        user_id BIGINT NOT NULL,
        read_at DATETIME2 NOT NULL
            CONSTRAINT DF_GroupMessageReadReceipts_ReadAt DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT UQ_GroupMessageReadReceipts_MessageUser
            UNIQUE (message_id, user_id),
        CONSTRAINT FK_GroupMessageReadReceipts_Message
            FOREIGN KEY (message_id) REFERENCES social.GroupMessages(message_id) ON DELETE CASCADE,
        CONSTRAINT FK_GroupMessageReadReceipts_User
            FOREIGN KEY (user_id) REFERENCES dbo.Users(user_id)
    );
END;

IF OBJECT_ID(N'social.GroupRollCallCheckins', N'U') IS NULL
BEGIN
    CREATE TABLE social.GroupRollCallCheckins (
        checkin_id BIGINT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_GroupRollCallCheckins PRIMARY KEY,
        message_id BIGINT NOT NULL,
        user_id BIGINT NOT NULL,
        checked_in_at DATETIME2 NOT NULL
            CONSTRAINT DF_GroupRollCallCheckins_CheckedInAt DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT UQ_GroupRollCallCheckins_MessageUser
            UNIQUE (message_id, user_id),
        CONSTRAINT FK_GroupRollCallCheckins_Message
            FOREIGN KEY (message_id) REFERENCES social.GroupMessages(message_id) ON DELETE CASCADE,
        CONSTRAINT FK_GroupRollCallCheckins_User
            FOREIGN KEY (user_id) REFERENCES dbo.Users(user_id)
    );
END;

IF OBJECT_ID(N'social.GroupSplitBillPayments', N'U') IS NULL
BEGIN
    CREATE TABLE social.GroupSplitBillPayments (
        payment_id BIGINT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_GroupSplitBillPayments PRIMARY KEY,
        message_id BIGINT NOT NULL,
        user_id BIGINT NOT NULL,
        is_paid BIT NOT NULL
            CONSTRAINT DF_GroupSplitBillPayments_IsPaid DEFAULT (0),
        paid_at DATETIME2 NULL,
        CONSTRAINT UQ_GroupSplitBillPayments_MessageUser
            UNIQUE (message_id, user_id),
        CONSTRAINT FK_GroupSplitBillPayments_Message
            FOREIGN KEY (message_id) REFERENCES social.GroupMessages(message_id) ON DELETE CASCADE,
        CONSTRAINT FK_GroupSplitBillPayments_User
            FOREIGN KEY (user_id) REFERENCES dbo.Users(user_id)
    );
END;

IF OBJECT_ID(N'social.GroupPollVotes', N'U') IS NULL
BEGIN
    CREATE TABLE social.GroupPollVotes (
        vote_id BIGINT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_GroupPollVotes PRIMARY KEY,
        message_id BIGINT NOT NULL,
        option_index INT NOT NULL,
        user_id BIGINT NOT NULL,
        voted_at DATETIME2 NOT NULL
            CONSTRAINT DF_GroupPollVotes_VotedAt DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT CK_GroupPollVotes_OptionIndex
            CHECK (option_index >= 0 AND option_index <= 5),
        CONSTRAINT UQ_GroupPollVotes_MessageUser
            UNIQUE (message_id, user_id),
        CONSTRAINT FK_GroupPollVotes_Message
            FOREIGN KEY (message_id) REFERENCES social.GroupMessages(message_id) ON DELETE CASCADE,
        CONSTRAINT FK_GroupPollVotes_User
            FOREIGN KEY (user_id) REFERENCES dbo.Users(user_id)
    );
END;

COMMIT TRANSACTION;

GO
-- Requires the existing travel group chat migration. No runtime data changes.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH(N'social.GroupMessages', N'client_message_id') IS NULL
    ALTER TABLE social.GroupMessages ADD client_message_id uniqueidentifier NULL;
-- Dynamic SQL allows this script to add the column and index in the same batch.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'social.GroupMessages')
    AND name = N'UX_GroupMessages_ClientMessageId')
    EXEC(N'CREATE UNIQUE INDEX UX_GroupMessages_ClientMessageId
        ON social.GroupMessages(group_id, sender_user_id, client_message_id)
        WHERE client_message_id IS NOT NULL');
IF COL_LENGTH(N'social.GroupMembers', N'last_read_chat_message_id') IS NULL
    ALTER TABLE social.GroupMembers ADD last_read_chat_message_id bigint NULL;
COMMIT TRANSACTION;

GO

-- Messenger friendship persistence. No seed data or chat access changes.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lockResult int;
EXEC @lockResult = sys.sp_getapplock @Resource = N'TripMate.Friendships.Schema',
    @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 30000;
IF @lockResult < 0 THROW 51000, 'Cannot acquire friendship schema lock.', 1;
IF SCHEMA_ID(N'social') IS NULL EXEC(N'CREATE SCHEMA social');

IF OBJECT_ID(N'social.Friendships', N'U') IS NULL
BEGIN
    CREATE TABLE social.Friendships (
        friendship_id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_Friendships PRIMARY KEY,
        lower_user_id bigint NOT NULL,
        upper_user_id bigint NOT NULL,
        requested_by_user_id bigint NOT NULL,
        status nvarchar(16) NOT NULL,
        created_at datetime2(7) NOT NULL,
        CONSTRAINT CK_Friendships_OrderedPair CHECK (lower_user_id < upper_user_id),
        CONSTRAINT CK_Friendships_Requester CHECK (requested_by_user_id IN (lower_user_id, upper_user_id)),
        CONSTRAINT CK_Friendships_Status CHECK (status IN ('Pending', 'Accepted')),
        CONSTRAINT FK_Friendships_LowerUser FOREIGN KEY (lower_user_id) REFERENCES dbo.Users(user_id),
        CONSTRAINT FK_Friendships_UpperUser FOREIGN KEY (upper_user_id) REFERENCES dbo.Users(user_id)
    );
END;
-- Fail explicitly on incompatible historical objects rather than accepting names as proof of parity.
IF EXISTS (
    SELECT 1
    FROM (VALUES
        (N'friendship_id', N'bigint', 8), (N'lower_user_id', N'bigint', 8),
        (N'upper_user_id', N'bigint', 8), (N'requested_by_user_id', N'bigint', 8),
        (N'status', N'nvarchar', 32), (N'created_at', N'datetime2', 8)
    ) expected(column_name, type_name, byte_length)
    LEFT JOIN sys.columns c ON c.object_id = OBJECT_ID(N'social.Friendships') AND c.name = expected.column_name
    WHERE c.column_id IS NULL OR TYPE_NAME(c.user_type_id) <> expected.type_name
        OR c.max_length <> expected.byte_length OR c.is_nullable <> 0
        OR (c.name = N'created_at' AND c.scale <> 7)
        OR (c.name = N'friendship_id' AND c.is_identity <> 1)
)
    THROW 51001, 'Existing social.Friendships columns are incompatible.', 1;

IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'social.Friendships') AND name = N'UX_Friendships_Pair')
    AND NOT EXISTS (
        SELECT 1 FROM sys.indexes i
        WHERE i.object_id = OBJECT_ID(N'social.Friendships') AND i.name = N'UX_Friendships_Pair'
            AND i.is_unique = 1 AND i.has_filter = 0 AND i.is_disabled = 0 AND i.is_hypothetical = 0
            AND (SELECT COUNT(*) FROM sys.index_columns ic
                WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal > 0) = 2
            AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c
                ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal = 1 AND c.name = N'lower_user_id')
            AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c
                ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal = 2 AND c.name = N'upper_user_id')
    )
    THROW 51002, 'Existing UX_Friendships_Pair must be enabled, unique, unfiltered and keyed by lower_user_id, upper_user_id.', 1;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'social.Friendships') AND name = N'UX_Friendships_Pair')
    CREATE UNIQUE INDEX UX_Friendships_Pair ON social.Friendships(lower_user_id, upper_user_id);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'social.Friendships') AND name = N'IX_Friendships_Upper')
    CREATE INDEX IX_Friendships_Upper ON social.Friendships(upper_user_id, lower_user_id);
COMMIT TRANSACTION;
GO

-- Independent chat groups. Travel group tables and contracts are unchanged.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lockResult int;
EXEC @lockResult = sys.sp_getapplock @Resource = N'TripMate.ChatGroups.Schema',
    @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 30000;
IF @lockResult < 0 THROW 51000, 'Cannot acquire chat group schema lock.', 1;
IF SCHEMA_ID(N'social') IS NULL EXEC(N'CREATE SCHEMA social');
IF OBJECT_ID(N'social.ChatGroups', N'U') IS NULL
BEGIN
    CREATE TABLE social.ChatGroups (
        group_id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_ChatGroups PRIMARY KEY,
        group_name nvarchar(100) NOT NULL,
        avatar_url nvarchar(500) NULL,
        host_user_id bigint NOT NULL,
        client_request_id uniqueidentifier NOT NULL,
        created_at datetime2(7) NOT NULL,
        CONSTRAINT CK_ChatGroups_Name CHECK (LEN(LTRIM(RTRIM(group_name))) BETWEEN 1 AND 100),
        CONSTRAINT CK_ChatGroups_ClientKey CHECK (client_request_id <> '00000000-0000-0000-0000-000000000000'),
        CONSTRAINT FK_ChatGroups_Host FOREIGN KEY (host_user_id) REFERENCES dbo.Users(user_id)
    );
END;
IF OBJECT_ID(N'social.ChatGroupMembers', N'U') IS NULL
BEGIN
    CREATE TABLE social.ChatGroupMembers (
        member_id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_ChatGroupMembers PRIMARY KEY,
        group_id bigint NOT NULL,
        user_id bigint NOT NULL,
        read_through_message_id bigint NOT NULL,
        CONSTRAINT CK_ChatGroupMembers_Read CHECK (read_through_message_id >= 0),
        CONSTRAINT FK_ChatGroupMembers_Group FOREIGN KEY (group_id) REFERENCES social.ChatGroups(group_id) ON DELETE CASCADE,
        CONSTRAINT FK_ChatGroupMembers_User FOREIGN KEY (user_id) REFERENCES dbo.Users(user_id)
    );
END;
IF OBJECT_ID(N'social.ChatGroupMessages', N'U') IS NULL
BEGIN
    CREATE TABLE social.ChatGroupMessages (
        message_id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_ChatGroupMessages PRIMARY KEY,
        group_id bigint NOT NULL,
        sender_user_id bigint NOT NULL,
        content nvarchar(4000) NOT NULL,
        client_message_id uniqueidentifier NOT NULL,
        created_at datetime2(7) NOT NULL,
        CONSTRAINT CK_ChatGroupMessages_Content CHECK (LEN(LTRIM(RTRIM(content))) BETWEEN 1 AND 4000),
        CONSTRAINT CK_ChatGroupMessages_ClientKey CHECK (client_message_id <> '00000000-0000-0000-0000-000000000000'),
        CONSTRAINT FK_ChatGroupMessages_Group FOREIGN KEY (group_id) REFERENCES social.ChatGroups(group_id) ON DELETE CASCADE,
        CONSTRAINT FK_ChatGroupMessages_Sender FOREIGN KEY (sender_user_id) REFERENCES dbo.Users(user_id)
    );
END;
IF EXISTS (
    SELECT 1 FROM (VALUES (N'group_id',N'bigint',8),
        (N'group_name',N'nvarchar',200),
        (N'host_user_id',N'bigint',8),
        (N'client_request_id',N'uniqueidentifier',16),
        (N'created_at',N'datetime2',8)) expected(column_name,type_name,byte_length)
    LEFT JOIN sys.columns c ON c.object_id = OBJECT_ID(N'social.ChatGroups') AND c.name = expected.column_name
    WHERE c.column_id IS NULL OR TYPE_NAME(c.user_type_id) <> expected.type_name
        OR c.max_length <> expected.byte_length OR c.is_nullable <> 0
        OR (c.name = N'created_at' AND c.scale <> 7)
        OR (c.name = N'group_id' AND c.is_identity <> 1)
) THROW 51001, 'Existing social.ChatGroups columns are incompatible.', 1;
IF EXISTS (
    SELECT 1 FROM (VALUES (N'member_id',N'bigint',8),
        (N'group_id',N'bigint',8),
        (N'user_id',N'bigint',8),
        (N'read_through_message_id',N'bigint',8)) expected(column_name,type_name,byte_length)
    LEFT JOIN sys.columns c ON c.object_id = OBJECT_ID(N'social.ChatGroupMembers') AND c.name = expected.column_name
    WHERE c.column_id IS NULL OR TYPE_NAME(c.user_type_id) <> expected.type_name
        OR c.max_length <> expected.byte_length OR c.is_nullable <> 0
        OR (c.name = N'created_at' AND c.scale <> 7)
        OR (c.name = N'member_id' AND c.is_identity <> 1)
) THROW 51001, 'Existing social.ChatGroupMembers columns are incompatible.', 1;
IF EXISTS (
    SELECT 1 FROM (VALUES (N'message_id',N'bigint',8),
        (N'group_id',N'bigint',8),
        (N'sender_user_id',N'bigint',8),
        (N'content',N'nvarchar',8000),
        (N'client_message_id',N'uniqueidentifier',16),
        (N'created_at',N'datetime2',8)) expected(column_name,type_name,byte_length)
    LEFT JOIN sys.columns c ON c.object_id = OBJECT_ID(N'social.ChatGroupMessages') AND c.name = expected.column_name
    WHERE c.column_id IS NULL OR TYPE_NAME(c.user_type_id) <> expected.type_name
        OR c.max_length <> expected.byte_length OR c.is_nullable <> 0
        OR (c.name = N'created_at' AND c.scale <> 7)
        OR (c.name = N'message_id' AND c.is_identity <> 1)
) THROW 51001, 'Existing social.ChatGroupMessages columns are incompatible.', 1;
IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'social.ChatGroups') AND name=N'UX_ChatGroups_ClientKey')
    AND NOT EXISTS (SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'social.ChatGroups') AND i.name=N'UX_ChatGroups_ClientKey'
        AND i.is_unique=1 AND i.has_filter=0 AND i.is_disabled=0 AND i.is_hypothetical=0
        AND (SELECT COUNT(*) FROM sys.index_columns ic WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)=2
        AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=1 AND c.name IN (N'host_user_id',N'created_by_user_id'))
        AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=2 AND c.name=N'client_request_id')) THROW 51002, 'Existing UX_ChatGroups_ClientKey is incompatible.', 1;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'social.ChatGroups') AND name=N'UX_ChatGroups_ClientKey')
    CREATE UNIQUE INDEX UX_ChatGroups_ClientKey ON social.ChatGroups(host_user_id, client_request_id);
IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'social.ChatGroupMembers') AND name=N'UX_ChatGroupMembers_Membership')
    AND NOT EXISTS (SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'social.ChatGroupMembers') AND i.name=N'UX_ChatGroupMembers_Membership'
        AND i.is_unique=1 AND i.has_filter=0 AND i.is_disabled=0 AND i.is_hypothetical=0
        AND (SELECT COUNT(*) FROM sys.index_columns ic WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)=2
        AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=1 AND c.name=N'group_id')
        AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=2 AND c.name=N'user_id')) THROW 51002, 'Existing UX_ChatGroupMembers_Membership is incompatible.', 1;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'social.ChatGroupMembers') AND name=N'UX_ChatGroupMembers_Membership')
    CREATE UNIQUE INDEX UX_ChatGroupMembers_Membership ON social.ChatGroupMembers(group_id, user_id);
IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'social.ChatGroupMembers') AND name=N'IX_ChatGroupMembers_User')
    AND NOT EXISTS (SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'social.ChatGroupMembers') AND i.name=N'IX_ChatGroupMembers_User'
        AND i.is_unique=0 AND i.has_filter=0 AND i.is_disabled=0 AND i.is_hypothetical=0
        AND (SELECT COUNT(*) FROM sys.index_columns ic WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)=2
        AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=1 AND c.name=N'user_id')
        AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=2 AND c.name=N'group_id')) THROW 51002, 'Existing IX_ChatGroupMembers_User is incompatible.', 1;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'social.ChatGroupMembers') AND name=N'IX_ChatGroupMembers_User')
    CREATE INDEX IX_ChatGroupMembers_User ON social.ChatGroupMembers(user_id, group_id);
IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'social.ChatGroupMessages') AND name=N'UX_ChatGroupMessages_ClientKey')
    AND NOT EXISTS (SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'social.ChatGroupMessages') AND i.name=N'UX_ChatGroupMessages_ClientKey'
        AND i.is_unique=1 AND i.has_filter=0 AND i.is_disabled=0 AND i.is_hypothetical=0
        AND (SELECT COUNT(*) FROM sys.index_columns ic WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)=3
        AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=1 AND c.name=N'group_id')
        AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=2 AND c.name=N'sender_user_id')
        AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=3 AND c.name=N'client_message_id')) THROW 51002, 'Existing UX_ChatGroupMessages_ClientKey is incompatible.', 1;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'social.ChatGroupMessages') AND name=N'UX_ChatGroupMessages_ClientKey')
    CREATE UNIQUE INDEX UX_ChatGroupMessages_ClientKey ON social.ChatGroupMessages(group_id, sender_user_id, client_message_id);
IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'social.ChatGroupMessages') AND name=N'IX_ChatGroupMessages_History')
    AND NOT EXISTS (SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'social.ChatGroupMessages') AND i.name=N'IX_ChatGroupMessages_History'
        AND i.is_unique=0 AND i.has_filter=0 AND i.is_disabled=0 AND i.is_hypothetical=0
        AND (SELECT COUNT(*) FROM sys.index_columns ic WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)=2
        AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=1 AND c.name=N'group_id')
        AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=2 AND c.name=N'message_id')) THROW 51002, 'Existing IX_ChatGroupMessages_History is incompatible.', 1;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'social.ChatGroupMessages') AND name=N'IX_ChatGroupMessages_History')
    CREATE INDEX IX_ChatGroupMessages_History ON social.ChatGroupMessages(group_id, message_id);
COMMIT TRANSACTION;
GO

-- Creator edits with optimistic interaction safety; additive to travel chat.
SET QUOTED_IDENTIFIER ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @result int;
EXEC @result=sys.sp_getapplock @Resource=N'TripMate.GroupCards.Schema',@LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=30000;
IF @result<0 THROW 51000,'Unable to lock group card schema.',1;
IF OBJECT_ID(N'social.GroupMessages',N'U') IS NULL THROW 51001,'Travel group chat must be installed first.',1;
IF COL_LENGTH(N'social.GroupMessages',N'revision') IS NULL EXEC(N'ALTER TABLE social.GroupMessages ADD revision bigint NOT NULL CONSTRAINT DF_GroupMessages_Revision DEFAULT(0)');
IF COL_LENGTH(N'social.GroupMessages',N'interaction_revision') IS NULL EXEC(N'ALTER TABLE social.GroupMessages ADD interaction_revision bigint NOT NULL CONSTRAINT DF_GroupMessages_InteractionRevision DEFAULT(0)');
IF COL_LENGTH(N'social.GroupMessages',N'edited_at') IS NULL EXEC(N'ALTER TABLE social.GroupMessages ADD edited_at datetime2(7) NULL');
IF COL_LENGTH(N'social.GroupMessages',N'financially_confirmed') IS NULL EXEC(N'ALTER TABLE social.GroupMessages ADD financially_confirmed bit NOT NULL CONSTRAINT DF_GroupMessages_FinanciallyConfirmed DEFAULT(0)');
IF COL_LENGTH(N'social.GroupMessages',N'original_content') IS NULL EXEC(N'ALTER TABLE social.GroupMessages ADD original_content nvarchar(max) NULL');
IF COL_LENGTH(N'social.GroupMessages',N'original_metadata_json') IS NULL EXEC(N'ALTER TABLE social.GroupMessages ADD original_metadata_json nvarchar(max) NULL');
-- Backfill original payload only once. Old paid records are conservatively immutable.
EXEC(N'UPDATE m SET original_content=m.content,original_metadata_json=m.metadata_json,
 financially_confirmed=CASE WHEN EXISTS(SELECT 1 FROM social.GroupSplitBillPayments p WHERE p.message_id=m.message_id AND p.is_paid=1) THEN 1 ELSE m.financially_confirmed END
 FROM social.GroupMessages m WHERE original_content IS NULL');
IF OBJECT_ID(N'social.GroupMessageEditOperations',N'U') IS NULL
BEGIN
 CREATE TABLE social.GroupMessageEditOperations(
  operation_id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_GroupMessageEditOperations PRIMARY KEY,
  message_id bigint NOT NULL,
  actor_id bigint NOT NULL,
  client_request_id uniqueidentifier NOT NULL,
  expected_revision bigint NOT NULL,
  content nvarchar(4000) NOT NULL,
  metadata_json nvarchar(max) NULL,
  CONSTRAINT FK_GroupMessageEditOperations_Message FOREIGN KEY(message_id) REFERENCES social.GroupMessages(message_id) ON DELETE CASCADE,
  CONSTRAINT FK_GroupMessageEditOperations_Actor FOREIGN KEY(actor_id) REFERENCES dbo.Users(user_id),
  CONSTRAINT CK_GroupMessageEditOperations_Revision CHECK(expected_revision>=0),
  CONSTRAINT CK_GroupMessageEditOperations_ClientKey CHECK(client_request_id<>'00000000-0000-0000-0000-000000000000')
 );
END;
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'social.GroupMessageEditOperations') AND name=N'UX_GroupMessageEditOperations_ClientKey')
 CREATE UNIQUE INDEX UX_GroupMessageEditOperations_ClientKey ON social.GroupMessageEditOperations(message_id,actor_id,client_request_id);
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'social.GroupMessages') AND name=N'IX_GroupMessages_Important')
 CREATE INDEX IX_GroupMessages_Important ON social.GroupMessages(group_id,message_type,message_id);
IF EXISTS(SELECT 1 FROM (VALUES (N'revision',N'bigint',8,0),(N'interaction_revision',N'bigint',8,0),(N'edited_at',N'datetime2',8,1),(N'financially_confirmed',N'bit',1,0),(N'original_content',N'nvarchar',-1,1),(N'original_metadata_json',N'nvarchar',-1,1)) expected(col,type_name,byte_length,nullable)
 LEFT JOIN sys.columns c ON c.object_id=OBJECT_ID(N'social.GroupMessages') AND c.name=expected.col
 WHERE c.column_id IS NULL OR TYPE_NAME(c.user_type_id)<>expected.type_name OR c.max_length<>expected.byte_length OR c.is_nullable<>expected.nullable
 OR(c.name=N'edited_at' AND c.scale<>7)) THROW 51002,'Incompatible social.GroupMessages columns.',1;
IF EXISTS(SELECT 1 FROM (VALUES (N'operation_id',N'bigint',8,0),(N'message_id',N'bigint',8,0),(N'actor_id',N'bigint',8,0),(N'client_request_id',N'uniqueidentifier',16,0),(N'expected_revision',N'bigint',8,0),(N'content',N'nvarchar',8000,0),(N'metadata_json',N'nvarchar',-1,1)) expected(col,type_name,byte_length,nullable)
 LEFT JOIN sys.columns c ON c.object_id=OBJECT_ID(N'social.GroupMessageEditOperations') AND c.name=expected.col
 WHERE c.column_id IS NULL OR TYPE_NAME(c.user_type_id)<>expected.type_name OR c.max_length<>expected.byte_length OR c.is_nullable<>expected.nullable
 OR(c.name=N'edited_at' AND c.scale<>7)) THROW 51002,'Incompatible social.GroupMessageEditOperations columns.',1;
IF NOT EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'social.GroupMessageEditOperations') AND i.name=N'UX_GroupMessageEditOperations_ClientKey'
 AND i.is_unique=1 AND i.is_disabled=0 AND i.has_filter=0
 AND(SELECT COUNT(*) FROM sys.index_columns ic WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)=3
 AND EXISTS(SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=1 AND c.name=N'message_id')
 AND EXISTS(SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=2 AND c.name=N'actor_id')
 AND EXISTS(SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=3 AND c.name=N'client_request_id'))
 THROW 51003,'Incompatible edit idempotency index.',1;
COMMIT;
GO

-- Readonly itinerary snapshot shares (2026-11-28).
-- Immutable server snapshots. No new message type or cascade to mutable itinerary data.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lockResult int;
EXEC @lockResult = sys.sp_getapplock @Resource = N'TripMate.ItineraryShares.Schema',
    @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 30000;
IF @lockResult < 0 THROW 51000, 'Cannot acquire itinerary share schema lock.', 1;
IF SCHEMA_ID(N'social') IS NULL EXEC(N'CREATE SCHEMA social');
IF OBJECT_ID(N'social.ItineraryShares', N'U') IS NULL
BEGIN
    CREATE TABLE social.ItineraryShares (
        share_id uniqueidentifier NOT NULL CONSTRAINT PK_ItineraryShares PRIMARY KEY,
        actor_id bigint NOT NULL,
        client_request_id uniqueidentifier NOT NULL,
        itinerary_id bigint NOT NULL,
        conversation_kind varchar(12) NOT NULL,
        conversation_id bigint NOT NULL,
        message_id bigint NOT NULL,
        title nvarchar(200) NOT NULL,
        shared_at datetime2(7) NOT NULL,
        itinerary_version int NOT NULL,
        items_json nvarchar(max) NOT NULL,
        CONSTRAINT CK_ItineraryShares_Ids CHECK (actor_id > 0 AND itinerary_id > 0 AND conversation_id > 0 AND message_id > 0 AND itinerary_version > 0),
        CONSTRAINT CK_ItineraryShares_Kind CHECK (conversation_kind COLLATE Latin1_General_100_BIN2 IN ('travel_group','chat_group','direct')),
        CONSTRAINT CK_ItineraryShares_Guids CHECK (share_id <> '00000000-0000-0000-0000-000000000000' AND client_request_id <> '00000000-0000-0000-0000-000000000000'),
        CONSTRAINT CK_ItineraryShares_Title CHECK (LEN(LTRIM(RTRIM(title))) > 0),
        CONSTRAINT CK_ItineraryShares_Items CHECK (ISJSON(items_json) = 1 AND LEFT(LTRIM(items_json),1) = '[')
    );
END;
IF EXISTS (
    SELECT 1 FROM (VALUES
        (N'share_id',N'uniqueidentifier',16),(N'actor_id',N'bigint',8),
        (N'client_request_id',N'uniqueidentifier',16),(N'itinerary_id',N'bigint',8),
        (N'conversation_kind',N'varchar',12),(N'conversation_id',N'bigint',8),
        (N'message_id',N'bigint',8),(N'title',N'nvarchar',400),
        (N'shared_at',N'datetime2',8),(N'itinerary_version',N'int',4),(N'items_json',N'nvarchar',-1)
    ) expected(col,type_name,byte_length)
    LEFT JOIN sys.columns c ON c.object_id=OBJECT_ID(N'social.ItineraryShares') AND c.name=expected.col
    WHERE c.column_id IS NULL OR TYPE_NAME(c.user_type_id)<>expected.type_name
        OR c.max_length<>expected.byte_length OR c.is_nullable<>0 OR (c.name=N'shared_at' AND c.scale<>7)
) THROW 51002, 'Incompatible social.ItineraryShares columns.', 1;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'social.ItineraryShares') AND name=N'UX_ItineraryShares_ActorClientRequest')
    CREATE UNIQUE INDEX UX_ItineraryShares_ActorClientRequest ON social.ItineraryShares(actor_id,client_request_id);
IF NOT EXISTS (
    SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'social.ItineraryShares')
        AND i.name=N'UX_ItineraryShares_ActorClientRequest' AND i.is_unique=1 AND i.is_disabled=0 AND i.has_filter=0
        AND (SELECT COUNT(*) FROM sys.index_columns ic WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)=2
        AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
            WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=1 AND c.name=N'actor_id')
        AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
            WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=2 AND c.name=N'client_request_id')
) THROW 51003, 'Incompatible itinerary share retry index.', 1;
EXEC(N'CREATE OR ALTER TRIGGER social.TR_ItineraryShares_Immutable ON social.ItineraryShares
INSTEAD OF UPDATE AS
BEGIN
    SET NOCOUNT ON;
    THROW 51004, ''Itinerary share snapshots cannot be updated.'', 1;
END;');
COMMIT;
GO

-- Independent chat leave. Apply after 20261127_add_chat_groups.sql, before deploying host transfers.
-- Creator and original selection are backfilled once, before any host or member mutation.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @leaveSchemaLock int;
EXEC @leaveSchemaLock = sys.sp_getapplock @Resource = N'TripMate.ChatGroups.Schema',
    @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 30000;
IF @leaveSchemaLock < 0 THROW 51000, 'Cannot acquire chat group schema lock.', 1;
IF OBJECT_ID(N'social.ChatGroups', N'U') IS NULL
    THROW 51001, 'Apply the independent chat groups schema first.', 1;
IF COL_LENGTH(N'social.ChatGroups', N'created_by_user_id') IS NULL
    ALTER TABLE social.ChatGroups ADD created_by_user_id bigint NULL;
IF COL_LENGTH(N'social.ChatGroups', N'initial_member_user_ids') IS NULL
    ALTER TABLE social.ChatGroups ADD initial_member_user_ids nvarchar(1100) NULL;
EXEC(N'
    UPDATE g WITH (TABLOCKX, HOLDLOCK) SET created_by_user_id = host_user_id
    FROM social.ChatGroups g WHERE created_by_user_id IS NULL;
    UPDATE g SET initial_member_user_ids = members.ids
    FROM social.ChatGroups g
    CROSS APPLY (SELECT STRING_AGG(CONVERT(nvarchar(max), m.user_id), N'','')
        WITHIN GROUP (ORDER BY m.user_id) AS ids FROM social.ChatGroupMembers m WHERE m.group_id = g.group_id) members
    WHERE g.initial_member_user_ids IS NULL;
    IF EXISTS (SELECT 1 FROM social.ChatGroups WHERE created_by_user_id IS NULL OR initial_member_user_ids IS NULL)
        THROW 51001, ''Cannot backfill immutable chat group creation data.'', 1;
    ALTER TABLE social.ChatGroups ALTER COLUMN created_by_user_id bigint NOT NULL;
    ALTER TABLE social.ChatGroups ALTER COLUMN initial_member_user_ids nvarchar(1100) NOT NULL;
');
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id=OBJECT_ID(N'social.ChatGroups') AND name=N'FK_ChatGroups_Creator')
    EXEC(N'ALTER TABLE social.ChatGroups ADD CONSTRAINT FK_ChatGroups_Creator FOREIGN KEY (created_by_user_id) REFERENCES dbo.Users(user_id)');
-- Accept only the known legacy/current key shape; fail rather than silently replacing unrelated DDL.
IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'social.ChatGroups') AND name=N'UX_ChatGroups_ClientKey')
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM sys.indexes i
        WHERE i.object_id=OBJECT_ID(N'social.ChatGroups') AND i.name=N'UX_ChatGroups_ClientKey'
            AND i.is_unique=1 AND i.has_filter=0 AND i.is_disabled=0
            AND (SELECT COUNT(*) FROM sys.index_columns ic WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)=2
            AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
                WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=1 AND c.name IN (N'host_user_id',N'created_by_user_id'))
            AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
                WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=2 AND c.name=N'client_request_id'))
        THROW 51002, 'Existing chat creation index is incompatible.', 1;
    IF EXISTS (SELECT 1 FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
        JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
        WHERE i.object_id=OBJECT_ID(N'social.ChatGroups') AND i.name=N'UX_ChatGroups_ClientKey'
            AND ic.key_ordinal=1 AND c.name=N'host_user_id')
        DROP INDEX UX_ChatGroups_ClientKey ON social.ChatGroups;
END;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'social.ChatGroups') AND name=N'UX_ChatGroups_ClientKey')
    EXEC(N'CREATE UNIQUE INDEX UX_ChatGroups_ClientKey ON social.ChatGroups(created_by_user_id,client_request_id)');
IF OBJECT_ID(N'social.ChatGroupLeaveOperations', N'U') IS NULL
BEGIN
    CREATE TABLE social.ChatGroupLeaveOperations (
        operation_id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_ChatGroupLeaveOperations PRIMARY KEY,
        group_id bigint NOT NULL,
        actor_id bigint NOT NULL,
        client_request_id uniqueidentifier NOT NULL,
        replacement_host_user_id bigint NULL,
        new_host_user_id bigint NOT NULL,
        left_at_utc datetime2(7) NOT NULL,
        CONSTRAINT CK_ChatGroupLeaveOperations_Key CHECK (client_request_id <> '00000000-0000-0000-0000-000000000000'),
        CONSTRAINT CK_ChatGroupLeaveOperations_Host CHECK (new_host_user_id <> actor_id
            AND (replacement_host_user_id IS NULL OR replacement_host_user_id = new_host_user_id)),
        CONSTRAINT FK_ChatGroupLeaveOperations_Group FOREIGN KEY (group_id) REFERENCES social.ChatGroups(group_id),
        CONSTRAINT FK_ChatGroupLeaveOperations_Actor FOREIGN KEY (actor_id) REFERENCES dbo.Users(user_id),
        CONSTRAINT FK_ChatGroupLeaveOperations_Host FOREIGN KEY (new_host_user_id) REFERENCES dbo.Users(user_id),
        CONSTRAINT FK_ChatGroupLeaveOperations_Replacement FOREIGN KEY (replacement_host_user_id) REFERENCES dbo.Users(user_id)
    );
END;
IF EXISTS (
    SELECT 1 FROM (VALUES
        (N'operation_id',N'bigint',8,0),(N'group_id',N'bigint',8,0),
        (N'actor_id',N'bigint',8,0),(N'client_request_id',N'uniqueidentifier',16,0),
        (N'replacement_host_user_id',N'bigint',8,1),(N'new_host_user_id',N'bigint',8,0),
        (N'left_at_utc',N'datetime2',8,0)) expected(column_name,type_name,byte_length,nullable)
    LEFT JOIN sys.columns c ON c.object_id=OBJECT_ID(N'social.ChatGroupLeaveOperations') AND c.name=expected.column_name
    WHERE c.column_id IS NULL OR TYPE_NAME(c.user_type_id)<>expected.type_name OR c.max_length<>expected.byte_length
        OR c.is_nullable<>expected.nullable OR (c.name=N'left_at_utc' AND c.scale<>7)
        OR (c.name=N'operation_id' AND c.is_identity<>1)
) THROW 51001, 'Existing chat leave receipt schema is incompatible.', 1;
IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'social.ChatGroupLeaveOperations') AND name=N'UX_ChatGroupLeaveOperations_ClientKey')
    AND NOT EXISTS (
        SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'social.ChatGroupLeaveOperations') AND i.name=N'UX_ChatGroupLeaveOperations_ClientKey'
        AND i.is_unique=1 AND i.has_filter=0 AND i.is_disabled=0 AND i.is_hypothetical=0
        AND (SELECT COUNT(*) FROM sys.index_columns ic WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)=3
        AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
            WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=1 AND c.name=N'group_id')
        AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
            WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=2 AND c.name=N'actor_id')
        AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
            WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=3 AND c.name=N'client_request_id'))
    THROW 51002, 'Existing chat leave receipt index is incompatible.', 1;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'social.ChatGroupLeaveOperations') AND name=N'UX_ChatGroupLeaveOperations_ClientKey')
    CREATE UNIQUE INDEX UX_ChatGroupLeaveOperations_ClientKey ON social.ChatGroupLeaveOperations(group_id,actor_id,client_request_id);
COMMIT TRANSACTION;
GO

-- Independent chat host management. Apply after chat-group creation/leave migrations.
-- Backfill creation names before enabling rename; retain all memberships and messages.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @managementSchemaLock int;
EXEC @managementSchemaLock = sys.sp_getapplock @Resource = N'TripMate.ChatGroups.Schema',
    @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 30000;
IF @managementSchemaLock < 0 THROW 51000, 'Cannot acquire chat group management schema lock.', 1;
IF OBJECT_ID(N'social.ChatGroups', N'U') IS NULL
    THROW 51001, 'Apply the chat group creation migration first.', 1;
IF COL_LENGTH(N'social.ChatGroups', N'initial_group_name') IS NULL
    ALTER TABLE social.ChatGroups ADD initial_group_name nvarchar(100) NULL;
IF COL_LENGTH(N'social.ChatGroups', N'is_closed') IS NULL
    ALTER TABLE social.ChatGroups ADD is_closed bit NOT NULL
        CONSTRAINT DF_ChatGroups_IsClosed DEFAULT (0) WITH VALUES;
IF EXISTS (
    SELECT 1 FROM (VALUES (N'initial_group_name',N'nvarchar',200),
        (N'is_closed',N'bit',1)) expected(column_name,type_name,byte_length)
    LEFT JOIN sys.columns c ON c.object_id=OBJECT_ID(N'social.ChatGroups') AND c.name=expected.column_name
    WHERE c.column_id IS NULL OR TYPE_NAME(c.user_type_id)<>expected.type_name
        OR c.max_length<>expected.byte_length OR c.is_computed<>0
        OR (c.name=N'is_closed' AND c.is_nullable<>0)
) THROW 51001, 'Existing chat group management columns are incompatible.', 1;
-- Dynamic batch resolves columns added above even on the first application.
EXEC(N'
    UPDATE social.ChatGroups SET initial_group_name = group_name WHERE initial_group_name IS NULL;
    IF EXISTS (SELECT 1 FROM social.ChatGroups WHERE initial_group_name IS NULL
        OR LEN(LTRIM(RTRIM(initial_group_name))) NOT BETWEEN 1 AND 100)
        THROW 51001, ''Cannot backfill a valid original chat group name.'', 1;
    ALTER TABLE social.ChatGroups ALTER COLUMN initial_group_name nvarchar(100) NOT NULL;
');
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
    WHERE parent_object_id=OBJECT_ID(N'social.ChatGroups') AND name=N'CK_ChatGroups_InitialName')
    EXEC(N'ALTER TABLE social.ChatGroups WITH CHECK ADD CONSTRAINT CK_ChatGroups_InitialName
        CHECK (LEN(LTRIM(RTRIM(initial_group_name))) BETWEEN 1 AND 100)');
IF NOT EXISTS (SELECT 1 FROM sys.default_constraints d JOIN sys.columns c
    ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id
    WHERE d.parent_object_id=OBJECT_ID(N'social.ChatGroups') AND c.name=N'is_closed')
    EXEC(N'ALTER TABLE social.ChatGroups ADD CONSTRAINT DF_ChatGroups_IsClosed DEFAULT (0) FOR is_closed');
IF EXISTS (SELECT 1 FROM sys.default_constraints d JOIN sys.columns c
    ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id
    WHERE d.parent_object_id=OBJECT_ID(N'social.ChatGroups') AND c.name=N'is_closed'
        AND REPLACE(REPLACE(REPLACE(d.definition,N'(',N''),N')',N''),N' ',N'') <> N'0')
    THROW 51001, 'Existing chat group closed default is incompatible.', 1;
COMMIT TRANSACTION;
GO
