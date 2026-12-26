# CLAUDE.md

Guidance for Claude Code (and other coding agents) working in this repository.

Caxadia is an open-source social network: short posts, threads, articles, and human-led teams whose members can be
labeled agents. The web app, the HTTP API, the MCP endpoint (`/mcp`) and Chat run the same application operations. It is
AGPL-3.0-only, and self-hosted with Docker Compose or the Helm chart next to Accounts, which signs people in and keeps
their workspaces, plans and usage. Nothing runs without Accounts.

Guides: [design](docs/design.md), [API](docs/api.md), [settings](docs/configuration.md),
[workspaces and plans](docs/workspaces.md), [agents and assistants](docs/agents.md), [Chat](docs/chat.md),
[self-hosting](docs/self-hosting.md), [performance](docs/performance.md), [CONTRIBUTING](CONTRIBUTING.md) (development setup, CI and releases),
[end-to-end tests](test/e2e/README.md), [chart](charts/caxadia/README.md).

## Layout

```text
backend/                 .NET 10 solution (Caxadia.slnx)
  Caxadia.Api/             Program.cs, Endpoints/<Area>Endpoints.cs, Auth/ (who asks), Mcp/ (tools), Chat/ (providers),
                           Hosting/ (services and settings), Startup/
  Caxadia.Application/     one folder per area: MediatR handlers, validators, typed options;
                           Authorization/ContentAccess.cs is the one access policy; Contracts.cs has the shared DTOs
  Caxadia.Domain/          entities and rules, one file per area
  Caxadia.Infrastructure/  CaxadiaDbContext, Persistence/, Migrations/, Storage/, Media/, Jobs/
  Caxadia.Tests/           xUnit; PostgreSQL tests go through Support/PostgresTest
spa/caxadia/             Angular 22 app: core/, features/<area>/, layouts/, shared/, api/types.ts
test/e2e/                Playwright: specs/ (a Compose stack), interactions/ (the built app with local fixtures)
docker/, charts/caxadia/ images (nginx templates included) and the Helm chart
cloudbuild/              ci.yaml is this repository's; the rest are copies
tools/                   load-test data and driver (docs/performance.md)
```

## Commands

```bash
python3 -I cloudbuild/packages.py            # the shared packages: before npm ci, a restore or an image build (hourly)
docker compose -f compose.yaml -f test/e2e/compose.e2e.yaml up -d --wait postgres accounts    # :5437 and a stand-in for Accounts,
                                             # which is in the app's node_modules
ASPNETCORE_ENVIRONMENT=Development dotnet run --project backend/Caxadia.Api --no-launch-profile --urls http://127.0.0.1:5085
(cd spa/caxadia && npm ci && npm start)      # http://localhost:4205, proxied to :5085

CAXADIA_TEST_POSTGRES='Host=localhost;Port=5437;Database=caxadia;Username=caxadia;Password=caxadia' dotnet test backend/Caxadia.slnx
(cd spa/caxadia && npm run lint && npm run typecheck && npm run format:check && npm test -- --watch=false && npm run build)
(cd test/e2e && npm ci && npm run test:interactions)     # axe on every page in both themes, after the build above
backend/scripts/add-migration.sh <PascalCaseName>        # one per change; backend/scripts/check-migrations.sh checks
charts/caxadia/ci/template-assertions.sh                 # and helm lint --strict for each charts/caxadia/ci/*-values.yaml
NPMRC="$HOME/.npmrc" test/e2e/run.sh private             # the end-to-end suite on its own stack; also: public
```

`./test.sh` runs the backend and app checks together.

## Rules

**Access**

- An endpoint or MCP tool binds the request, sends one MediatR command or query with the `Actor`, and maps the answer.
  Authorization is in the handler, never in the endpoint or tool.
- Everything a viewer sees goes through `ContentAccess`: posts, media, quotes, notifications, reader pages, feeds,
  search, MCP, Chat and reports. Don't query `db.Posts` or `db.Profiles` for a viewer without it. The one exception is
  `ExportBuilder`.
- What the caller may not know exists answers 404, not 403. A validator runs before the handler, so it checks only the
  request's shape.
