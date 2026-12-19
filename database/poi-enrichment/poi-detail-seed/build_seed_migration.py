"""POI-DETAIL-SEED: build the SQL migration, its rollback and generated/guides.json from the reviewed data.

    python -B build_seed_migration.py           # write the three generated files
    python -B build_seed_migration.py --check   # exit 1 when a generated file is stale or the data is invalid

Inputs (this folder): curated.json (25 POIs with sources), category-tips.json, snapshot/<production id>.json
(public API GET /api/pois/{id} on 2026-12-19, trimmed). Never edit the generated SQL by hand.
"""
import argparse
import json
import re
import sys
from datetime import datetime, timedelta, timezone
from pathlib import Path
from urllib.parse import urlsplit

MIGRATION_NAME = "20261219_poi_detail_curated_seed"
TEXT_LIMIT = 2000
TIPS_LIMIT = 1000
PRICE_DAYS = 30
EVIDENCE_DAYS = 365
SECTIONS = ("highlights", "activities", "bestTimes", "audiences", "prices", "access", "rules", "faq")
TEXT_SECTIONS = {"highlights", "bestTimes", "audiences", "access", "rules"}

# TM-251 (not merged) owns these POIs through its own updated_at snapshot: never touch them here.
TM251_POIS = (
    ("Động Linh Nham", "16.004117", "108.263080"),
    ("Động Vân Thông", "16.003691", "108.263484"),
    ("Động Tàng Chơn", "16.004186", "108.264146"),
    ("Chùa Linh Ứng – Ngũ Hành Sơn", "16.004107", "108.264302"),
    ("Chùa Tam Tôn", "16.003952", "108.262145"),
    ("Chùa Từ Tâm", "16.003999", "108.261534"),
    ("Chùa Quán Thế Âm", "15.998751", "108.255143"),
    ("Đình làng Túy Loan", "15.997564", "108.136598"),
)


# ---------------------------------------------------------------------------- loading and validation

def load(base: Path) -> dict:
    curated = json.loads((base / "curated.json").read_text(encoding="utf-8"))
    category_tips = json.loads((base / "category-tips.json").read_text(encoding="utf-8"))
    snapshots = {}
    for path in sorted((base / "snapshot").glob("*.json")):
        snapshot = json.loads(path.read_text(encoding="utf-8"))
        snapshots[int(snapshot["id"])] = snapshot
    return {"curated": curated, "categoryTips": category_tips, "snapshots": snapshots}


def normalize_phone(value: str) -> str:
    """Mirror of PointOfInterest.NormalizePhoneNumber; raises ValueError when the domain would refuse it."""
    normalized = " ".join(value.split(" "))
    normalized = " ".join(part for part in normalized.split(" ") if part)
    digits = sum(ch.isascii() and ch.isdigit() for ch in normalized)
    if (len(normalized) > 30 or digits < 6 or digits > 15
            or any(not (ch.isascii() and ch.isdigit()) and ch not in "+ .-()" for ch in normalized)
            or normalized.find("+", 1) >= 0):
        raise ValueError(value)
    return normalized


def text_ok(value, limit=TEXT_LIMIT) -> bool:
    return (isinstance(value, str) and value.strip() != "" and len(value) <= limit and "<" not in value
            and ">" not in value and not any(ord(ch) < 32 and ch not in "\n\t" for ch in value))


def public_link(url) -> bool:
    if not isinstance(url, str) or not text_ok(url, 2048) or any(ch.isspace() for ch in url) or "\\" in url:
        return False
    parts = urlsplit(url)
    host = (parts.hostname or "").rstrip(".")
    return (parts.scheme == "https" and not parts.query and not parts.fragment and not parts.username
            and parts.port is None and "." in host and host != "localhost"
            and not host.endswith((".localhost", ".local", ".internal", ".lan", ".home", ".arpa")))


def tips_ok(value) -> bool:
    return (isinstance(value, str) and value.strip() != "" and len(value) <= TIPS_LIMIT
            and not any(ord(ch) < 32 and ch != "\n" for ch in value))


def minutes_of(value) -> int:
    if not isinstance(value, str) or not re.fullmatch(r"\d{2}:\d{2}", value):
        raise ValueError(value)
    hours, minutes = int(value[:2]), int(value[3:])
    if hours > 23 or minutes > 59:
        raise ValueError(value)
    return hours * 60 + minutes


