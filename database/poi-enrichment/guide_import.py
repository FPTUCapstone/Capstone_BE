"""Offline, dry-run only. One evidence-template.csv per POI.

python guide_import.py expected.json current.json evidence.csv
python guide_import.py --rollback report.json confirmed_after.json current.json

Both snapshots must contain the admin guide GET response as 'guide' beside
environment, status, id, name, categoryId, address, latitude, longitude,
updatedAtUtc and fields being reviewed. Never infer an empty guide from
a public GET. Hash each old field as SHA256 of canonical UTF-8 JSON (null
for absent items). Match timestamps exactly, retaining SQL precision.
Outputs are proposals only. Recheck immediately before submitting with
version guards. Master changes require separate review and a fresh snapshot.
"""
import argparse
import csv
import hashlib
import json
import re
from copy import deepcopy
from datetime import datetime, timedelta, timezone
from pathlib import Path
from urllib.parse import urlsplit

IDENTITY = ("environment", "id", "status", "categoryId", "name", "address", "latitude", "longitude")
MASTER = {"description", "visitTips", "websiteUrl", "phoneNumber"}
TEXT = {"highlights", "access", "rules", "bestTimes", "audiences"}
OBJECTS = {"activities": {"title", "minutes", "notes"}, "faq": {"question", "answer"},
           "amenities": {"code", "state"}, "prices": {"label", "amountMin", "amountMax",
           "currency", "unit", "validUntil"}}


def digest(value):
    raw = json.dumps(value, ensure_ascii=False, sort_keys=True, separators=(",", ":"), allow_nan=False)
    return hashlib.sha256(raw.encode("utf-8")).hexdigest()


def identity(snapshot):
    return {key: snapshot[key] for key in IDENTITY}


def version(snapshot):
    state = snapshot["guide"]
    if state.get("expectedUpdatedAtUtc", snapshot["updatedAtUtc"]) != snapshot["updatedAtUtc"]:
        raise ValueError("guide/master mismatch")
    if bool(state["draft"] or state["published"]) != bool(state["expectedVersion"]):
        raise ValueError("invalid guide version")
    return dict(expectedUpdatedAtUtc=snapshot["updatedAtUtc"], expectedVersion=state["expectedVersion"])


def content(snapshot):
    state = snapshot["guide"]
    active = state["draft"] or state["published"]
    if active is None:
        return dict(payload={"schemaVersion": 1}, evidence=[])
    if active["payload"]["schemaVersion"] != 1:
        raise ValueError("unknown schema")
    return deepcopy(dict(payload=active["payload"], evidence=active["evidence"]))


def instant(text):
    value = datetime.fromisoformat(text.replace("Z", "+00:00"))
    if value.tzinfo is None:
        if len(text) != 10:
            raise ValueError("offset required")
        value = value.replace(tzinfo=timezone.utc)
    return value


def sql_timestamp(text):
    match = re.fullmatch(r"\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.(\d{1,7}))?(?:Z|[+-]\d\d:\d\d)", text)
    if not match:
        raise ValueError("invalid SQL timestamp")
    return instant(text).astimezone(timezone.utc), (match[1] or "").ljust(7, "0")[-1]


def https(url):
    parsed = urlsplit(url)
    host = parsed.hostname or ""
    if (parsed.scheme != "https" or "." not in host or host.endswith((".local", ".internal", ".lan", ".home", ".arpa", ".localhost"))
            or not host[-1].isalpha() or parsed.username is not None or parsed.port not in (443, None)
            or parsed.query or parsed.fragment or any(c.isspace() or c == chr(92) for c in url)):
        raise ValueError("invalid public URL")
    return url


def citation(row, section, now):
    checked, until = instant(row["checked_at_utc"]), instant(row["valid_until"])
    days = 30 if section in MASTER | {"prices", "bestTimes"} else 90 if section in {"access", "amenities"} else 365
    until = min(until, checked + timedelta(days=days))
    if checked > now or until <= now or (row["valid_from"] and instant(row["valid_from"]) > now):
        raise ValueError("out of date")
    publisher = row["publisher"].strip()
    if not publisher or len(publisher) > 300:
        raise ValueError("invalid publisher")
    return dict(fieldPath=row["field_path"], url=https(row["source_url"]), publisher=publisher,
                checkedAtUtc=checked.isoformat(), validUntil=until.isoformat())


def target(payload, path, raw):
    match = re.fullmatch(r"([a-zA-Z]+)\[(0|[1-9]\d?)\](?:\.([a-zA-Z]+))?", path)
    if not match:
        raise ValueError("unsupported field")
    key, index, child = match.groups()
    index = int(index)
    if not ((key in TEXT and not child) or child in OBJECTS.get(key, set())):
        raise ValueError("unsupported field or manual photo review required")
    values = payload.get(key) or []
    if index >= 50 or index > len(values):
        raise ValueError("invalid index")
    if index == len(values):
        values.append({} if child else None)
    payload[key] = values
    if not child:
        return values, index, raw
    if child in {"minutes", "amountMin", "amountMax"}:
        raw = int(raw)
        if raw < 0 or (child == "minutes" and not raw):
            raise ValueError("invalid number")
    if child == "validUntil":
        raw = instant(raw).isoformat()
    return values[index], child, raw


