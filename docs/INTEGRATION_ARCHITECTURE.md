# Integration architecture

## Contract
Each integration is a backend adapter with declared capabilities, input/output schemas, authentication method, scopes, rate limits, timeout and retry classification. The registry exposes only supported trigger/action definitions. Adapters receive tenant and connection context from trusted application services, never from untrusted node payload alone.

## Connection lifecycle
Create connection, complete OAuth or credential setup, validate scopes and provider access, store encrypted secret material in a managed secret store (or envelope-encrypted database during local development), record only a secret reference, expose health state, refresh/rotate, and revoke. Tokens and secret values must not appear in logs or API responses.

## Execution
Normalize provider results into versioned contracts. Validate inputs and outputs. Apply bounded timeouts, provider-aware rate limiting and retry only for transient failures. Use idempotency keys when the provider supports them; record ambiguity when a side effect may have succeeded but its response was lost. Webhooks require signature verification, timestamp/replay checks, size limits and idempotent event handling.

## Initial sequence
Build generic webhook foundations with workflow execution, then add Gmail/Outlook, Sheets/Excel, Slack and generic REST in separate increments. Do not mark providers connected until credentials and live calls have been verified. OAuth callback URLs, app registrations, allowed scopes and secret-store setup are deployment configuration.

## SSRF controls
Generic REST destinations require scheme/host policy, DNS and resolved-address checks, private/link-local/metadata address blocking, redirect revalidation, response-size limits and egress controls. Never allow credentials to be forwarded to arbitrary hosts.

