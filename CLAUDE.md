# CLAUDE.md
Read README.md first. Stack: .NET 8 minimal API, EF Core + PostgreSQL, React/TS PWA.
Rules (see docs/AssetLogger-Developer-Onboarding-and-Handover-Guide.pdf, section B8 - do not bend without an agreed issue):
- src/AssetLogger.Domain has no package references; business rules live there, with tests.
- Evidence tables are append-only. Corrections = new log with supersedes_log_id.
- Published template versions never change. Tenant filter always on; IgnoreQueryFilters only in the scan and login lookups.
- New migration = new numbered file, no BEGIN/COMMIT. Never edit an applied migration.
- Enums are smallint: append only. Timestamps UTC. Compliance is computed, never stored.
- DTO changes go in Contracts/Dtos.cs AND clients/app/src/api/types.ts AND mock.ts.
Before finishing: dotnet build (0 warnings), dotnet test, npm run build, reset DB, scripts/smoke.py.
Fix causes, not symptoms. Report what you ran, what failed, what you changed.
