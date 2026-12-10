#!/usr/bin/env bash
# TM-250: PR gate for schema changes.
#
# Reads the paths changed by a pull request (added, modified or renamed), one per line, from stdin.
# If any of them is a migration file directly under database/migrations/*.sql (rollback/ is ignored),
# the PR must carry the label "migration-coordinated" (override with GATE_LABEL).
#
# Why: the BE auto-deploys on every merge to develop, but db-migrate can only run from develop, so the
# new code is live before the schema change unless the merge is coordinated (TM-248 outage, 10/12/2026).
#
# Environment:
#   PR_LABELS    comma-separated labels of the pull request (data only, never evaluated by the shell)
#   GATE_LABEL   label that satisfies the gate (default: migration-coordinated)
#
# Exit codes: 0 = gate passes or does not apply, 1 = migration without the label.
set -euo pipefail

gate_label="${GATE_LABEL:-migration-coordinated}"
pr_labels="${PR_LABELS:-}"

migrations=()
while IFS= read -r path || [[ -n "$path" ]]; do
  path="${path%$'\r'}"
  if [[ "$path" =~ ^database/migrations/[^/]+\.sql$ ]]; then
    migrations+=("$path")
  fi
done

if [[ "${#migrations[@]}" -eq 0 ]]; then
  echo "No schema migration in this pull request; the migration gate does not apply."
  exit 0
fi

has_label=0
IFS=',' read -r -a labels <<< "$pr_labels"
for label in "${labels[@]:-}"; do
  label="${label#"${label%%[![:space:]]*}"}"
  label="${label%"${label##*[![:space:]]}"}"
  if [[ "$label" == "$gate_label" ]]; then
    has_label=1
  fi
done

if [[ "$has_label" -eq 1 ]]; then
  echo "Schema migration detected and the '$gate_label' label is present:"
  printf '  - %s\n' "${migrations[@]}"
  exit 0
fi

echo "::error title=Migration gate::This pull request changes the database schema but has no '$gate_label' label."
echo "Changed migration files:"
printf '  - %s\n' "${migrations[@]}"
cat <<EOF

The BE deploys to Railway as soon as this PR is merged into develop, while db-migrate can only run from
develop. Without coordination the new code reaches production before the schema change (TM-248, 10/12/2026:
about 31 minutes of HTTP 500 on itinerary detail, pre-trip-check and itinerary generation).

Add the '$gate_label' label once you have confirmed ALL of the following:
  1. The migration is additive / backward compatible: the previous release still works on the new schema.
     (A destructive change, such as dropping a column the old code reads, needs the reverse order: ask first.)
  2. The azure-db approver knows this merge is coming.
  3. You will dispatch db-migrate on develop (dry run, then real) right after the merge.

See CONTRIBUTING.md, "Database migrations".
EOF
exit 1