def validate(data: dict) -> list:
    errors = []
    curated = data["curated"]
    sources = curated["sources"]
    for key, source in sources.items():
        if not public_link(source.get("url")) or not text_ok(source.get("publisher"), 300):
            errors.append(f"source {key}: url must be public HTTPS without query/fragment; publisher <= 300")

    seen = set()
    for poi in curated["pois"]:
        pid = poi["id"]
        where = f"poi {pid}"
        if pid in seen:
            errors.append(f"{where}: duplicate")
        seen.add(pid)
        snapshot = data["snapshots"].get(pid)
        if snapshot is None:
            errors.append(f"{where}: no snapshot")
            continue
        if snapshot.get("status") != "Active":
            errors.append(f"{where}: snapshot must be Active")
        if not str(snapshot.get("updatedAtUtc", "")).endswith("+00:00"):
            errors.append(f"{where}: snapshot updatedAtUtc must be UTC")
        if "visitTips" in poi and not tips_ok(poi["visitTips"]):
            errors.append(f"{where}: visitTips must be 1..{TIPS_LIMIT} chars without control characters except \\n")
        if "phone" in poi:
            try:
                normalize_phone(poi["phone"])
            except ValueError:
                errors.append(f"{where}: phone is refused by PointOfInterest.NormalizePhoneNumber")
        if "website" in poi and not public_link(poi["website"]):
            errors.append(f"{where}: website must be a public HTTPS URL")
        if "description" in poi and not text_ok(poi["description"], 2000):
            errors.append(f"{where}: description must be 1..2000 chars")
        if "cost" in poi and (not isinstance(poi["cost"], (int, float)) or poi["cost"] < 0):
            errors.append(f"{where}: cost must be >= 0")
        if "duration" in poi and (not isinstance(poi["duration"], int) or poi["duration"] <= 0):
            errors.append(f"{where}: duration must be a positive integer")
        if "hours" in poi:
            try:
                if minutes_of(poi["hours"]["open"]) >= minutes_of(poi["hours"]["close"]):
                    raise ValueError("order")
            except (KeyError, TypeError, ValueError):
                errors.append(f"{where}: hours need open < close as HH:MM")
        for section in SECTIONS:
            items = poi.get("guide", {}).get(section, [])
            if len(items) > 50:
                errors.append(f"{where}: {section} has more than 50 items")
            for index, item in enumerate(items):
                path = f"{where} {section}[{index}]"
                src = item.get("src")
                if src is None:
                    errors.append(f"{path}: missing src")
                elif src not in sources:
                    errors.append(f"{path}: unknown source {src}")
                if section in TEXT_SECTIONS and not text_ok(item.get("text")):
                    errors.append(f"{path}: text")
                if section == "activities" and (not text_ok(item.get("title")) or
                        ("notes" in item and not text_ok(item["notes"])) or
                        ("minutes" in item and (not isinstance(item["minutes"], int) or item["minutes"] <= 0))):
                    errors.append(f"{path}: activity")
                if section == "faq" and not (text_ok(item.get("question")) and text_ok(item.get("answer"))):
                    errors.append(f"{path}: faq")
                if section == "prices" and (not text_ok(item.get("label")) or not text_ok(item.get("unit"))
                                            or not isinstance(item.get("amountMin"), (int, float))
                                            or item["amountMin"] < 0):
                    errors.append(f"{path}: price")
        if poi.get("guide"):
            payload, evidence = guide_payload(poi, curated)
            if len(json.dumps(payload, ensure_ascii=False).encode("utf-8")) > 64 * 1024:
                errors.append(f"{where}: guide payload over 64 KiB")
            if len(evidence) > 256:
                errors.append(f"{where}: more than 256 sources")

    for category, tip in data["categoryTips"]["tips"].items():
        if not re.fullmatch(r"\d+", category) or not tips_ok(tip):
            errors.append(f"category tip {category}: must be 1..{TIPS_LIMIT} chars")
    return errors


# ---------------------------------------------------------------------------- guide payload

def checked_at(curated: dict) -> datetime:
    return datetime.fromisoformat(curated["checkedAtUtc"]).replace(tzinfo=timezone.utc)


def guide_payload(poi: dict, curated: dict):
    """PoiGuidePayload (camelCase, JsonSerializerDefaults.Web) and one item-level citation per entry."""
    checked = checked_at(curated)
    price_until = (checked + timedelta(days=PRICE_DAYS)).isoformat()
    payload = {"schemaVersion": 1}
    evidence = []
    guide = poi.get("guide", {})
    for section in SECTIONS:
        items = guide.get(section)
        if not items:
            continue
        rendered = []
        for index, item in enumerate(items):
            if section in TEXT_SECTIONS:
                rendered.append(item["text"])
            elif section == "activities":
                entry = {"title": item["title"]}
                if "minutes" in item:
                    entry["minutes"] = item["minutes"]
                if "notes" in item:
                    entry["notes"] = item["notes"]
                rendered.append(entry)
            elif section == "prices":
                rendered.append({"label": item["label"], "amountMin": item["amountMin"], "unit": item["unit"],
                                 "currency": "VND", "validUntil": price_until})
            elif section == "faq":
                rendered.append({"question": item["question"], "answer": item["answer"]})
            source = curated["sources"].get(item.get("src"), {})
            evidence.append({"fieldPath": f"{section}[{index}]", "url": source.get("url"),
                             "publisher": source.get("publisher")})
        payload[section] = rendered
    return payload, evidence


def guides_document(data: dict) -> dict:
    curated = data["curated"]
    checked = checked_at(curated)
    pois = []
    for poi in curated["pois"]:
        if not poi.get("guide"):
            continue
        payload, evidence = guide_payload(poi, curated)
        pois.append({"id": poi["id"], "name": data["snapshots"][poi["id"]]["name"],
                     "payload": payload, "evidence": evidence})
    return {"checkedAtUtc": checked.isoformat(),
            "evidenceValidUntilUtc": (checked + timedelta(days=EVIDENCE_DAYS)).isoformat(),
            "pois": pois}


