# FlowPilot architecture proposal

## Repository audit
The repository contains a single `README.md` (`# FlowPilot`, description: `System to automate workflows`) and Git metadata. The initial commit is `6699be9`; working tree was clean on `main` tracking `origin/main`. No frontend, backend, database, tests, containers, environment templates or deployment configuration were present. Therefore no application behavior or stack can be claimed to exist.

## Proposed architecture
Start as a modular monolith: React + TypeScript + Vite frontend, ASP.NET Core Web API in C#, EF Core, PostgreSQL. Keep identity/organisations, workflows, execution, integrations, AI, approvals, observability and commercial entitlements as distinct modules with explicit interfaces. Use REST/OpenAPI at the API boundary. The browser never executes workflow logic or receives provider secrets.

The API authenticates the user, resolves organisation membership and permissions, then invokes application services. Persistence enforces tenant-aware keys and query filters; sensitive operations additionally use explicit resource authorization. PostgreSQL is the system of record. JSONB is reserved for versioned node configuration and execution payloads with schema validation.

For background work, introduce Hangfire when Phase 4 needs durable scheduling; begin with a narrow execution abstraction so queue technology can change. Redis is optional until coordination/caching demands it. Blob storage is introduced with document processing. Keep deployment-specific services behind interfaces.

## Phase 1 layout proposal
`src/frontend` (React app), `src/backend/FlowPilot.Api`, `FlowPilot.Application`, `FlowPilot.Domain`, `FlowPilot.Infrastructure`; `tests/backend` and `tests/frontend`; `docs`. Confirm SDK/package availability and local environment before scaffolding.

## API boundary
Version REST routes. Derive user identity from validated authentication, never from caller-supplied tenant claims without membership checks. Require organisation context on tenant routes. Use stable error envelopes, pagination, request validation, idempotency on trigger/action endpoints, and correlation IDs.

## Deployment direction
Local development via documented environment configuration and PostgreSQL; production target Azure with managed PostgreSQL, Key Vault, Blob Storage and Application Insights. Add Docker and CI only alongside a reproducible application milestone.

