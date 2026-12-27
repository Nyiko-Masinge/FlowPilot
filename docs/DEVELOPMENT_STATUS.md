# Development status

## Phase 0 — repository audit and architecture

### Implemented functionality
Repository audit and product, architecture, database, integration, AI, security and roadmap documentation are complete.

### Repository and stack
Initial repository had only README and Git metadata. No existing app, database, tests or deployment configuration was detected.

## Phase 1 — foundation (in progress; partial)

### Implemented functionality
- ASP.NET Core 9 API scaffold.
- `GET /api/health` service health endpoint.
- `GET /api/dashboard` returns a typed empty summary (not backed by persisted data).
- React + TypeScript dashboard shell with navigation, metric cards and clear empty state.
- Responsive frontend pages for overview, workflows, executions, approvals, integrations, templates and settings.
- Dashboard attempts to load `/api/dashboard` and displays API connection state; workflow name drafts are saved locally in the browser.
- Workflow creation dialog, workflow list search, responsive mobile navigation and page-specific empty states.
- Local development instructions in README.

### Architecture changes
Created `src/backend/FlowPilot.Api` and `src/frontend`. API and dashboard are foundations only; they do not yet constitute an authenticated SaaS.

### Database changes
None. No PostgreSQL service is available in the environment and Docker daemon is unavailable. Persistence and migrations are not implemented.

### API changes
Added health and dashboard summary endpoints. No authentication or tenant context exists yet; these endpoints must not be treated as production tenant data APIs.

### AI functionality
None.

### Automation functionality
None. No workflow definitions, triggers, integrations or execution engine exist.

### Testing and build
`dotnet build src/backend/FlowPilot.Api/FlowPilot.Api.csproj --no-restore` succeeded. NuGet vulnerability metadata lookup emitted NU1900 because nuget.org could not be reached. No automated tests were added or run.

### Security
No user data or credentials are handled yet. Authentication, server-side role checks, tenant isolation, secret storage and audit logging remain required before real customer data is introduced.

### Known issues
- Frontend dependencies have not been installed or built because npm install stalled under restricted network access.
- Workflow drafts are browser-local only, not authenticated or shared across users.
- Dashboard counters come from the API's static empty response.
- No PostgreSQL runtime, migrations, authentication, organisation/member APIs or workflow functionality.
- Docker daemon unavailable; external NuGet access is limited.

### Next priorities
Complete team membership/role management, frontend dependency installation/build, PostgreSQL configuration/migrations and authenticated dashboard data. Add tests with each implemented capability.

## Phase 2 — workflow foundation (in progress)

### Implemented functionality
- Tenant-scoped workflow list/create/read/update API endpoints.
- Immutable workflow definition versions saved in SQLite; active workflows reject definition edits.
- Backend graph validation for schema version 1, supported node types, unique IDs, references and cycles.
- Publish validates the current definition; deactivate endpoint.
- Manual execution stores status/result/error and pins the selected definition version.
- Execution history endpoint (latest 100 records per organisation).
- Workflow frontend now loads from the selected organisation API, creates persisted drafts, edits versioned JSON, publishes/deactivates workflows and invokes manual runs.

### Supported engine nodes
`trigger.manual`, `data.set`, `logic.condition`, `action.log`. Conditions select `true`/`false` edges. Execution is synchronous in the API process; there are no durable jobs, retries or external side effects yet. `action.log` is a no-op placeholder and should not be described as a real integration action.

### Database changes
Added Workflow, WorkflowVersion and WorkflowExecution entities. Added an idempotent, versioned SQLite schema migrator (`SchemaMigrations`, version 1) for users, organisations, memberships, workflows, versions and executions. PostgreSQL is not configured.

### Security
Workflow endpoints require cookie authentication and verify the caller is a member of the route organisation. Cross-tenant misses return 404. No role distinctions are enforced because Phase 1 role management is incomplete.

### Testing
`dotnet test tests/backend/FlowPilot.Api.Tests/FlowPilot.Api.Tests.csproj --no-restore` passed (5 tests): graph ordering, cycle rejection, data node output, tenant membership/role scope, and migration idempotence. Restore succeeded using the local NuGet cache. Frontend `npm run build` passed with Vite. TypeScript typecheck is available as a separate script but missing React type packages could not be downloaded in this network-limited environment.

### NuGet restore note
`Directory.Build.props` disables NuGet audit metadata retrieval because nuget.org is unavailable in this environment; this removes NU1900 while offline. Vulnerability auditing must be rerun in a network-enabled environment. `global.json` pins SDK 9.0.306, which is installed here.

### Next priorities
Add durable background execution and step-level persistence, expand role permissions, add API-level auth/CSRF and publication tests, and install React type packages when registry access is available. Keep production PostgreSQL migration/provider configuration as a separate deployment milestone.

## Phase 3 — visual workflow builder (in progress)

### Implemented functionality
- Replaced raw JSON editing with a visual node canvas, node palette and configuration panel.
- Supports adding/removing manual trigger, data set, condition and log action nodes; connecting nodes; editing basic node configuration; saving as a new backend-validated version.
- Execution history is displayed from the organisation-scoped API.