# ---------------------------------------------------------------------------- SQL rendering

def n(value) -> str:
    if value is None:
        return "NULL"
    return "N'" + str(value).replace("'", "''") + "'"


def dec(value) -> str:
    return "NULL" if value is None else f"{float(value):.2f}"


def sql_time(value) -> str:
    """API time ("07:00:00" or "23:59:59.9999999") or curated "HH:MM" to a TIME literal."""
    if value is None:
        return "NULL"
    return f"'{value}:00'" if len(value) == 5 else f"'{value}'"


def sql_instant(api_value: str) -> str:
    return "'" + api_value[: -len("+00:00")] + "'"


def payload_json(payload: dict) -> str:
    return json.dumps(payload, ensure_ascii=False, separators=(",", ":"))


def rows(lines) -> str:
    return ",\n".join("        " + line for line in lines)


def insert(table: str, columns: str, lines) -> str:
    lines = list(lines)
    if not lines:
        return ""
    return f"    INSERT {table} ({columns}) VALUES\n{rows(lines)};\n"


def keyed(data):
    """(key_no, poi, snapshot) in curated order; key_no is the 1-based position."""
    for key_no, poi in enumerate(data["curated"]["pois"], start=1):
        yield key_no, poi, data["snapshots"][poi["id"]]


def hours_rows(poi, snapshot):
    if "hours" not in poi:
        return []
    old = {h["dayOfWeek"]: h for h in snapshot["openingHours"]}
    result = []
    for day in range(7):
        before = old.get(day)
        result.append((day, before, poi["hours"]["open"], poi["hours"]["close"]))
    return result


def declarations(data, include_guides: bool) -> str:
    out = []
    out.append("    DECLARE @Poi TABLE (key_no INT NOT NULL PRIMARY KEY, "
               "name NVARCHAR(200) COLLATE Latin1_General_100_CI_AI NOT NULL, latitude DECIMAL(9, 6) NOT NULL, "
               "longitude DECIMAL(9, 6) NOT NULL, snapshot_updated_at DATETIME2(7) NOT NULL);\n")
    out.append(insert("@Poi", "key_no, name, latitude, longitude, snapshot_updated_at",
                      [f"({k}, {n(s['name'])}, {s['latitude']:.6f}, {s['longitude']:.6f}, "
                      f"{sql_instant(s['updatedAtUtc'])})" for k, p, s in keyed(data)]))

    out.append("\n    DECLARE @Desc TABLE (key_no INT NOT NULL PRIMARY KEY, old_value NVARCHAR(2000) NULL, "
               "new_value NVARCHAR(2000) NOT NULL);\n")
    out.append(insert("@Desc", "key_no, old_value, new_value",
                      [f"({k}, {n(s['description'])}, {n(p['description'])})"
                      for k, p, s in keyed(data) if "description" in p]))

    out.append("\n    DECLARE @Cost TABLE (key_no INT NOT NULL PRIMARY KEY, old_value DECIMAL(12, 2) NULL, "
               "new_value DECIMAL(12, 2) NOT NULL);\n")
    out.append(insert("@Cost", "key_no, old_value, new_value",
                      [f"({k}, {dec(s['estimatedVisitCost'])}, {dec(p['cost'])})"
                      for k, p, s in keyed(data) if "cost" in p]))

    out.append("\n    DECLARE @Duration TABLE (key_no INT NOT NULL PRIMARY KEY, old_value INT NOT NULL, "
               "new_value INT NOT NULL);\n")
    out.append(insert("@Duration", "key_no, old_value, new_value",
                      [f"({k}, {s['averageVisitDurationMinutes']}, {p['duration']})"
                      for k, p, s in keyed(data) if "duration" in p]))

    out.append("\n    DECLARE @Hours TABLE (key_no INT NOT NULL, day_of_week TINYINT NOT NULL, old_present BIT NOT NULL, "
               "old_open TIME NULL, old_close TIME NULL, old_closed BIT NULL, new_open TIME NOT NULL, "
               "new_close TIME NOT NULL, PRIMARY KEY (key_no, day_of_week));\n")
    hour_lines = []
    for k, p, s in keyed(data):
        for day, before, new_open, new_close in hours_rows(p, s):
            if before is None:
                hour_lines.append(f"({k}, {day}, 0, NULL, NULL, NULL, {sql_time(new_open)}, {sql_time(new_close)})")
            else:
                hour_lines.append(f"({k}, {day}, 1, {sql_time(before['openTime'])}, {sql_time(before['closeTime'])}, "
                                  f"{1 if before['isClosed'] else 0}, {sql_time(new_open)}, {sql_time(new_close)})")
    out.append(insert("@Hours", "key_no, day_of_week, old_present, old_open, old_close, old_closed, new_open, new_close",
                      hour_lines))

    out.append("\n    DECLARE @Tips TABLE (key_no INT NOT NULL PRIMARY KEY, tips NVARCHAR(1000) NOT NULL);\n")
    out.append(insert("@Tips", "key_no, tips", [f"({k}, {n(p['visitTips'])})"
                      for k, p, s in keyed(data) if "visitTips" in p]))

    out.append("\n    DECLARE @Contact TABLE (key_no INT NOT NULL PRIMARY KEY, phone NVARCHAR(30) NULL, "
               "website NVARCHAR(500) NULL);\n")
    out.append(insert("@Contact", "key_no, phone, website",
                      [f"({k}, {n(normalize_phone(p['phone']) if 'phone' in p else None)}, {n(p.get('website'))})"
                      for k, p, s in keyed(data) if "phone" in p or "website" in p]))

    if include_guides:
        out.append("\n    DECLARE @Guide TABLE (key_no INT NOT NULL PRIMARY KEY, payload NVARCHAR(MAX) NOT NULL);\n")
        out.append("    DECLARE @Evidence TABLE (key_no INT NOT NULL, field_path NVARCHAR(200) NOT NULL, "
                   "url NVARCHAR(2048) NOT NULL, publisher NVARCHAR(300) NOT NULL);\n")
        guide_lines, evidence_lines = [], []
        for k, p, s in keyed(data):
            if not p.get("guide"):
                continue
            payload, evidence = guide_payload(p, data["curated"])
            guide_lines.append(f"({k}, {n(payload_json(payload))})")
            evidence_lines.extend(f"({k}, {n(e['fieldPath'])}, {n(e['url'])}, {n(e['publisher'])})" for e in evidence)
        out.append(insert("@Guide", "key_no, payload", guide_lines))
        out.append(insert("@Evidence", "key_no, field_path, url, publisher", evidence_lines))

    out.append("\n    DECLARE @CategoryTips TABLE (category_id INT NOT NULL PRIMARY KEY, tips NVARCHAR(1000) NOT NULL);\n")
    out.append(insert("@CategoryTips", "category_id, tips",
                      [f"({int(c)}, {n(t)})" for c, t in sorted(data["categoryTips"]["tips"].items(), key=lambda i: int(i[0]))]))
    return "".join(out)