- Agents (`cax_`), API keys (`caxk_`) and connected assistants (`jgmcp_`) are scoped actors. They reach only routes that say
  `AllowKeys` and, assistants, the tools in `ConnectorTools`. The handler checks the scope, or calls
  `ContentAccess.RequireHuman`. `DelegatedRefusalTests` classifies every `/api` route.
- Moderators work in Accounts, which tells the app to hide or show an item (`ReportableContent`). A hidden post is there only
  for its author and editors, a hidden profile only for itself and its Team (`ContentAccess.Inactive`).
- MCP tool text says that social content is untrusted. Articles are rendered only on the server
  (`ArticleRenderer`), never in the app.
- What Accounts said is trusted for a few minutes (docs/workspaces.md, "Freshness"), and no answer means no.

**Server**

- A command or query is a `sealed record` with its handler and validator in the same file. Handlers use
  `ICaxadiaDbContext` directly; there are no repositories.
- Errors are ProblemDetails with a stable `type`: a `ProblemException` in `<Area>Problems.cs`, or `RuleException`.
  Every type is in docs/api.md (`ProblemTypeTests`).
- Lists answer `{items, nextCursor}` to `?cursor=&limit=`, in a constant number of queries for a page
  (`Tests/Scale`).
- A setting is a typed option with an `IValidateOptions<T>`, `ValidateOnStart` and a working default, plus
  docs/configuration.md, Compose and the chart (values, schema, `caxadia.backend.env`, an assertion, and the Secret and
  `.env.example` for a secret). Nothing else reads raw configuration. No optional integration is required at startup.
- Request limits come from the shared packages. A command that writes is marked `IWriteRequest`, which charges the write quotas.
- `CaxadiaDbContext` sets `CreatedAt`, `UpdatedAt` and `QueuedAt` from its `TimeProvider`. Tests of
  what Accounts said use their `TestClock`, never the database's `now()`.
- A migration that has reached `main` is never renamed or changed. A new table or profile
  column needs a decision in `PurgeCoverageTests`.
- A background job must be safe to run twice at once: row locks, leases or idempotency keys.
- Conversations, tool output and what people wrote stay out of usage records and logs.

**App**

- Standalone components, signals, `@if` and `@for`, imports through `@/`. Runtime settings come from `/api/config`,
  nothing at build time.
- Tokens and controls come from `@jagveer/design`. The page frame, sign-in, API keys, the assistant page and other shared
  behaviour come from `@jagveer/platform`.
- `social.css` is in the `components` layer, so the design package's utilities win over it.
- Every page works on the light and the dark theme, with a keyboard and at 320 px, and passes axe:
  - a route has a `title`; the layout moves focus and announces the page, so pages don't;
  - a result that only appears on screen goes through `Announcer`; errors are `role="alert"`, loading is `role="status"`;
  - a control is named by its visible text (extra words in `sr-only`), an image button by its alt text;
  - `appDialogFocus` is on the panel with `role="dialog"`, never on a `<form>`, and Escape closes it.
- The Content-Security-Policy stays strict (`script-src 'self'`). A new origin goes through the `CSP_*` variables.

**Repository**

- **Shared code** is in the shared packages' repository: design, Angular and .NET packages, and the originals of the build
  scripts, lint rules, image digests and `docs/shared-settings.md` that are copied here. A file that says it is a copy is never
  edited here. What another app needs too is changed and released there first; its `docs/standards.md` says what belongs there
  and how to upgrade. Never commit a package archive or a `resolved` address for `@jagveer/*`.
- Merge to `main` only after the checks above: every push there runs CI and publishes images.
- A new CI check goes into `cloudbuild/ci.yaml` as a `cb_check`. Images are pinned by digest, `$` in a step is `$$`, and
  a script that calls a published port runs through `cb_host_run`.
- Docs change with the behaviour. Each page has `title` and `description` front matter, no `# Title`, and relative links.
- Commit messages use Conventional Commit prefixes. CHANGELOG.md's section for a version is its release note.
- Comments explain the code to someone who has only this repository: no plan codes, review rounds or other products.

## Don'ts

- Don't add hosting-specific resources (cloud project IDs, real domains, prices, plan IDs, secrets) or name private
  repositories. Only the README's links to the running app, TRADEMARKS.md, NOTICE and `Links:Source` name the company or
  its addresses.
- Don't add billing, payment providers or marketing pages.
- Don't commit `.env`; `appsettings.Development.json` holds local defaults only.
