# AI architecture

## Boundary
AI is a proposal and transformation capability behind an `IAIProvider` interface. The initial provider may be OpenAI, configured only on the server. Provider/model selection is allowlisted by feature and tenant entitlement. No provider key reaches the browser.

## Structured flow
Construct prompts from minimized, authorized context; request schema-constrained output; parse and validate against application schemas; apply semantic checks and supported-node registry validation; record usage and correlation metadata; return a proposal for user review. Invalid, timed-out or unavailable provider results fail explicitly and are not treated as successful automation.

## Workflow generation
Input is an untrusted business description. The model can return only a versioned workflow proposal using registered node types and schemas. Backend validation checks graph structure, required config, integrations, permissions, limits and missing values. It cannot emit or execute source code. User edits and explicit publish authorization are required.

## Agent tools
Use a closed tool registry with JSON input/output schemas, tenant context, permission checks, resource limits and audit events. Separate read-only tools from side effects; approvals gate sensitive actions. Tool calls are validated and reauthorized at execution time. Treat document and retrieved content as untrusted to reduce prompt injection risk.

## Data and cost
Track provider, model, feature, token counts, latency and estimated cost. Minimize prompt retention; redact sensitive output from logs. Add quotas, rate limits, timeout and cancellation. RAG, embeddings and OCR are later capabilities and must apply tenant and permission filters before retrieval; factual application data should use authorized structured queries.