MATCH = """
    DECLARE @Match TABLE (key_no INT NOT NULL, poi_id BIGINT NOT NULL, status VARCHAR(10) NOT NULL, updated_at DATETIME2(7) NOT NULL);
    INSERT @Match (key_no, poi_id, status, updated_at)
    SELECT s.key_no, p.poi_id, p.status, p.updated_at
    FROM @Poi AS s
    INNER JOIN catalog.POIs AS p
        ON p.name COLLATE Latin1_General_100_CI_AI = s.name AND p.latitude = s.latitude AND p.longitude = s.longitude;
    IF EXISTS (SELECT 1 FROM @Match GROUP BY key_no HAVING COUNT(*) > 1)
        THROW 51260, N'POI-DETAIL-SEED: a curated POI (name + coordinates) matches more than one catalog POI. Nothing was changed.', 1;
"""

HEADER = """/*
   POI-DETAIL-SEED: sourced detail content for 25 notable POIs and general visit tips by category.
   Generated by database/poi-enrichment/poi-detail-seed/build_seed_migration.py from curated.json,
   category-tips.json and the production snapshot of 2026-12-19. Do not edit by hand.
   Spec: specs/POI-DETAIL-SEED-spec.md. Every guide item cites a page read on 2026-12-19 (see README.md there).

   Rules: curated POIs match by name (Latin1_General_100_CI_AI) + coordinates, never by poi_id; a key matching
   more than one POI THROWs before any change; a key matching none is skipped (an empty database is left alone).
   Description, cost, duration and opening hours change only on Active POIs whose updated_at still equals the
   snapshot and whose field still holds the snapshot value. Visit tips, phone and website are written only when NULL.
   A guide is inserted only for a POI without any guide revision, published by the Active Administrator with the
   lowest user_id (none: guides are skipped), with one POI_UPDATE audit row per guide.
   Category tips fill NULL visit_tips of Active POIs, never the curated POIs, TM-251 POIs or names containing UAT.
   Re-running changes nothing. Rollback: database/migrations/rollback/20261219_poi_detail_curated_seed.sql
*/
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRY
    BEGIN TRANSACTION;

"""

FOOTER = """
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
"""

BIN = "COLLATE Latin1_General_100_BIN2"


def excluded_table() -> str:
    lines = [f"({n(name)}, {lat}, {lng})" for name, lat, lng in TM251_POIS]
    return ("\n    DECLARE @Excluded TABLE (name NVARCHAR(200) COLLATE Latin1_General_100_CI_AI NOT NULL, "
            "latitude DECIMAL(9, 6) NOT NULL, longitude DECIMAL(9, 6) NOT NULL);\n"
            + insert("@Excluded", "name, latitude, longitude", lines))


