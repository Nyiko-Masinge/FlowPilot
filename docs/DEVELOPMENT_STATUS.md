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

### Known limitations
The queue currently uses SQLite. PostgreSQL is not configured and its EF provider is unavailable at the compatible version in the offline package cache, so this is not a verified shared multi-instance queue. Lease claiming needs provider-specific atomic concurrency for multiple workers. Execution engine currently computes the graph before persisting step rows; it does not resume from the last completed node and external side effects are not idempotent. Cancellation is observed before execution but cannot interrupt a synchronous node already running. Schedules and signed webhook triggers are not implemented.

### Testing
Existing 8 backend tests passed before this worker change. Re-run tests after further queue work; currently no new worker concurrency, retry, cancellation or recovery integration tests exist.
