# CLAUDE.md — QaaS.Runner.E2ETests

## Purpose
End-to-end integration tests that run full QaaS workflows against real infrastructure (RabbitMQ, etc.).

## Key Files
- `test.qaas.yaml` — Main E2E test configuration
- `Generators/` — Custom test data generators
- `Assertions/` — Custom E2E assertion hooks
- `Probes/` — Custom E2E probe hooks
- `Variables/` — External variable files for YAML template rendering
- `Program.cs` — Test entrypoint

## Running
```bash
dotnet test QaaS.Runner.E2ETests/QaaS.Runner.E2ETests.csproj
```

Run the native Temporal acceptance suite from the solution root with Python, the
Temporal CLI (tested with 1.10.1), and Moto's `moto_server` executable on PATH:

```sh
python QaaS.Runner.E2ETests/Cases/Temporal/run_acceptance.py
```

It starts disposable loopback services on ports 18628–18630, runs the real
Runner YAML fixture with a .NET worker, and checks Moto's access log. The
local-only credentials in the fixture are for those disposable services.