def render_forward(data: dict) -> str:
    curated = data["curated"]
    checked = checked_at(curated)
    checked_sql = "'" + checked.strftime("%Y-%m-%dT%H:%M:%S") + "'"
    until_sql = "'" + (checked + timedelta(days=EVIDENCE_DAYS)).strftime("%Y-%m-%dT%H:%M:%S") + "'"
    guarded = "m.status = 'Active' AND m.updated_at = s.snapshot_updated_at"
    body = f"""{declarations(data, include_guides=True)}{excluded_table()}{MATCH}
    DECLARE @Matched INT = (SELECT COUNT(DISTINCT key_no) FROM @Match);
    DECLARE @Total INT;
    SET @Total = (SELECT COUNT(*) FROM @Poi);
    PRINT CONCAT(N'POI-DETAIL-SEED: curated POIs matched=', @Matched, N' of ', @Total);

    -- Same resources and order as UC-52 (SqlServerPoiDeactivationLock): a Staff edit in flight finishes first.
    DECLARE @LockPoiId BIGINT, @LockResult INT, @LockResource NVARCHAR(255);
    DECLARE lock_cursor CURSOR LOCAL FAST_FORWARD FOR SELECT poi_id FROM @Match ORDER BY poi_id;
    OPEN lock_cursor;
    FETCH NEXT FROM lock_cursor INTO @LockPoiId;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        SET @LockResource = CONCAT(N'TripMate:PoiMutation:', @LockPoiId);
        EXEC @LockResult = sys.sp_getapplock @Resource = @LockResource, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000;
        IF @LockResult < 0 THROW 51261, N'POI-DETAIL-SEED: could not acquire the POI mutation lock.', 1;
        SET @LockResource = CONCAT(N'TripMate:Provisioning:Poi:', @LockPoiId);
        EXEC @LockResult = sys.sp_getapplock @Resource = @LockResource, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000;
        IF @LockResult < 0 THROW 51261, N'POI-DETAIL-SEED: could not acquire the POI provisioning lock.', 1;
        FETCH NEXT FROM lock_cursor INTO @LockPoiId;
    END;
    CLOSE lock_cursor;
    DEALLOCATE lock_cursor;

    -- Re-read under the locks: a POI renamed or edited while we waited is seen here.
    DELETE @Match;
    INSERT @Match (key_no, poi_id, status, updated_at)
    SELECT s.key_no, p.poi_id, p.status, p.updated_at
    FROM @Poi AS s
    INNER JOIN catalog.POIs AS p
        ON p.name COLLATE Latin1_General_100_CI_AI = s.name AND p.latitude = s.latitude AND p.longitude = s.longitude;
    IF EXISTS (SELECT 1 FROM @Match GROUP BY key_no HAVING COUNT(*) > 1)
        THROW 51262, N'POI-DETAIL-SEED: the curated POIs changed while the locks were taken. Nothing was changed.', 1;

    DECLARE @Touched TABLE (poi_id BIGINT NOT NULL);
    DECLARE @Changed INT;

    UPDATE p SET description = d.new_value
    OUTPUT inserted.poi_id INTO @Touched
    FROM catalog.POIs AS p
    INNER JOIN @Match AS m ON m.poi_id = p.poi_id
    INNER JOIN @Poi AS s ON s.key_no = m.key_no
    INNER JOIN @Desc AS d ON d.key_no = m.key_no
    WHERE {guarded}
      AND (p.description {BIN} = d.old_value {BIN} OR (p.description IS NULL AND d.old_value IS NULL));
    SET @Changed = @@ROWCOUNT;
    SET @Total = (SELECT COUNT(*) FROM @Desc);
    PRINT CONCAT(N'POI-DETAIL-SEED description: changed=', @Changed, N' of ', @Total);

    UPDATE p SET estimated_visit_cost = c.new_value
    OUTPUT inserted.poi_id INTO @Touched
    FROM catalog.POIs AS p
    INNER JOIN @Match AS m ON m.poi_id = p.poi_id
    INNER JOIN @Poi AS s ON s.key_no = m.key_no
    INNER JOIN @Cost AS c ON c.key_no = m.key_no
    WHERE {guarded}
      AND (p.estimated_visit_cost = c.old_value OR (p.estimated_visit_cost IS NULL AND c.old_value IS NULL));
    SET @Changed = @@ROWCOUNT;
    SET @Total = (SELECT COUNT(*) FROM @Cost);
    PRINT CONCAT(N'POI-DETAIL-SEED estimated_visit_cost: changed=', @Changed, N' of ', @Total);

    UPDATE p SET avg_visit_duration_minutes = d.new_value
    OUTPUT inserted.poi_id INTO @Touched
    FROM catalog.POIs AS p
    INNER JOIN @Match AS m ON m.poi_id = p.poi_id
    INNER JOIN @Poi AS s ON s.key_no = m.key_no
    INNER JOIN @Duration AS d ON d.key_no = m.key_no
    WHERE {guarded} AND p.avg_visit_duration_minutes = d.old_value;
    SET @Changed = @@ROWCOUNT;
    SET @Total = (SELECT COUNT(*) FROM @Duration);
    PRINT CONCAT(N'POI-DETAIL-SEED avg_visit_duration_minutes: changed=', @Changed, N' of ', @Total);

    -- Opening hours: one row per day; a POI is changed only when all its staged days still hold the snapshot.
    DECLARE @HoursReady TABLE (key_no INT NOT NULL PRIMARY KEY);
    INSERT @HoursReady (key_no)
    SELECT h.key_no
    FROM @Hours AS h
    INNER JOIN @Match AS m ON m.key_no = h.key_no
    INNER JOIN @Poi AS s ON s.key_no = m.key_no
    LEFT JOIN catalog.POIOpeningHours AS oh ON oh.poi_id = m.poi_id AND oh.day_of_week = h.day_of_week
    WHERE {guarded}
    GROUP BY h.key_no
    HAVING SUM(CASE
        WHEN h.old_present = 0 AND oh.poi_id IS NULL THEN 0
        WHEN h.old_present = 1 AND oh.poi_id IS NOT NULL
         AND (oh.open_time = h.old_open OR (oh.open_time IS NULL AND h.old_open IS NULL))
         AND (oh.close_time = h.old_close OR (oh.close_time IS NULL AND h.old_close IS NULL))
         AND oh.is_closed = h.old_closed THEN 0
        ELSE 1 END) = 0;
    UPDATE oh SET open_time = h.new_open, close_time = h.new_close, is_closed = 0
    OUTPUT inserted.poi_id INTO @Touched
    FROM catalog.POIOpeningHours AS oh
    INNER JOIN @Match AS m ON m.poi_id = oh.poi_id
    INNER JOIN @HoursReady AS r ON r.key_no = m.key_no
    INNER JOIN @Hours AS h ON h.key_no = m.key_no AND h.day_of_week = oh.day_of_week
    WHERE h.old_present = 1;
    SET @Changed = @@ROWCOUNT;
    INSERT catalog.POIOpeningHours (poi_id, day_of_week, open_time, close_time, is_closed)
    OUTPUT inserted.poi_id INTO @Touched
    SELECT m.poi_id, h.day_of_week, h.new_open, h.new_close, 0
    FROM @Hours AS h
    INNER JOIN @Match AS m ON m.key_no = h.key_no
    INNER JOIN @HoursReady AS r ON r.key_no = m.key_no
    WHERE h.old_present = 0;
    SET @Changed = @Changed + @@ROWCOUNT;
    SET @Total = (SELECT COUNT(*) FROM @Hours);
    PRINT CONCAT(N'POI-DETAIL-SEED opening_hours (day rows): changed=', @Changed, N' of ', @Total);

    UPDATE p SET visit_tips = t.tips
    OUTPUT inserted.poi_id INTO @Touched
    FROM catalog.POIs AS p
    INNER JOIN @Match AS m ON m.poi_id = p.poi_id
    INNER JOIN @Tips AS t ON t.key_no = m.key_no
    WHERE m.status = 'Active' AND p.visit_tips IS NULL;
    SET @Changed = @@ROWCOUNT;
    SET @Total = (SELECT COUNT(*) FROM @Tips);
    PRINT CONCAT(N'POI-DETAIL-SEED curated visit_tips: changed=', @Changed, N' of ', @Total);

    UPDATE p SET phone_number = c.phone
    OUTPUT inserted.poi_id INTO @Touched
    FROM catalog.POIs AS p
    INNER JOIN @Match AS m ON m.poi_id = p.poi_id
    INNER JOIN @Contact AS c ON c.key_no = m.key_no
    WHERE m.status = 'Active' AND p.phone_number IS NULL AND c.phone IS NOT NULL;
    UPDATE p SET website_url = c.website
    OUTPUT inserted.poi_id INTO @Touched
    FROM catalog.POIs AS p
    INNER JOIN @Match AS m ON m.poi_id = p.poi_id
    INNER JOIN @Contact AS c ON c.key_no = m.key_no
    WHERE m.status = 'Active' AND p.website_url IS NULL AND c.website IS NOT NULL;

    DECLARE @Admin BIGINT = (SELECT TOP (1) user_id FROM dbo.Users WHERE role = 'Administrator' AND status = 'Active' ORDER BY user_id);
    IF @Admin IS NULL
        PRINT N'POI-DETAIL-SEED guides: skipped, no Active Administrator to publish them.';
    ELSE
    BEGIN
        DECLARE @Now DATETIME2(7) = SYSUTCDATETIME();
        DECLARE @NewRevision TABLE (revision_id BIGINT NOT NULL, poi_id BIGINT NOT NULL);
        INSERT catalog.PoiGuideRevisions (poi_id, version_no, schema_version, payload_json, status, editor_id, reviewer_id, created_at, published_at)
        OUTPUT inserted.revision_id, inserted.poi_id INTO @NewRevision (revision_id, poi_id)
        SELECT m.poi_id, 1, 1, g.payload, 'Published', @Admin, @Admin, @Now, @Now
        FROM @Guide AS g
        INNER JOIN @Match AS m ON m.key_no = g.key_no
        WHERE m.status = 'Active'
          AND NOT EXISTS (SELECT 1 FROM catalog.PoiGuideRevisions AS r WHERE r.poi_id = m.poi_id);
        INSERT catalog.PoiGuideEvidence (revision_id, field_path, source_url, publisher, checked_at, valid_until, decision)
        SELECT nr.revision_id, e.field_path, e.url, e.publisher, {checked_sql}, {until_sql}, 'Approved'
        FROM @NewRevision AS nr
        INNER JOIN @Match AS m ON m.poi_id = nr.poi_id
        INNER JOIN @Evidence AS e ON e.key_no = m.key_no;
        INSERT dbo.AuditLogs (actor_user_id, action_type, affected_entity, affected_entity_id, before_data, after_data, result, created_at)
        SELECT @Admin, 'POI_UPDATE', 'POI', nr.poi_id, N'{{"previousVersion":null}}',
               CONCAT(N'{{"action":"Publish","VersionNo":1,"RevisionId":', nr.revision_id, N',"Source":"{MIGRATION_NAME}"}}'),
               'Success', @Now
        FROM @NewRevision AS nr;
        INSERT @Touched (poi_id) SELECT poi_id FROM @NewRevision;
        DECLARE @Published INT = (SELECT COUNT(*) FROM @NewRevision);
        SET @Total = (SELECT COUNT(*) FROM @Guide);
        PRINT CONCAT(N'POI-DETAIL-SEED guides: published=', @Published, N' of ', @Total);
    END;

    UPDATE p SET visit_tips = c.tips
    OUTPUT inserted.poi_id INTO @Touched
    FROM catalog.POIs AS p
    INNER JOIN @CategoryTips AS c ON c.category_id = p.category_id
    WHERE p.status = 'Active' AND p.visit_tips IS NULL AND p.name NOT LIKE N'%UAT%'
      AND NOT EXISTS (SELECT 1 FROM @Poi AS s
                      WHERE p.name COLLATE Latin1_General_100_CI_AI = s.name AND p.latitude = s.latitude AND p.longitude = s.longitude)
      AND NOT EXISTS (SELECT 1 FROM @Excluded AS x
                      WHERE p.name COLLATE Latin1_General_100_CI_AI = x.name AND p.latitude = x.latitude AND p.longitude = x.longitude);
    SET @Changed = @@ROWCOUNT;
    PRINT CONCAT(N'POI-DETAIL-SEED category visit_tips: changed=', @Changed);

    UPDATE p SET updated_at = SYSUTCDATETIME()
    FROM catalog.POIs AS p
    WHERE p.poi_id IN (SELECT poi_id FROM @Touched);
    DECLARE @PoisUpdated INT = (SELECT COUNT(DISTINCT poi_id) FROM @Touched);
    PRINT CONCAT(N'POI-DETAIL-SEED: POIs updated=', @PoisUpdated);
"""
    return HEADER + body + FOOTER