def plan(expected, current, rows, now):
    report = dict(dryRun=True, draft=None, master={}, diff=[], skip=[])
    try:
        who = identity(expected)
        if who != identity(current) or not who["environment"] or who["status"] != "Active" or int(who["id"]) in (5709,5710,5711):
            raise ValueError("identity or eligibility changed")
        guard = version(expected)
        previous = content(expected)
        if guard != version(current) or previous != content(current):
            raise ValueError("stale snapshot")
        report.update(identity=who, guard=guard)
    except (ValueError, KeyError, TypeError) as exc:
        report["skip"] = [dict(fieldPath=row.get("field_path"), reason=str(exc)) for row in rows]
        return report

    staged = deepcopy(previous)
    for row in rows:
        path = row.get("field_path")
        try:
            if row["poi_id"] != str(who["id"]) or row["decision"] not in ("DRAFT", "APPROVED"):
                raise ValueError("ineligible evidence")
            if sql_timestamp(row["expected_updated_at_utc"]) != sql_timestamp(guard["expectedUpdatedAtUtc"]):
                raise ValueError("stale evidence")
            raw = row["proposed_value"].strip()
            if not raw or len(raw) > 2000 or "<" in raw or ">" in raw:
                raise ValueError("invalid text")
            source = citation(row, path.split("[")[0], now)
            candidate = deepcopy(staged)
            if path in MASTER:
                if expected[path] != current[path]:
                    raise ValueError("master changed")
                old, value = current[path], https(raw) if path == "websiteUrl" else raw
                if path in report["master"]:
                    raise ValueError("duplicate master field")
            else:
                container, key, value = target(candidate["payload"], path, raw)
                old = container.get(key) if isinstance(container, dict) else container[key]
            if old == value:
                raise ValueError("unchanged")
            if digest(old) != row["old_value_hash"]:
                raise ValueError("old hash missing or stale")
            if old not in (None, ""):
                raise ValueError("existing value requires separate review")
            if path in MASTER:
                report["master"][path] = value
            else:
                container[key] = value
                candidate["evidence"].append(source)
                staged = candidate
            report["diff"].append(dict(fieldPath=path, before=old, after=value, source=source))
        except (KeyError, ValueError, TypeError, AttributeError, OverflowError) as exc:
            report["skip"].append(dict(fieldPath=path, reason=str(exc)))

    if previous != staged:
        required = {"activities": ("title",), "faq": ("question", "answer"),
                    "amenities": ("code", "state"), "prices": ("label", "amountMin", "unit", "currency", "validUntil")}
        if any(item.get(key) in (None, "") for section, keys in required.items()
               for item in staged["payload"].get(section) or [] for key in keys):
            report["skip"].extend(dict(fieldPath=d["fieldPath"], reason="incomplete guide")
                                  for d in report["diff"] if d["fieldPath"] not in MASTER)
            report["diff"] = [d for d in report["diff"] if d["fieldPath"] in MASTER]
            return report
        report.update(draft={**guard, **staged}, previous=previous)
    return report


def rollback(report, confirmed, current):
    """Use a separately recorded post-save snapshot. Never overwrite later edits."""
    if (report["identity"] != identity(confirmed) or identity(confirmed) != identity(current)
            or version(confirmed) != version(current) or content(confirmed) != content(current)):
        raise ValueError("state changed after import")
    result = dict(dryRun=True, draft=None, master={}, guard=version(current))
    for field, value in report["master"].items():
        if confirmed[field] != value or current[field] != value:
            raise ValueError("master changed after import")
        result["master"][field] = next(d["before"] for d in report["diff"] if d["fieldPath"] == field)
    if report["draft"]:
        if (not confirmed["guide"]["draft"] or version(current)["expectedVersion"] == report["guard"]["expectedVersion"]
                or any(report["draft"][key] != val for key, val in content(current).items())):
            raise ValueError("cannot confirm saved draft")
        result["draft"] = {**version(current), **report["previous"]}
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--rollback", action="store_true")
    parser.add_argument("inputs", nargs=3, type=Path)
    args = parser.parse_args()
    a, b, c = [path.read_text(encoding="utf-8-sig") for path in args.inputs]
    if args.rollback:
        output = rollback(json.loads(a), json.loads(b), json.loads(c))
    else:
        output = plan(json.loads(a), json.loads(b), list(csv.DictReader(c.splitlines(keepends=True))),
                      datetime.now(timezone.utc))
    print(json.dumps(output, indent=2))
