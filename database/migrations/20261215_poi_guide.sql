SET XACT_ABORT ON;
BEGIN TRANSACTION;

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

COMMIT TRANSACTION;
GO
