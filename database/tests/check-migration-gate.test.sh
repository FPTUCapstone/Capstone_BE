#!/usr/bin/env bash
# TM-250: tests for database/check-migration-gate.sh. No database or network needed.
set -uo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
GATE="$HERE/../check-migration-gate.sh"
failures=0
cases=0

# run_gate "<labels>" <<< "<changed paths>"  ->  sets $code and $output
run_gate() {
  local labels="$1"
  output="$(PR_LABELS="$labels" bash "$GATE" 2>&1)"
  code=$?
}

expect() {
  local name="$1" want_code="$2" want_text="${3:-}"
  cases=$((cases + 1))
  if [[ "$code" -ne "$want_code" ]]; then
    echo "FAIL: $name (exit $code, wanted $want_code)"; echo "$output" | sed 's/^/    /'
    failures=$((failures + 1)); return
  fi
  if [[ -n "$want_text" && "$output" != *"$want_text"* ]]; then
    echo "FAIL: $name (output lacks '$want_text')"; echo "$output" | sed 's/^/    /'
    failures=$((failures + 1)); return
  fi
  echo "ok:   $name"
}

run_gate "" <<< ""
expect "no changed files passes" 0

run_gate "" <<< $'src/TripMate.Api/Program.cs\nREADME.md'
expect "non-migration files pass" 0

run_gate "" <<< "database/migrations/20261210_tm248_add_poi_city.sql"
expect "migration without label fails" 1 "20261210_tm248_add_poi_city.sql"
expect "failure names the label" 1 "migration-coordinated"

run_gate "bug,migration-coordinated" <<< "database/migrations/20261210_tm248_add_poi_city.sql"
expect "migration with label passes" 0

run_gate "bug , migration-coordinated , ci" <<< "database/migrations/20261210_tm248_add_poi_city.sql"
expect "label with spaces around the commas passes" 0

run_gate "migration-coordinated-later" <<< "database/migrations/20261210_tm248_add_poi_city.sql"
expect "look-alike label does not pass" 1

run_gate "" <<< "database/migrations/rollback/20261210_tm248_add_poi_city.sql"
expect "rollback file only passes" 0

run_gate "" <<< $'database/migrations/notes.md\ndatabase/migrations/sub/x.sql'
expect "non-sql and nested files are not migrations" 0

run_gate "" <<< $'database/migrations/20261210_a.sql\r\n'
expect "CRLF path is still detected" 1 "20261210_a.sql"

run_gate "" <<< $'database/migrations/20261210_a.sql\ndatabase/migrations/20261211_b.sql'
expect "every migration is listed" 1 "20261211_b.sql"

run_gate "" <<< $'src/A.cs\ndatabase/migrations/20261211_b.sql'
expect "migration among other files fails without label" 1

echo
if [[ "$failures" -ne 0 ]]; then
  echo "$failures of $cases checks failed."; exit 1
fi
echo "All $cases checks passed."