### Known issues
The canvas is a lightweight in-house implementation. `@xyflow/react` could not be restored because the npm registry is unreachable, so this is not yet the specified React Flow implementation. Canvas placement is currently basic and edge editing does not yet configure conditional branch labels.

## Phase 4 — durable automation (in progress)

### Implemented functionality
- Replaced the in-memory work channel with a database-backed `DurableJobs` table and a polling worker that leases queued/expired jobs.
- Execution submission persists a job and returns HTTP 202. The worker records attempts, bounded exponential retry delays, completion/failure and per-node step records.
- Added an authenticated cancellation endpoint for queued/running executions.
- Added schema migration version 3 for job persistence.
- Added interval schedules (5 minutes–7 days) and a polling scheduler that enqueues runs for active workflows.
- Added webhook trigger registration and signed webhook endpoint: 5-minute timestamp window, HMAC-SHA256, 256 KB body limit, JSON object validation and event-ID deduplication.
- Schema migration versions 7 and 8 add schedule/webhook and delivery tables.

### Known limitations
The queue currently uses SQLite. The cached Npgsql EF provider is 8.0.4, while this application uses EF Core 9; no compatible provider or PostgreSQL server is available here, so PostgreSQL persistence and shared multi-worker behavior are not configured or verified. Lease claiming also needs provider-specific atomic concurrency for multiple workers. Current built-in nodes now checkpoint their resulting data after each node and retries resume at the next node. This is safe for the current deterministic nodes, which have no external side effects; future provider actions need idempotency keys and reconciliation before enabling automatic retries. The synchronous node engine checks cancellation between nodes and the worker enforces a 30-second execution limit; a future blocking node cannot be interrupted until its handler accepts cancellation. Schedule interval and webhook setup controls are available in the workflow UI. HMAC webhooks require server configuration `Webhooks:HmacKey` / `FLOWPILOT_WEBHOOK_HMAC_KEY`.

### Testing
API tests pass (15 total) using temporary output, including HMAC signature/tamper/stale timestamp checks, webhook event-ID uniqueness, schedule due-time logic, deterministic checkpoint resume, queue lease claims and a mocked structured AI response. The frontend production build passes. These tests do not exercise the HTTP webhook endpoint, end-to-end scheduled delivery, cancellation during active execution, or multiple PostgreSQL workers.

## Agents — initial capability (in progress)

- Added tenant-scoped agent definitions and run records, versioned schema migration 5, and a closed read-only `text.classify` capability.
- Added an OpenAI chat completions provider adapter using a server-only `OPENAI_API_KEY` / `OpenAI:ApiKey`, strict result bounds, timeout, and token usage recording.
- Added authenticated API endpoints for listing/creating agents and running classification; added a UI page for creating and trying the enquiry triage agent.
- No action tools are registered. The agent cannot make external changes. Agent runs require real provider credentials and were not live-tested.
- API compiles with zero warnings using a temporary output folder because a previously started API process currently locks the normal build output. Frontend production build passes.

## Phases 5–9 — implementation status

### Phase 5: integrations
- Added a tenant-scoped integration catalog and connection list/create/delete APIs plus a Connections screen.
- Credential JSON is encrypted with ASP.NET Core Data Protection before persistence; API responses omit credential material. Data Protection keys can be persisted with `DataProtection:KeysPath` and must be shared and backed up for multi-instance production.
- Connections are labelled `CredentialsStored`; Gmail, Outlook, Sheets, Excel/OneDrive and Slack OAuth consent/callback, token refresh, provider health checks, and workflow action adapters are not implemented. Generic REST execution and SSRF-safe host controls are also still required. Do not treat stored credentials as a connected application.
- Added SQLite schema migration 9.

### Phase 6: AI
- Server-side OpenAI features now include classification, extraction, summarisation, response drafting and validated workflow proposals. Workflow proposals are returned for review and are never automatically saved or published. A frontend AI workspace exposes these operations.
- Added an organisation-scoped AI usage ledger with feature, model and input/output token counts.
- Multiple model providers, tenant usage limits, cost/latency reporting and live-call verification are not complete. Live calls require `OPENAI_API_KEY` and were not verified here.

### Phase 7: agents and document intelligence
- Existing agent runs are tenant-scoped and the proposed task requires human approval before creation.
- Controlled side-effect tools, document upload/extraction, OCR, embeddings, permission-filtered RAG and retrieval are not implemented. Document providers and storage/retention requirements need deployment configuration.

### Phase 8: SaaS commercialisation
- No subscription, billing, payment processing, metering/entitlements or onboarding flow is implemented. Payment provider selection and credentials remain open.

### Phase 9: production readiness
- Added API and frontend Dockerfiles, an Nginx API proxy, persistent local SQLite/Data Protection volumes, and a GitHub Actions backend/frontend build-and-test workflow.
- Docker images and compose were not built or run because the Docker daemon is unavailable. This compose setup uses SQLite; it is not a production multi-instance database setup. Cloud deployment, PostgreSQL, managed secret storage, telemetry/monitoring, backups/restore drills, performance tests and external security assessment remain outstanding.
