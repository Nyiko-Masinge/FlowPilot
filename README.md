# FlowPilot

FlowPilot is an early business automation platform. It currently includes organisation-scoped workflows, a visual builder, a SQLite-backed execution queue, scheduled and signed webhook triggers, agent enquiry triage, approval-gated task creation, and an integration credential vault.

## Local development

Requirements: .NET SDK 10 (the application targets .NET 9) and Node.js 20+.

Start the API:

```powershell
dotnet run --project src/backend/FlowPilot.Api/FlowPilot.Api.csproj
```

Start the frontend in another terminal:

```powershell
cd src/frontend
npm ci
npm run dev
```

Run backend tests:

```powershell
dotnet test tests/backend/FlowPilot.Api.Tests/FlowPilot.Api.Tests.csproj
```

The API uses SQLite locally. Integration credentials are encrypted with ASP.NET Core Data Protection. Webhook execution requires a server-side `FLOWPILOT_WEBHOOK_HMAC_KEY`; agent runs require `OPENAI_API_KEY`. Neither value is sent to the browser.

## Containers

`docker compose up --build` builds an API container and an Nginx frontend. The Nginx service proxies `/api` requests to the API. This development deployment persists SQLite and Data Protection keys in named volumes. It is a single-instance setup and does not provide PostgreSQL-backed shared queue guarantees.

## Current boundaries

Provider credentials can be saved, but provider OAuth and live Gmail, Outlook, Sheets, Excel/OneDrive and Slack calls are not yet implemented. Existing AI functionality is an OpenAI-backed enquiry classification flow, not the complete Phase 6 feature set. See [the development status](docs/DEVELOPMENT_STATUS.md) and [the implementation roadmap](docs/IMPLEMENTATION_ROADMAP.md) for phase gaps and verification limits.