ROLLBACK_HEADER = """/*
   Rollback of 20261219_poi_detail_curated_seed.sql (POI-DETAIL-SEED). Generated; do not edit by hand.
   A value is restored only while it still equals what the seed wrote, so later Staff edits are kept.
   A seeded guide is removed only when it is the POI's only revision and its payload is unchanged;
   one POI_UPDATE audit row records each removal. Run after the API that reads guides is rolled back.
*/
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRY
    BEGIN TRANSACTION;

"""


def render_rollback(data: dict) -> str:
    body = f"""{declarations(data, include_guides=True)}{MATCH}
    DECLARE @Touched TABLE (poi_id BIGINT NOT NULL);

    DECLARE @Removed TABLE (revision_id BIGINT NOT NULL, poi_id BIGINT NOT NULL);
    INSERT @Removed (revision_id, poi_id)
    SELECT r.revision_id, r.poi_id
    FROM catalog.PoiGuideRevisions AS r
    INNER JOIN @Match AS m ON m.poi_id = r.poi_id
    INNER JOIN @Guide AS g ON g.key_no = m.key_no
    WHERE r.version_no = 1 AND r.status = 'Published' AND r.payload_json {BIN} = g.payload {BIN}
      AND NOT EXISTS (SELECT 1 FROM catalog.PoiGuideRevisions AS other WHERE other.poi_id = r.poi_id AND other.revision_id <> r.revision_id);
    DELETE e FROM catalog.PoiGuideEvidence AS e INNER JOIN @Removed AS x ON x.revision_id = e.revision_id;
    DELETE r FROM catalog.PoiGuideRevisions AS r INNER JOIN @Removed AS x ON x.revision_id = r.revision_id;
    INSERT dbo.AuditLogs (actor_user_id, action_type, affected_entity, affected_entity_id, before_data, after_data, result, created_at)
    SELECT (SELECT TOP (1) user_id FROM dbo.Users WHERE role = 'Administrator' AND status = 'Active' ORDER BY user_id),
           'POI_UPDATE', 'POI', x.poi_id,
           CONCAT(N'{{"previousVersion":1,"RevisionId":', x.revision_id, N'}}'),
           N'{{"action":"Rollback","Source":"{MIGRATION_NAME}"}}', 'Success', SYSUTCDATETIME()
    FROM @Removed AS x;
    INSERT @Touched (poi_id) SELECT poi_id FROM @Removed;
    DECLARE @RemovedCount INT = (SELECT COUNT(*) FROM @Removed);
    PRINT CONCAT(N'POI-DETAIL-SEED rollback guides removed=', @RemovedCount);

    UPDATE p SET description = d.old_value
    OUTPUT inserted.poi_id INTO @Touched
    FROM catalog.POIs AS p INNER JOIN @Match AS m ON m.poi_id = p.poi_id INNER JOIN @Desc AS d ON d.key_no = m.key_no
    WHERE p.description {BIN} = d.new_value {BIN};

    UPDATE p SET estimated_visit_cost = c.old_value
    OUTPUT inserted.poi_id INTO @Touched
    FROM catalog.POIs AS p INNER JOIN @Match AS m ON m.poi_id = p.poi_id INNER JOIN @Cost AS c ON c.key_no = m.key_no
    WHERE p.estimated_visit_cost = c.new_value;

    UPDATE p SET avg_visit_duration_minutes = d.old_value
    OUTPUT inserted.poi_id INTO @Touched
    FROM catalog.POIs AS p INNER JOIN @Match AS m ON m.poi_id = p.poi_id INNER JOIN @Duration AS d ON d.key_no = m.key_no
    WHERE p.avg_visit_duration_minutes = d.new_value;

    -- Opening hours: restored per POI only when every staged day still holds the seeded value.
    DECLARE @HoursSeeded TABLE (key_no INT NOT NULL PRIMARY KEY);
    INSERT @HoursSeeded (key_no)
    SELECT h.key_no
    FROM @Hours AS h
    INNER JOIN @Match AS m ON m.key_no = h.key_no
    LEFT JOIN catalog.POIOpeningHours AS oh ON oh.poi_id = m.poi_id AND oh.day_of_week = h.day_of_week
    GROUP BY h.key_no
    HAVING SUM(CASE WHEN oh.poi_id IS NOT NULL AND oh.open_time = h.new_open AND oh.close_time = h.new_close
                     AND oh.is_closed = 0 THEN 0 ELSE 1 END) = 0;
    UPDATE oh SET open_time = h.old_open, close_time = h.old_close, is_closed = h.old_closed
    OUTPUT inserted.poi_id INTO @Touched
    FROM catalog.POIOpeningHours AS oh
    INNER JOIN @Match AS m ON m.poi_id = oh.poi_id
    INNER JOIN @HoursSeeded AS r ON r.key_no = m.key_no
    INNER JOIN @Hours AS h ON h.key_no = m.key_no AND h.day_of_week = oh.day_of_week
    WHERE h.old_present = 1;
    DELETE oh
    OUTPUT deleted.poi_id INTO @Touched
    FROM catalog.POIOpeningHours AS oh
    INNER JOIN @Match AS m ON m.poi_id = oh.poi_id
    INNER JOIN @HoursSeeded AS r ON r.key_no = m.key_no
    INNER JOIN @Hours AS h ON h.key_no = m.key_no AND h.day_of_week = oh.day_of_week
    WHERE h.old_present = 0;

    UPDATE p SET visit_tips = NULL
    OUTPUT inserted.poi_id INTO @Touched
    FROM catalog.POIs AS p INNER JOIN @Match AS m ON m.poi_id = p.poi_id INNER JOIN @Tips AS t ON t.key_no = m.key_no
    WHERE p.visit_tips {BIN} = t.tips {BIN};

    UPDATE p SET phone_number = NULL
    OUTPUT inserted.poi_id INTO @Touched
    FROM catalog.POIs AS p INNER JOIN @Match AS m ON m.poi_id = p.poi_id INNER JOIN @Contact AS c ON c.key_no = m.key_no
    WHERE p.phone_number {BIN} = c.phone {BIN};
    UPDATE p SET website_url = NULL
    OUTPUT inserted.poi_id INTO @Touched
    FROM catalog.POIs AS p INNER JOIN @Match AS m ON m.poi_id = p.poi_id INNER JOIN @Contact AS c ON c.key_no = m.key_no
    WHERE p.website_url {BIN} = c.website {BIN};

    UPDATE p SET visit_tips = NULL
    OUTPUT inserted.poi_id INTO @Touched
    FROM catalog.POIs AS p INNER JOIN @CategoryTips AS c ON c.category_id = p.category_id
    WHERE p.visit_tips {BIN} = c.tips {BIN};

    UPDATE p SET updated_at = SYSUTCDATETIME()
    FROM catalog.POIs AS p
    WHERE p.poi_id IN (SELECT poi_id FROM @Touched);
    DECLARE @PoisRestored INT = (SELECT COUNT(DISTINCT poi_id) FROM @Touched);
    PRINT CONCAT(N'POI-DETAIL-SEED rollback: POIs restored=', @PoisRestored);
"""
    return ROLLBACK_HEADER + body + FOOTER


# ---------------------------------------------------------------------------- entry point

def output_paths(base: Path):
    repo = base.parents[2]
    return (repo / "database" / "migrations" / f"{MIGRATION_NAME}.sql",
            repo / "database" / "migrations" / "rollback" / f"{MIGRATION_NAME}.sql",
            base / "generated" / "guides.json")


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()
    base = Path(__file__).resolve().parent
    data = load(base)
    errors = validate(data)
    if errors:
        print("\n".join(errors), file=sys.stderr)
        return 1
    forward, rollback, guides = output_paths(base)
    outputs = {forward: render_forward(data), rollback: render_rollback(data),
               guides: json.dumps(guides_document(data), ensure_ascii=False, indent=2) + "\n"}
    stale = []
    for path, content in outputs.items():
        if args.check:
            if not path.exists() or path.read_text(encoding="utf-8") != content:
                stale.append(str(path))
        else:
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(content, encoding="utf-8", newline="\n")
    if stale:
        print("stale: " + ", ".join(stale), file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
