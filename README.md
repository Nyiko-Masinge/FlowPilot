# FlowPilot

FlowPilot is a business process automation platform. The repository currently contains the initial dashboard shell and API foundation; authentication, tenant persistence and workflow execution are still under development.

## Local development

Requirements: .NET 9 SDK and Node.js 20+.

Start the API:

```powershell
dotnet run --project src/backend/FlowPilot.Api
```

The API exposes authentication, organisation membership, workflow CRUD/versioning, validation, publishing, manual execution and execution history endpoints, plus `GET /api/health` and a development OpenAPI document at `/openapi/v1.json`. SQLite migrations run on startup in local development.

Start the frontend after installing dependencies:

```powershell
cd src/frontend
npm install
npm run dev
```

The workflow screen creates and manages organisation-scoped workflow definitions through the API. The editor uses versioned JSON definitions; supported nodes are currently `trigger.manual`, `data.set`, `logic.condition`, and a no-op `action.log`. Manual runs execute synchronously in the API process.

Run backend tests with:

```powershell
dotnet test tests/backend/FlowPilot.Api.Tests/FlowPilot.Api.Tests.csproj
```

The dashboard currently displays an explicit empty workspace state. It does not claim to be connected to a database. PostgreSQL and Docker daemon availability are prerequisites for the next persistence milestone.
