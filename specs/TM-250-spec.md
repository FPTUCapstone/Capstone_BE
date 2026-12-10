# TM-250 — PR gate for schema changes (BE deploys before its migration)

Status: **APPROVED 11/12/2026** by the developer ("sửa cho tôi và tạo PR luôn", after the root-cause explanation).
Jira: https://tripmate-capstone.atlassian.net/browse/TM-250
Base: `origin/develop` @ `0ca23e6a`

## 1. Why

10/12/2026: PR #308 (TM-248) merged 19:47 VN and Railway deployed it at once; its migration
`20261210_tm248_add_poi_city.sql` was applied at 20:18. For ~31 minutes every call that loads a
`catalog.POIs` entity returned 500 (itinerary detail, `pre-trip-check`, itinerary generation).

Facts that shape the fix:

* `db-migrate` runs **only from `develop`** (`github.ref == 'refs/heads/develop'`, environment
  `azure-db` with a required reviewer). A migration therefore cannot be applied before its PR is merged.
* Railway deploys `develop` on every merge. The deployment is configured outside this repository.
* The Docker image does not contain `database/`, and the ledger `dbo.SchemaMigrations` does not list the
  20 oldest files, so a runtime "pending migrations" health check would be a larger, riskier change and
  would report false positives without a baseline cutoff.
* CI cannot see the problem: tests build a fresh database from the scripts, not the shared Azure one.

## 2. Decision

Add an **advisory PR gate** that makes the schema change visible and forces a conscious decision, and
document the rule. Nothing in the deploy path changes.

### 2.1 Gate rule

A pull request that **adds, modifies or renames** a file directly under `database/migrations/*.sql`
(files in `database/migrations/rollback/` are ignored) must carry the label `migration-coordinated`.
The label means the author confirms all of:

1. the migration is additive / backward compatible, so the previous release still works on the new schema;
2. the `azure-db` approver knows the merge is coming;
3. `db-migrate` (dry run, then real) will be dispatched on `develop` right after the merge.

Without the label the check `Migration gate` fails with these instructions. The check re-runs when the
label is added or removed. PRs without migration files pass untouched.

### 2.2 Not in this task

* Making the check required in branch protection (repository admins decide).
* Blocking traffic while migrations are pending (Railway healthcheck/deploy hook) and automatic
  `db-migrate` on push: both change the deploy policy and need admin access. Tracked as a recommendation
  in the PR description.

## 3. Acceptance criteria

1. Added/modified/renamed migration + no label → exit 1 with the file names and the label name.
2. Same PR with the label (among other labels) → exit 0.
3. Only rollback files, only non-migration files, or no files → exit 0.
4. A look-alike label (e.g. `migration-coordinated-later`) does not satisfy the gate.
5. The workflow passes the label list through the environment (no shell interpolation of PR data).
6. `CONTRIBUTING.md` and the PR template describe the rule.

## 4. Edge cases

* Windows line endings in the path list are tolerated.
* Labels may be separated by `,` with spaces around them.
* A path like `database/migrations/notes.md` or `database/migrations/sub/x.sql` is not a migration.
