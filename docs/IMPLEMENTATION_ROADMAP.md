# Implementation roadmap

## Phase 0: discovery and foundation
Complete repository/environment audit; approve architecture and data contracts; verify installed .NET/Node tooling and PostgreSQL availability; document local setup. Deliver this document set before application scaffolding.

## Phase 1: SaaS foundation
Scaffold React/TypeScript/Vite and ASP.NET Core modular monolith; add PostgreSQL/EF Core migrations; implement authentication, organisations, membership, roles and tenant isolation; build a data-backed dashboard and empty states. Add unit/integration/multi-tenant tests as each capability lands.

## Phase 2: workflow foundation
Workflow CRUD, immutable versions, node registry/schema validation, graph validation, manual trigger and deterministic sequential engine, execution history and idempotency.

## Phase 3: visual builder
React Flow editor, typed node configuration, backend validation, save/publish/version behavior and test execution.

## Phase 4: durable automation
Background jobs, schedules/webhooks, retries/checkpoints/cancellation, observability and recovery.

## Phase 5: integrations
Webhook, email, spreadsheet, chat and generic REST adapters with real configuration, OAuth, secret handling and provider verification.

## Phase 6: AI
Provider abstraction, structured classification/extraction/summarization, usage controls and validated workflow proposals.

## Phase 7: agents and documents
Approval-gated tools, secure document pipeline, OCR, retrieval and permission-aware RAG.

## Phase 8: commercialization
Entitlements, metering, subscriptions and billing provider abstraction; research South African providers before selecting one.

## Phase 9: production readiness
Docker/CI, Azure deployment, managed services, monitoring, backups, restore and security/performance assessments.

## Gate criteria
Each phase has passing relevant automated tests, migration/recovery notes, documented setup, and no claims of unverified external capability. Do not begin later infrastructure solely for appearance; introduce it when the phase requires it.

