# Database design proposal

## Principles
PostgreSQL is authoritative. Use UUID primary keys, UTC timestamps, explicit foreign keys, restrictive deletes for historical execution records, and organisation-aware uniqueness. Tenant ownership is a first-class column on all tenant-owned records. Apply both application authorization and database constraints; evaluate PostgreSQL row-level security before production.

## Core identity tables
- `Users`: identity provider subject, normalized email, display name, status, timestamps.
- `Organisations`: name, slug, locale/time zone, settings JSONB, timestamps.
- `OrganisationMembers`: organisation_id, user_id, role, status, invited/accepted timestamps; unique `(organisation_id,user_id)`.
- `RefreshTokens` (only if custom refresh tokens are used): hashed token, user_id, expiry, revocation metadata; never store raw tokens.

## Workflow and execution tables
- `Workflows`: organisation_id, name, description, status, owner_user_id, timestamps, archived_at.
- `WorkflowVersions`: organisation_id, workflow_id, version number, schema version, definition JSONB, created_by, published_at; unique `(organisation_id,workflow_id,version)`.
- `WorkflowExecutions`: organisation_id, workflow_id, workflow_version_id, status, trigger source, idempotency key, correlation_id, timestamps, error summary; unique tenant/idempotency scope.
- `ExecutionSteps`: organisation_id, execution_id, node_id, attempt, status, input/output JSONB (redacted/minimized), timestamps, error code; unique `(execution_id,node_id,attempt)`.
- `ExecutionEvents`: append-oriented lifecycle/audit events. `ExecutionVariables` and `ExecutionRetries` only when query needs justify separate tables.

## Integration, AI, approvals, billing and audit
- `IntegrationCatalog` is global metadata; `IntegrationConnections` is tenant-scoped and stores secret references, scopes and health state, not plaintext secrets.
- `WebhookSubscriptions`: tenant, workflow/version reference, hashed signing secret reference, status, replay window metadata.
- `AIUsageRecords`: tenant, provider/model, feature, token counts, cost estimate, request correlation and timestamp; avoid retaining prompts by default.
- `PromptTemplates`: controlled, versioned templates; `AIToolDefinitions` are application registry metadata. `AIExecutionRecords` track validated requests/outcomes.
- `DocumentProcessingRecords`: tenant, storage reference, type, processing state, extraction metadata and retention timestamps.
- `ApprovalRequests` and `ApprovalDecisions`: tenant, execution/step, assigned approver, state, decision, comments and immutable decision history.
- `SubscriptionPlans` (global), `Subscriptions`, `UsageRecords`, `BillingRecords` (tenant-scoped); payment provider references only.
- `AuditLogs`: tenant, actor, action, resource type/id, correlation, timestamp and minimized metadata.

## Constraints and indexes
Use composite foreign keys `(organisation_id, resource_id)` where practical to prevent cross-tenant references. Index tenant plus common lookup/order columns, e.g. `(organisation_id,status,created_at)`, and unique `(organisation_id,slug)` / `(organisation_id,workflow_id,version)`. Avoid cascading deletion from workflows to executions; archive workflows and apply documented retention/purge jobs. Encrypt secrets outside ordinary row payloads and rotate references.

