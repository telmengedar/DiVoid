# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Repository layout — this is a monorepo

**DiVoid is a monorepo. The backend, the MCP server, and the frontend all live in this one repository.** Do not go looking for a separate repo when a task touches the MCP or the frontend — it is here. The top-level directories:

- `Backend/` — ASP.NET Core Web API (.NET 9). The REST API and persistence layer.
- `Backend.Teams/` — the Microsoft Teams channel adapter as an optional in-process module (references `Backend`, never the reverse); `Backend.Teams.tests/` — its NUnit tests.
- `Backend.Slack/` — the Slack channel adapter as an optional in-process module (references `Backend`, never the reverse); `Backend.Slack.tests/` — its NUnit tests.
- `Backend.GoogleCloudAlerts/` — the receiver of Google Cloud Monitoring webhook alerts as an optional in-process module (references `Backend`, never the reverse); `Backend.GoogleCloudAlerts.tests/` — its NUnit tests.
- `Backend.ScriptRequests/` — script requests (an agent asks to run a known script, a person decides) as an optional in-process module (references `Backend`, never the reverse); `Backend.ScriptRequests.tests/` — its NUnit tests.
- `Backend.Embeddings.PostgresFunction/` — the PostgresFunction embedding producer (Google's `embedding()` SQL function) as an optional in-process module (references `Backend`, never the reverse); `Backend.Embeddings.PostgresFunction.tests/` — its NUnit tests.
- `Backend.Embeddings.Local/` — the Local embedding producer (EmbeddingGemma 2 on ONNX Runtime, with the tokenizer and model-file download and all ONNX and tokenizer package references) as an optional in-process module (references `Backend`, never the reverse); `Backend.Embeddings.Local.tests/` — its NUnit tests, including the `[Explicit]` `LocalModel` lane.
- `Backend.Host/` — the deployable (Docker image entry point): composes `Backend` with the Local and PostgresFunction embedding modules and the Teams, Slack, Google Cloud alert and script request modules. `Backend` alone also runs.
- `Backend.tests/` — NUnit tests for the core backend.
- `divoid-mcp/` — Python MCP server that wraps the DiVoid REST API (the `mcp__divoid__*` tools). Has its own `CLAUDE.md` (`divoid-mcp/CLAUDE.md`) — read it before touching MCP code.
- `frontend/` — the web frontend.
- `docs/` — holds a residue of six architecture documents pending reconciliation with their DiVoid mirrors (ruling 2026-09-23, DiVoid task **#14833**); new design documents are DiVoid nodes, not files committed here.

`DiVoid.sln` is only the .NET half (Backend, Backend.Teams, Backend.Slack, Backend.GoogleCloudAlerts, Backend.ScriptRequests, Backend.Embeddings.Local, Backend.Embeddings.PostgresFunction, Backend.Host and their test projects); the MCP and frontend are separate toolchains (Python / Node) rooted in their own subdirectories. When a report says "the MCP does X" or "the frontend does Y", the code is in `divoid-mcp/` or `frontend/` respectively — start there, don't assume it lives elsewhere.

## Code contracts (READ BEFORE IMPLEMENTING)

Two contract documents define the engineering standards for this repo. Both are enforced by `jenny-qa-reviewer` during PR review — a violation cites the section number, not personal preference.

- **Backend code contracts** — DiVoid node **#114** (`CODE-CONTRACTS.md`). Read before any backend PR. Sections cover Ocelot idioms, `[AllowPatch]` discipline, predicate composition, controller/service boundaries, error handling, testing.
- **Frontend code contracts** — DiVoid node **#420** (`FRONTEND-CODE-CONTRACTS.md`). Read before any frontend PR. Sections cover Rules of Hooks, stale-closure trap (#387), optimistic-update cache outcome (#412), render-body side-effect ban (PRs #58/#62), fiber-walk-is-theatre rule (PR #63), tautological-negative-`it()` rule (PR #59 + #65), and the load-bearing test discipline (#275).

Fetch both via:
```
DIVOID_URL=$(awk -F= '/^Url=/{print $2}' "$HOME/.claude/secrets/.divoid-online")
DIVOID_KEY=$(awk -F= '/^ApiKey=/{print $2}' "$HOME/.claude/secrets/.divoid-online")
curl -H "Authorization: Bearer $DIVOID_KEY" "$DIVOID_URL/nodes/114/content"  # backend
curl -H "Authorization: Bearer $DIVOID_KEY" "$DIVOID_URL/nodes/420/content"  # frontend
```

These are living documents — when a new incident teaches a lesson, the contract is updated. The latest version on DiVoid is canonical; the section numbers Jenny cites in reviews refer to that live version.

## Build & run

This is a .NET 9 solution (`DiVoid.sln`): `Backend` (ASP.NET Core Web API core), `Backend.Teams` (optional Teams module), `Backend.Slack` (optional Slack module), `Backend.GoogleCloudAlerts` (optional Google Cloud alert module), `Backend.ScriptRequests` (optional script request module), `Backend.Embeddings.Local` and `Backend.Embeddings.PostgresFunction` (optional embedding producer modules), `Backend.Host` (deployable composition) and the NUnit projects `Backend.tests`, `Backend.Teams.tests`, `Backend.Slack.tests`, `Backend.GoogleCloudAlerts.tests`, `Backend.Embeddings.Local.tests` and `Backend.Embeddings.PostgresFunction.tests`.

```bash
dotnet build DiVoid.sln
dotnet run --project Backend.Host                         # core plus modules, via launchSettings.json: http://localhost:5007
dotnet run --project Backend                              # core alone
dotnet test Backend.tests/Backend.tests.csproj            # run all core tests
dotnet test Backend.Teams.tests/Backend.Teams.tests.csproj  # run all Teams module tests
dotnet test Backend.Slack.tests/Backend.Slack.tests.csproj  # run all Slack module tests
dotnet test Backend.GoogleCloudAlerts.tests/Backend.GoogleCloudAlerts.tests.csproj  # run all Google Cloud alert module tests
dotnet test Backend.ScriptRequests.tests/Backend.ScriptRequests.tests.csproj  # run all script request module tests
dotnet test Backend.Embeddings.PostgresFunction.tests/Backend.Embeddings.PostgresFunction.tests.csproj  # run all PostgresFunction module tests
dotnet test Backend.Embeddings.Local.tests/Backend.Embeddings.Local.tests.csproj  # run all Local module tests
dotnet test Backend.tests/Backend.tests.csproj --filter "FullyQualifiedName~Tests.Test1"   # run a single test
```

`Backend/Hosting/ServiceHost.cs` (shared by both entry points) overrides Kestrel to listen on port 80 with HTTP/1+2+3, but the dev profile in `Properties/launchSettings.json` uses port 5007. The dev profile wins under `dotnet run`.

The Pooshit packages (`Pooshit.AspNetCore.Services`, `Pooshit.Ocelot`, `Pooshit.Json`, `Pooshit.Http`) are public **preview** packages on nuget.org — vanilla `dotnet restore` works without any custom feed configuration. Restore failures usually mean a network/proxy issue or that the preview-version qualifier got dropped from a `<PackageReference>` line.

## Architecture

### Big picture

A simple "nodes and links" content store. `Node` records carry typed content (`ContentType` + `byte[] Content` + optional `float[] Embedding`) and are connected by undirected `NodeLink` edges. `NodeType` is a separate table joined into list/get queries so the API exposes types as strings while the DB stores them by id. `User` and `ApiKey` entities back two authentication schemes: `ApiKey` (service callers, CLI agents) and `JwtBearer` (Keycloak OIDC, upcoming web frontend). Both are registered in `Startup.ConfigureServices`; see DiVoid #76 and DiVoid #192.

**Key config value when `Auth:Enabled=true`:** `Keycloak:Audience` must be set to whatever value appears in the `aud` claim of a real access token issued by the DiVoid client (literal string `"DiVoid"` for this realm/client), or the service refuses to start (fail-closed). `DIVOID_KEY_PEPPER` must also be set (≥32 bytes) for the API-key path.

### Data layer (Pooshit.Ocelot)

The whole persistence layer is Ocelot, not EF Core. Key idioms to recognize before editing:

- `IEntityManager` is the singleton DI handle. Build operations with `database.Load<T>()`, `database.Insert<T>()`, `database.Update<T>()`, `database.Delete<T>()`, then `.ExecuteAsync` / `.ExecuteEntityAsync` / `.ExecuteScalarAsync<T>()`.
- Schema is created at startup by `Init/DatabaseModelService` (an `IHostedService`) calling `SchemaService.CreateOrUpdateSchema<T>` for each entity. **To add a new persisted entity, register it there** — there is no migrations folder.
- DB type is configured in `appsettings.json` under `Database:Type`. `"Sqlite"` uses `Database:Source` (file path). Anything else falls through to PostgreSQL using `Host/Port/Instance/User/Password`. See `Extensions/Startup/DatabaseExtensions.cs`.
- Default dev DB is `DiVoid.db3` in the `Backend/` directory and is committed-tracked locally — deleting it forces a fresh schema rebuild on next run.
- Entity classes use Ocelot attributes: `[PrimaryKey]`, `[AutoIncrement]`, `[Index("name")]`, `[Size(n)]`. Multiple `[Index]` attributes with the same name compose a composite index (see `Node.TypeId` + `Node.Name` both tagged `"node"`).

### Field mappers and DTO/entity split

There is a deliberate two-class pattern: `Node` is the DB entity, `NodeDetails` is the API DTO, and `NodeMapper : FieldMapper<NodeDetails, Node>` translates between them. Mappers also define `DefaultListFields` and build the canonical join (e.g., `NodeMapper.CreateOperation` aliases `node` and joins `NodeType` as `type`). When adding a new listable field, add the `FieldMapping` *and* update `DefaultListFields` if it should appear by default.

### Filtering, paging, patching

- List endpoints take a `*Filter : ListFilter` (paging/sorting) plus per-domain fields. `FilterExtensions.ApplyFilter` clamps `Count` to ≤500. The mapper-based overload resolves `Sort` by strict dictionary lookup against the mapper's registered keys — for `NodeMapper` those are `id`, `type`, `name`, `status`; any other value throws `KeyNotFoundException`. Always go through `ApplyFilter` instead of setting `Limit`/`Offset` manually.
- Wildcard handling is in `NodeService.GenerateFilter`: if any name contains `%` or `_` (see `FilterExtensions.ContainsWildcards`), the predicate switches from `IN (...)` to OR-chained `LIKE`. Mirror that pattern when adding new string-array filters.
- `PATCH` endpoints accept JSON Patch-style `PatchOperation[]` and route through `DatabasePatchExtensions.Patch`. Properties **must** be marked `[AllowPatch]` to be patchable; the extension throws `NotSupportedException` otherwise. Supported ops: `replace`, `add`, `remove`, `flag`, `unflag`. Any other op is rejected with 400, and only number and enum properties take ops other than `replace`.

### MVC pipeline specifics

`Startup.cs` configures three things that are easy to overlook:

1. **`JsonStreamOutputFormatter` is inserted at index 0** of `OutputFormatters`. It only handles types implementing `IResponseWriter` (notably `AsyncPageResponseWriter<T>` returned from list endpoints) and streams JSON directly to the response body — list endpoints return that writer, *not* the entity collection. Don't `await` and materialize the page in the controller.
2. **`ArrayParameterBinderProvider` is inserted at index 0** of `ModelBinderProviders`. It enables `?id=1,2,3`, `?id=[1,2,3]`, `?id={1,2,3}`, and repeated `?id=1&id=2` for any array query parameter — this is what makes `NodeFilter.Id`, `Type`, `Name`, `LinkedTo` work from the URL.
3. Request and response bodies go through the Pooshit.Json formatters (`StrictJsonInputFormatter`, a subclass of `JsonInputFormatter`, and `JsonOutputFormatter`, inserted at index 0). A body naming a field its target type does not have answers 400 `badparameter`; `[AcceptedReadFields]` on a request type names the fields of read records it ignores instead. They write enums as strings and read either a number or a case-insensitive name; there is no `JsonStringEnumConverter`.

Errors flow through `Pooshit.AspNetCore.Services` middleware: `Startup.ConfigureServices` registers `AddErrorHandlers()` (the library defaults, including `NotFoundException<T>` → 404) plus fourteen handlers in `Backend/Errors/`: `PropertyNotFoundException` (400), `NotSupportedException` (400), `PathQueryParseException` (400), `SemanticSearchUnavailableException` (400), `UnknownFieldException` (400), `ArgumentException` (400), `AuthenticationFailedException` (401), `AuthenticationUnavailableException` (503), `DatabaseBusyException` (503, a write was not carried out and can be repeated: it found no free slot in `UnitOfWorkRunner` within 15 s, or PostgreSQL aborted its serializable unit because of other writes with 40001 after the eighth attempt, 53200 or 40P01), `AuthorizationFailedException` (403), `ChangeStreamException` (its own status), `MessageReplyException` (its own status), `CallerGoneException` (499, the caller disconnected while waiting in `UnverifiedCallerGate`, or before the write it asked `UnitOfWorkRunner` for was committed) and `Exception` (500, `UnhandledExceptionHandler`). Throwing one of them from a service produces the right HTTP status — don't catch and rethrow as `ProblemDetails`. Handlers are matched along the exception's base-type chain, and an exception with no more specific handler (including a bare `InvalidOperationException`) falls to the `Exception` handler: a 500 `unhandled` response with a neutral text naming the id under which the full exception is logged, so input validation throws `ArgumentException`, never `InvalidOperationException`.

### Routing

Controllers live under `Controllers/` (root, e.g. `HealthController` at `api/health`) and `Controllers/V1/` (e.g. `NodeController` at `api/nodes`). Add new versioned controllers under `Controllers/V1/` and keep the `[Route("api/...")]` prefix.

## Code style

`.editorconfig` and `omnisharp.json` together enforce K&R braces (open brace on same line) and 4-space indentation for `.cs` files (the `UseTabs: true` in `omnisharp.json` is overridden by `.editorconfig`'s `indent_style = space`). `IDE0055` formatting violations are surfaced as warnings. `<Nullable>disable</Nullable>` in `Backend.csproj` — don't add `?` to reference types in this project (the test project is the opposite: `<Nullable>enable</Nullable>`).
