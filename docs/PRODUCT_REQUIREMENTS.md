# FlowPilot product requirements

## Product goal
FlowPilot helps organisations automate repetitive business processes using validated workflows, controlled AI, integrations and human approvals. The initial customer focus is South African SMEs and service businesses, with an architecture that can support international customers.

## Product principles
- Backend owns workflow validation, permissions and execution.
- Workflows are versioned; executions pin the version they started with.
- AI proposes structured workflow definitions and never publishes or runs them without authorisation.
- Tenant isolation applies to data, secrets, execution and retrieval.
- Operational state and errors are visible and recoverable where safe.
- UI must describe actual capabilities, not placeholders.

## Initial user roles
Platform Administrator; Organisation Owner; Organisation Administrator; Workflow Administrator; Automation Developer; Team Member; Read-Only Viewer. Organisation membership and permissions are enforced server-side.

## Initial scope (Phase 1)
Authentication, organisation creation and switching, membership and role foundations, tenant-scoped APIs and a basic dashboard. Workflow execution, integrations, AI and billing remain later phases.

## Functional requirements
1. Users can register, sign in and manage sessions securely.
2. Users can belong to multiple organisations and switch active organisation.
3. Organisation owners/admins can manage members and roles.
4. Tenant-scoped resources cannot be read or modified across organisations.
5. Dashboard displays persisted data only; empty state is explicit when no data exists.
6. Workflow drafts and published versions are separate; publication validates schema and permissions.
7. Executions expose lifecycle, version, correlation, step outcomes, errors and retry history.
8. AI workflow generation returns an editable, validated proposal requiring explicit publication.
9. Integrations report honest connection health and never expose credentials to clients.

## Non-functional requirements
Availability and recovery objectives will be set before production. Use structured logs and correlation IDs; apply bounded execution, request and file limits; make data retention configurable; protect personal information and document handling. Accessibility and responsive layouts are required.

## Acceptance approach
Each capability is complete only when its API, persistence, authorization, failure behaviour and relevant automated tests are implemented. External integrations require real provider configuration and verified calls before being called operational.

