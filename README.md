# sCalendarPlus

A shared calendar SaaS whose core idea is **different permissions for different events in the same calendar**, usable from any native calendar app via personalised iCal feeds.

> Status: early development (milestone M0 — scaffolding). The specification in [`docs/`](docs/README.md) is the source of truth.

## Screenshots

![Week view: events from several calendars, busy-only blocks and read-only events with a lock](docs/screenshots/calendar-week.png)

![The same week view in dark mode](docs/screenshots/calendar-week-dark.png)

![Event permissions: one event shared with Max to edit and busy-only for everyone else in the calendar](docs/screenshots/event-permissions.png)

More in the [screenshot gallery](docs/screenshots.md): the access explainer, sharing levels, role defaults, groups, mobile and German.

## Repository layout

| Path | Contents |
|---|---|
| [`backend/`](backend/) | .NET 10 solution: Core, Application, Infrastructure, Api, Worker + tests |
| [`frontend/`](frontend/) | pnpm workspace: Vue 3 app, shared `ui` and `api-client` packages |
| [`e2e/`](e2e/) | Playwright end-to-end tests (mocked and full-stack) |
| [`deploy/`](deploy/) | Dockerfiles, compose files, Caddy configuration |
| [`docs/`](docs/README.md) | Product, architecture, development and deployment documentation |

See [docs/architecture/overview.md §2](docs/architecture/overview.md#2-repository-layout-monorepo) for the full layout.

## Getting started

Prerequisites: .NET SDK 10.0.1xx (pinned in [`global.json`](global.json)), Node.js ≥ 22.12, pnpm 10 (`corepack enable`).

```sh
# Local dependencies (PostgreSQL 17 + Mailpit)
docker compose -f deploy/docker-compose.dev.yml up -d

# Backend
dotnet build backend             # restore + build (warnings are errors)
dotnet test --solution backend   # unit + integration tests (Microsoft.Testing.Platform; integration tests need Docker)
dotnet run --project backend/src/SCalendarPlus.Api   # http://localhost:5080, migrates the dev database on start
dotnet run --project backend/src/SCalendarPlus.Worker   # job queue + email; sent mail in Mailpit: http://localhost:8025

# Frontend (pnpm workspace in frontend/)
pnpm -C frontend install
pnpm -C frontend lint            # ESLint + Prettier check
pnpm -C frontend typecheck       # vue-tsc / tsc
pnpm -C frontend test            # Vitest
pnpm -C frontend build           # production build of the app
pnpm -C frontend --filter app dev   # Vite dev server on :5173, proxies /api, /health, /openapi … to :5080
pnpm -C frontend --filter app dev:mock   # same UI without a backend: MSW mocks the API

# End-to-end tests (Playwright, e2e/ is its own pnpm package)
pnpm -C e2e install && pnpm -C e2e exec playwright install chromium
pnpm -C e2e test:mocked          # app in mock mode, no backend
pnpm -C e2e test:fullstack       # against the compose stack below (http://localhost:8080)
```

Production-like stack (api, worker, web, one-shot `migrate`, bundled PostgreSQL) from this checkout:

```sh
docker compose -f deploy/docker-compose.yml --profile with-db up -d --build
curl http://localhost:8080/health/ready          # served through web (Caddy) → api
docker compose -f deploy/docker-compose.yml --profile with-db down -v
```

Published images (multi-arch, GHCR): `ghcr.io/vandooproject/scalenderplus-{api,worker,web}` tagged `X.Y.Z`, `X.Y` and `latest` for releases (release-please) and `main` / `main-<sha>` for every green push to `main` ([workflow.md §4](docs/development/workflow.md#4-releases-with-release-please)). Run one with `IMAGE_TAG=<tag> docker compose -f deploy/docker-compose.yml --profile with-db up -d --pull always`.

More in [docs/development/workflow.md §7](docs/development/workflow.md#7-local-development).

## Documentation

- [Documentation index](docs/README.md)
- [Architecture overview](docs/architecture/overview.md)
- [Development workflow](docs/development/workflow.md) — conventional commits, branches, CI, testing
- [Receiving webhooks](docs/development/webhooks.md) — messages, signature, samples
- [Deployment on Coolify](docs/deployment/coolify.md)
- [Roadmap](docs/roadmap.md)

## Contributing

Follow [docs/development/workflow.md](docs/development/workflow.md): Conventional Commit PR titles, small PRs, squash merge.

## License

Proprietary, all rights reserved. See [LICENSE](LICENSE). Nobody may use, run, copy or distribute this software without written permission. Self-hosting needs a separate license, see [docs/product/plans.md](docs/product/plans.md#self-host-stance).
