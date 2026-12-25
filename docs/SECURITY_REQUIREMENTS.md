# Security requirements

## Identity and tenant boundaries
Use established identity libraries and secure cookies/tokens; require server-side membership and role checks for every tenant operation. Do not trust a tenant ID supplied by the client. Use tenant-aware foreign keys and query scoping, with cross-tenant denial tests. Protect invitations, sessions, recovery and OAuth state against replay and fixation.

## Secrets and data
Use managed secret storage in production and envelope encryption for local development. Redact credentials, tokens, document contents and unnecessary personal information from logs. Apply TLS, encryption at rest, retention/deletion rules, access auditing and least privilege. Assess POPIA obligations with qualified review; do not claim compliance without that assessment.

## Input and execution
Validate request, workflow, node, AI output and file schemas on the server. Bound request sizes, execution duration, concurrency, retries and file uploads. Never execute arbitrary user or model code. Require explicit permissions and approval for sensitive actions. Protect webhooks against spoofing and replay. Protect generic HTTP actions against SSRF and redirect/DNS bypass.

## Operational controls
Apply rate limiting, secure error responses, dependency updates/scanning, backups and restore exercises, structured audit records, correlation IDs and monitoring. Isolate integration failures. Ensure idempotency and document external exactly-once limits. Define incident response and retention policies before production.

## Threats to verify
Cross-tenant IDOR, privilege escalation, session theft, CSRF, OAuth callback abuse, SSRF, webhook replay, prompt injection, unauthorized tools, secret leakage, malicious uploads, resource exhaustion and dependency compromise.

