# TM-250 — Implementation plan

Spec: `specs/TM-250-spec.md`. Branch: `chore/tm-250-migration-gate`. Every task: test first, then code.

| # | Task | Files | Verification | Done when |
|---|---|---|---|---|
| 1 | Gate script tests (red) | `database/tests/check-migration-gate.test.sh` | `bash database/tests/check-migration-gate.test.sh` fails because the script is missing | Test file covers spec §3.1–3.4 and §4 |
| 2 | Gate script (green) | `database/check-migration-gate.sh` | same command passes | All cases pass |
| 3 | Workflow | `.github/workflows/migration-gate.yml` | YAML parses; labels reach the script through `env`, never through shell text | Workflow runs the self-test, then the gate |
| 4 | Docs | `CONTRIBUTING.md`, `.github/pull_request_template.md` | Read through | Rule, label meaning and order are described |
| 5 | Review and PR | — | Self-review of the diff against the spec | PR opened against `develop`, not merged |

Not run: `dotnet test`. No .NET file is touched, so the suite cannot be affected; CI runs it on the PR.
