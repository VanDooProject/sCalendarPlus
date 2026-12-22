# Deployment on Coolify

Target: a self-managed [Coolify](https://coolify.io) v4 instance (Docker + Traefik), EU-hosted VPS. The same images and compose file also serve self-hosters outside Coolify.

## 1. Topology

| Coolify resource | Image | Domain | Notes |
|---|---|---|---|
| **PostgreSQL 17** | Coolify-managed database (`postgres:17-alpine`) | internal only | Backed up by `backup` (§8). |
| **sCalendarPlus stack** (Docker Compose resource) | [`deploy/coolify/docker-compose.yml`](../../deploy/coolify/docker-compose.yml) | | Services below. Builds the images on the server; [`docker-compose.images.yml`](../../deploy/coolify/docker-compose.images.yml) pulls ready-made ones instead (§11). |
| └ `migrate` | `scalenderplus-api` with `migrate` command | – | One-shot, must succeed before api/worker start. |
| └ `api` | `scalenderplus-api` | internal (proxied by `web`) | Port 8080. |
| └ `worker` | `scalenderplus-worker` | – | No public port; health on 8081 internal. |
| └ `web` | `scalenderplus-web` (Caddy + SPA) | `app.example.com` | Port 8080 (non-root). Proxies `/api`, `/ical`, `/dav`, `/.well-known`, `/health`, `/openapi` to `api:8080`. |
| └ `backup` | `scalenderplus-backup` (pg_dump, age, rclone) | internal only | Encrypted backups to S3 (§8); idle without `BACKUP_S3_BUCKET`. |
| **Landing** (separate resource) | `scalenderplus-landing` (Caddy, static; poly: `scalenderplus-poly-landing`) | `www.example.com`, apex redirect | Deployed independently (marketing changes don't redeploy the app), [`deploy/coolify/landing.yml`](../../deploy/coolify/landing.yml), §13. |

Environments: **staging** (deployed by GitHub Actions after every green push to `main`, image tag `main-<sha>`, see §11) and **production** (deployed by GitHub Actions on every release `vX.Y.Z`, see §15), each a separate Coolify environment with its own database.

Same-origin via `web` keeps cookies simple and hides the api container from Traefik. Alternative (Traefik path routing `app.example.com/api` → api directly) is possible, but Caddy in `web` makes the setup portable outside Coolify.

## 2. Images (`deploy/docker/`)

| Dockerfile | Build | Runtime |
|---|---|---|
| `api.Dockerfile` | `mcr.microsoft.com/dotnet/sdk:10.0` → locked `dotnet restore`, `dotnet publish -c Release` (framework-dependent, RID-neutral, no apphost, OpenAPI export off) | `mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled`, non-root `app` user (UID 1654), `ASPNETCORE_HTTP_PORTS=8080` |
| `worker.Dockerfile` | same SDK | `mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled` (needs Kestrel only for health endpoint), `ASPNETCORE_HTTP_PORTS=8081` |
| `web.Dockerfile` | `node:22-alpine` + pnpm (corepack, version from `frontend/package.json`) → `vite build` (app) | `caddy:2-alpine` with `deploy/caddy/web.Caddyfile`, non-root UID 10001 on port 8080 (the binary's `cap_net_bind_service` is removed so `no-new-privileges` works); build arg `EDITION=standard\|poly` selects the edition and the image name (`scalenderplus-web`/`scalenderplus-poly-web`: OCI title, `SCAL_WEB_IMAGE`; an unknown edition fails the build), entry point `web-start.sh` |
| `landing.Dockerfile` | `node:22-alpine` + pnpm → `vite-ssg build` (landing), dist check and edition leak check; build args `EDITION` and the site settings of §13 | `caddy:2-alpine` with `deploy/caddy/landing.Caddyfile` (static files, strict CSP, prerendered `404.html`), non-root UID 10001 on port 8080 (`LANDING_PORT`), `HEALTHCHECK` on `/healthz`; image `scalenderplus-landing`/`scalenderplus-poly-landing` by `EDITION` (OCI title) |

All images: multi-stage, non-root, `HEALTHCHECK` defined, OCI labels (version, revision via build args `VERSION`/`REVISION`), pushed to GHCR. Third-party notices are generated during the build: api/worker `/app/THIRD-PARTY-NOTICES.txt` ([`nuget-notices.sh`](../../deploy/docker/nuget-notices.sh); the build fails on a package license without a text in `deploy/licenses/`), web and landing `/third-party-licenses.md` (Vite `build.license`, publicly served). Build context is the repository root (`.dockerignore` keeps it small). The build stages run on `$BUILDPLATFORM` and produce architecture-neutral output, so `linux/amd64` and `linux/arm64` images build without emulation; CI (`ci.yml` job `docker`) builds `linux/amd64` only, loads the images, checks each image's OCI title against its name (and that a web image refuses a mismatched `WEB_IMAGE`), scans them with Trivy (fails on CRITICAL vulnerabilities that have a fix; HIGH/CRITICAL report in the job summary) and hands them to `e2e-fullstack`; multi-arch builds and pushes happen in the release/staging workflows. The SPA reads runtime config from `/config.json`, rendered by Caddy's `templates` directive from environment variables on each request (`deploy/caddy/config.json.tmpl`, whitelisted keys only, JSON-escaped) so one image works for staging and prod.

Chiseled images have no shell/curl, so container health checks for api/worker use a tiny built-in command: `dotnet SCalendarPlus.Api.dll healthcheck` (HTTP GET to localhost, exit 0/1). It probes `/health/ready` by default (`healthcheck live` probes `/health/live`); the target is the first `http://` entry of `ASPNETCORE_URLS` (which Kestrel prefers; wildcard hosts become `127.0.0.1`), else the port from `ASPNETCORE_HTTP_PORTS`, falling back to 8080 (api) / 8081 (worker), and `--url <base-url>` overrides all of them. Both hosts listen on those default ports when neither `ASPNETCORE_URLS` nor `ASPNETCORE_HTTP_PORTS` is set; since the aspnet base image sets `ASPNETCORE_HTTP_PORTS=8080`, `worker.Dockerfile` must set it to `8081`.

## 3. docker-compose.yml

[`deploy/docker-compose.yml`](../../deploy/docker-compose.yml) (variables in [`deploy/.env.example`](../../deploy/.env.example)):

| Service | Image / command | Notes |
|---|---|---|
| `migrate` | api image, `command: ["migrate"]` | One-shot, `restart: "no"`; waits for `postgres` healthy when the bundled database runs (`depends_on … required: false`). |
| `api` | api image | `depends_on: migrate: service_completed_successfully`; health check of the image, `dotnet SCalendarPlus.Api.dll healthcheck` (`/health/ready`). |
| `worker` | worker image | Same `depends_on`; health check of the image, `dotnet SCalendarPlus.Worker.dll healthcheck` on 8081. |
| `web` | web image | `depends_on: api: service_healthy`; healthcheck `wget http://127.0.0.1:8080/healthz`; published on `127.0.0.1:${WEB_PORT:-8080}` only (Traefik reaches the container port directly). |
| `postgres` | `postgres:17-alpine`, volume `postgres-data` | Only with `--profile with-db` (self-hosting, local, CI). Coolify uses a Coolify-managed database instead. |

Images are `${IMAGE_PREFIX:-ghcr.io/vandooproject}/scalenderplus-{api,worker,backup}:${IMAGE_TAG:-local}` and `${WEB_IMAGE:-scalenderplus-web}` for web. The web edition is a **pair** of variables, because compose can't derive one from the other: `WEB_IMAGE=scalenderplus-web` + `EDITION=standard` (the defaults) or `WEB_IMAGE=scalenderplus-poly-web` + `EDITION=poly` (`EDITION` is the build arg of local builds). The web image knows its own name (set from `EDITION` at build time, also its OCI title) and exits at startup with an error naming the pair when it isn't the `WEB_IMAGE` the compose file asks for (`EXPECTED_WEB_IMAGE`, [`web-start.sh`](../../deploy/docker/web-start.sh)), so a mismatched local build fails fast instead of serving the wrong edition. The services also have `build:` sections: `up` pulls the tag and builds from the checkout only when it cannot be pulled (e.g. the default `local`). All app containers run `read_only` with a `tmpfs` `/tmp`, `cap_drop: [ALL]` and `no-new-privileges`. Environment shared by `migrate`, `api` and `worker`: `ConnectionStrings__Default` from `DATABASE_URL` (default: the bundled `postgres`), `App__PublicBaseUrl` from `APP_URL`, JSON console logs; `api` sets `Database__AutoMigrate=false`.

```sh
# Self-hosting / local / CI: bundled PostgreSQL
docker compose -f deploy/docker-compose.yml --profile with-db up -d --build
curl http://localhost:8080/health/ready        # through web → api
docker compose -f deploy/docker-compose.yml --profile with-db down -v
```

Coolify does **not** use this file but [`deploy/coolify/docker-compose.yml`](../../deploy/coolify/docker-compose.yml): same services, healthchecks and hardening, but built on the server without image names (or, with `docker-compose.images.yml`, published images only), no bundled `postgres` (a Coolify-managed database instead), no host port (the Coolify proxy itself binds host port 8080; Traefik routes the domain to the `web` container), `migrate` marked `exclude_from_hc: true` (a Coolify-only key that plain `docker compose` rejects), email off by default (`EMAIL_ENABLED=false`, no SMTP settings needed), and required variables (`${DATABASE_URL:?}`, `${APP_URL:?}`) that Coolify shows as required in its UI. Step-by-step setup in §11.

**Token-bearing URLs**: Traefik access logs (if enabled on the Coolify server) and Caddy logs in `web` must not record `/ical/` paths or the `token` query parameter of the email links (`/verify-email`, `/reset-password`, `/invite`, `/appointment`) in clear — disable access logs (Traefik) or mask them (Caddy). `web.Caddyfile` also replaces the value of every query parameter whose name contains `token` with `[REDACTED]`, in the URI and in the `Referer` (the SPA's API calls from such a page send it). `web.Caddyfile` rewrites `request>uri` (query string included) and `Referer` to `…/ical/[REDACTED]` in both the access log and the default logger, which also receives the error logs (e.g. a 502 from `reverse_proxy` logs the full request); the match is unanchored and tolerates percent-encoding because the path matcher also proxies `//ical/…` and `/%69cal/…`. The query string of the Google/Microsoft callback (`/api/v1/auth/external/…/callback`, a one-time code) is replaced too. Caddy omits `Cookie`/`Authorization` values by default. Verified by the M4 log redaction test. Client addresses (`remote_ip`, `client_ip`, forwarding headers) are removed from both Caddy logs; if Traefik access logs are enabled, drop `ClientHost`, `ClientAddr` and the forwarding headers there too.

## 4. Environment variables

| Variable | Service | Required | Example / default |
|---|---|---|---|
| `ConnectionStrings__Default` | api, worker, migrate | ✓ | `Host=pg;Database=scal;Username=scal;Password=…;Maximum Pool Size=50` |
| `App__PublicBaseUrl` | api, worker | ✓ | `https://app.example.com` (feed links, emails) |
| `App__LandingUrl` | api | | `https://www.example.com` |
| `ReverseProxy__KnownNetworks` | api | | comma-separated CIDRs whose `X-Forwarded-For`/`-Proto` are trusted; compose default (`TRUSTED_PROXY_NETWORKS`): `10.0.0.0/8,172.16.0.0/12,192.168.0.0/16,fc00::/7` (web and Traefik on the private Docker networks; the api has no public port). Loopback is always trusted; invalid entries fail startup |
| `ReverseProxy__KnownProxies` | api | | comma-separated IPs of individual trusted proxies (optional) |
| `DataProtection__Certificate`, `DataProtection__PreviousCertificates` | migrate, api, worker | recommended | Base64 PFX without a password; encrypts the key ring in `data_protection_keys` (compose: `DATA_PROTECTION_CERTIFICATE`, `DATA_PROTECTION_PREVIOUS_CERTIFICATES`), see "Key ring certificate" below. Unset: the keys are stored in clear text and whoever reads the database has them |
| `Auth__External__Google__ClientId`, `__ClientSecret`, `Auth__External__Microsoft__ClientId`, `__ClientSecret` | api | | unset: no login with Google/Microsoft. One value without the other fails startup. Setup: §14 |
| `RateLimiting__Auth__PermitLimit`, `RateLimiting__Auth__Window` | api | | `10`, `00:01:00` — per client IP: login, 2FA, email confirmation, password reset |
| `SignUp__ConsentVersion` | api | poly | empty = no consent asked. Version of the explicit consent text new accounts must agree to: the `version` in `frontend/app/src/editions/poly/consent.ts` of the deployed web image; compose: `SIGNUP_CONSENT_VERSION` |
| `RateLimiting__SignUp__PermitLimit`, `RateLimiting__SignUp__Window` | api | | `5`, `01:00:00` — per client IP: sign-ups |
| `RateLimiting__InviteCreate__*`, `RateLimiting__InviteAccept__*` | api | | `50`, `01:00:00` and `10`, `00:01:00` — per signed-in user: invites created, invite acceptances |
| `RateLimiting__InvitePreview__PermitLimit`, `RateLimiting__InvitePreview__Window` | api | | `30`, `00:01:00` — per client IP: invite previews (invite page before sign-in) |
| `RateLimiting__BookingRead__*`, `RateLimiting__BookingCreate__*` | api | | `120`, `00:01:00` and `20`, `00:10:00` — per client IP: reading public booking pages, booking |
| `RateLimiting__BookingUpload__*` | api | | `30`, `00:10:00` — per client IP: files uploaded in booking forms |
| `Booking__GuestDataDays`, `Booking__IpDays`, `Booking__MaxPerIpPerDay` | api, worker | | `90`, `90`, `20` — booking guests: days after the appointment until their data is deleted (default of new pages, 1–1095), days their IP address is kept (`0` = never stored), bookings per IP address and day. Compose: `BOOKING_GUEST_DATA_DAYS`, `BOOKING_IP_DAYS`, `BOOKING_MAX_PER_IP_PER_DAY` |
| `Storage__S3__Endpoint`, `__Bucket`, `__AccessKey`, `__SecretKey`, `__Region`, `__Prefix` | api, worker | | empty = no file storage and no file fields in booking forms. S3-compatible bucket, see §5; region `us-east-1`, prefix `scalenderplus/`. Compose: `S3_ENDPOINT`, `S3_BUCKET`, `S3_ACCESS_KEY`, `S3_SECRET_KEY`, `S3_REGION` |
| `Booking__Files__MaxMegabytes`, `__MaxCount`, `__Days` | api, worker | | `5` (≤ 25), `3`, `14` — files in booking forms: size, number per field, days after the appointment until they are deleted. Compose: `BOOKING_FILES_MAX_MEGABYTES`, `BOOKING_FILES_MAX_COUNT`, `BOOKING_FILES_DAYS` |
| `RateLimiting__AbuseReport__PermitLimit`, `RateLimiting__AbuseReport__Window` | api | | `10`, `01:00:00` — per client IP: reports about share links |
| `Features__sign_up`, `Features__share_links`, `Features__ics_import` | api | | unset: admins switch these features in the console; `true` or `false` fixes them |
| `Abuse__NotifyEmail` (compose: `ABUSE_NOTIFY_EMAIL`) | api | | unset — gets an email when a share link or booking page is reported, one per link or page until its reports are resolved (needs email on the instance) |
| `RateLimiting__Session__PermitLimit`, `RateLimiting__Session__Window` | api | | `600`, `00:01:00` — per signed-in user (web app sessions; abuse limit only) |
| `RateLimiting__Feed__TokenLimit`, `__TokensPerPeriod`, `__ReplenishmentPeriod` | api | | `10`, `1`, `00:01:00` — per iCal feed token (token bucket: 60/h, bursts of 10) |
| `RateLimiting__CalDav__PermitLimit`, `RateLimiting__CalDav__Window` | api | | `1200`, `00:01:00` — per client IP over all CalDAV requests |
| `RateLimiting__EmbedRead__PermitLimit`, `RateLimiting__EmbedRead__Window` | api | | `120`, `00:01:00` — per client IP: reading embedded calendars |
| `RateLimiting__FeedPerClient__PermitLimit`, `RateLimiting__FeedPerClient__Window` | api | | `600`, `01:00:00` — per client IP over all iCal feed requests (unknown tokens too) |
| `Feeds__CacheSizeMegabytes`, `Feeds__CacheDuration`, `Feeds__MaxEvents`, `Feeds__MaxTokensPerUser`, `Feeds__MaxShareLinksPerCalendar` | api | | `64`, `00:10:00`, `5000`, `50`, `20` — in-process cache of rendered feeds (per replica), VEVENT cap per feed, active feed links per user and share links per calendar ([ical-caldav.md §1](../architecture/ical-caldav.md#1-ical-subscription-feeds-mvp)) |
| `RateLimiting__ExternalFetch__PermitLimit`, `RateLimiting__ExternalFetch__Window` | api | | `30`, `01:00:00` — per signed-in user: requests that load external calendars |
| `Outbound__AllowPrivateNetworks` | api, worker | | `false` — `true` lets calendar subscriptions, connected CalDAV accounts and webhooks reach your own network and any port, webhooks also without https. Only when you trust every user with that |
| `Subscriptions__TickInterval` | worker | | `00:01:00` — how often due calendar subscriptions are looked up |
| `Webhooks__TickInterval` | worker | | `00:00:15` — how often webhooks with waiting messages are looked up |
| `CalDavClient__Interval`, `CalDavClient__TickInterval` | worker | | `00:10:00`, `00:00:20` — how often connected CalDAV calendars are checked for remote changes, and how often the worker looks for due ones and for local changes to send |
| `RateLimiting__TokenPlans__Free`, `__Pro`, `__Team`, `__SelfHost` | api | | `60`, `600`, `1200`, `1200` requests/min per API token |
| `SignUp__BlockDisposableEmailDomains`, `SignUp__BlockedEmailDomains` | api | | `true` (bundled list of disposable-email providers), extra comma-separated domains (subdomains included) |
| `Smtp__Host`, `Smtp__From` | worker | ✓ | `smtp.example.com`, `noreply@example.com`. The api only queues emails (`email.send` jobs) and needs no SMTP settings |
| `Smtp__Port`, `Smtp__Security`, `Smtp__User`, `Smtp__Password`, `Smtp__FromName`, `Smtp__Timeout` | worker | | `587`, `Auto` (implicit TLS on 465, STARTTLS when offered; also `StartTls`, `SslOnConnect`, `None`), auth only when `User` is set, sender name = `Brand__ProductName` when unset, `00:00:30` |
| `Telegram__BotToken` | api, worker | | token from @BotFather (secret); empty = no Telegram. Independent of email. See [Telegram bot](#telegram-bot) |
| `WebPush__VapidPublicKey`, `WebPush__VapidPrivateKey` | api, worker | | VAPID key pair (the private one is secret); empty = no web push. See [Web push](#web-push) |
| `Jobs__Concurrency`, `Jobs__PollInterval`, `Jobs__LeaseDuration`, `Jobs__LeaseRenewalInterval`, `Jobs__BaseRetryDelay`, `Jobs__MaxRetryDelay` | worker | | `4`, `00:00:01`, `00:05:00`, `00:00:30`, `00:00:30`, `01:00:00` (job queue tuning; defaults suit production) |
| `Billing__Provider` | api, worker | | `stripe` (SaaS: plans follow Stripe subscriptions) / `none` (self-host, default: plan `selfhost`, no billing endpoints or pages); compose: `BILLING_PROVIDER` |
| `Billing__Stripe__SecretKey`, `__WebhookSecret`, `__Prices__ProMonthly`, `__Prices__ProYearly` | api, worker | together | Stripe account ([§16](#16-stripe)). All empty: plans and limits apply, but nobody can subscribe; only some of them fails start; compose: `STRIPE_SECRET_KEY`, `STRIPE_WEBHOOK_SECRET`, `STRIPE_PRICE_PRO_MONTHLY`, `STRIPE_PRICE_PRO_YEARLY` |
| `Billing__Stripe__Prices__TeamMonthly`, `__TeamYearly` | api, worker | together | Per-seat prices of Team; empty: organizations are not offered; compose: `STRIPE_PRICE_TEAM_MONTHLY`, `STRIPE_PRICE_TEAM_YEARLY` |
| `Billing__Stripe__Prices__BrandingMonthly`, `__BrandingTeamMonthly` | api, worker | | Monthly prices of the add-on "Own branding" on top of Pro and of Team ([plans.md](../product/plans.md#own-branding)); empty: not for sale there; compose: `STRIPE_PRICE_BRANDING_MONTHLY`, `STRIPE_PRICE_BRANDING_TEAM_MONTHLY` |
| `Billing__Stripe__AutomaticTax` | api, worker | | `true` — Stripe Tax computes VAT at checkout; compose: `STRIPE_AUTOMATIC_TAX` |
| `Retention__AuditUserAgentDays`, `Retention__AuditContentDays`, `Retention__DeletedEventDays`, `Retention__InviteDays`, `Retention__FailedJobDays`, `Retention__ErasureDays` | worker | | `90`, `90`, `90`, `30`, `14`, `210` — days until the daily cleanup removes the data (data-model.md §11); `0` = keep. Compose: `RETENTION_AUDIT_USER_AGENT_DAYS`, … |
| `Llm__Provider` | worker | | `Anthropic` / `OpenAiCompatible` / `None` (default: only pages with embedded schema.org events can be imported) |
| `Llm__ApiKey`, `Llm__Model`, `Llm__BaseUrl` | worker | if provider | `Anthropic`: key required, model default `claude-sonnet-5-6`; `OpenAiCompatible`: base URL (`http://ollama:11434/v1`) and model required, key optional |
| `Llm__MaxInputCharacters`, `Llm__MaxOutputTokens`, `Llm__TimeoutSeconds` | worker | | `120000`, `16000`, `300` |
| `Import__Enabled`, `Import__BlockedDomains`, `Import__UserAgent` | worker, api | | `true` (`false` stops all runs), empty (comma-separated, subdomains included), `sCalendarPlusBot/1.0` |
| `Plans__{Free,Pro,Team,SelfHost}__Import__{Sources,MinIntervalHours,LlmRunsPerMonth,EventsPerRun,AutoPublish}` | api, worker | | limit overrides of imports; defaults as in plans.md, `SelfHost` unlimited. Set `Plans__SelfHost__Import__LlmRunsPerMonth` to cap what the operator pays |
| `Plans__{Free,Pro,Team,SelfHost}__{OwnedCalendars,OwnedGroups,MembersPerGroup,EventsWithOverrides,OverridesPerEvent,Editors,HistoryDays,ApiTokens,EmbeddedCalendars}`, `Plans__{…}__ReadOnlyApiTokens` | api, worker | | limit overrides (empty = unlimited, negative fails start); defaults are the numbers of plans.md, `SelfHost` unlimited |
| `Plans__Branding__{Pro,Team}__{Brands,PagesPerBrand}` | api, worker | | What "Own branding" includes (empty = unlimited): `1` and `3` for Pro, `5` and `3` for Team |
| `Plans__TrialDays` | api, worker | | `90` — reverse trial: Pro limits for this many days from account creation; `0` disables; only with `Billing__Provider=stripe` ([plans.md](../product/plans.md)) |
| `Brand__ProductName` | api, worker | | `sCalendarPlus` — product name in email subjects/bodies, the email sender name (unless `Smtp__FromName`), the 2FA issuer and other server-rendered text ([editions.md §3.2](../product/editions.md#32-backend)); compose: `BRAND_PRODUCT_NAME` |
| `Brand__SupportEmail` | api, worker | | support address shown in emails (optional); compose: `BRAND_SUPPORT_EMAIL` |
| `Brand__DiscreetMessages` | api, worker | | `false`; `true` = emails and notifications name no event, group or person (recommended for poly); compose: `BRAND_DISCREET_MESSAGES` |
| `Database__AutoMigrate` | api | | `false`; `true` only in Development (see §7) |
| `Otel__Endpoint` | all backend | | OTLP endpoint (optional), e.g. `http://otel-collector:4317`; nothing is exported when unset |
| `Otel__Protocol` | all backend | | `Grpc` (default) or `HttpProtobuf` |
| `Logging__LogLevel__Default` | all backend | | `Information` |
| `Logging__Console__FormatterName` | all backend | | `json` (default outside Development: one JSON object per line, UTC timestamps) / `simple` |
| `Testing__SeedEndpoint` | api | | must be unset/false in prod |
| `API_UPSTREAM` | web | ✓ | `api:8080` (image default) |
| `WEB_PORT` | web | | listen port, `8080` (image default) |
| `PUBLIC_*` (e.g. `PUBLIC_ENVIRONMENT`, later `PUBLIC_SENTRY_DSN`) | web | | rendered into `/config.json`; each key must be added to `deploy/caddy/config.json.tmpl` (whitelist). `PUBLIC_ENVIRONMENT` → `environment` (default `production`) |
| `PUBLIC_BRAND_NAME`, `PUBLIC_BRAND_LOGO_URL`, `PUBLIC_BRAND_HUE`, `PUBLIC_BRAND_SUPPORT_EMAIL`, `PUBLIC_BRAND_IMPRINT_URL`, `PUBLIC_BRAND_PRIVACY_URL`, `PUBLIC_BRAND_TERMS_URL` | web | | runtime white-label branding → `/config.json` `brand.{name, logoUrl, hue, supportEmail, imprintUrl, privacyUrl, termsUrl}`; all optional, unset = edition default (standard name `sCalendarPlus`, hue `268` = OKLCH hue 0–360) ([editions.md §3.1](../product/editions.md#31-web-configjson)) |

Compose-level variables (`deploy/docker-compose.yml`, see `deploy/.env.example`): `APP_URL` (→ `App__PublicBaseUrl`), `DATABASE_URL` (→ `ConnectionStrings__Default`), `POSTGRES_PASSWORD` (bundled database), `IMAGE_TAG` and `IMAGE_PREFIX` (image tags), `WEB_IMAGE` (default `scalenderplus-web`, poly: `scalenderplus-poly-web`) and `EDITION` (build arg of local web builds, default `standard`; set both as a pair, see §3), `BRAND_PRODUCT_NAME`/`BRAND_SUPPORT_EMAIL` (→ `Brand__*`), the `PUBLIC_BRAND_*` variables (→ web), `APP_ENVIRONMENT` (→ `PUBLIC_ENVIRONMENT`), `WEB_PORT` (host port), `TRUSTED_PROXY_NETWORKS` (→ `ReverseProxy__KnownNetworks`), `RATE_LIMIT_AUTH_PER_MINUTE`/`RATE_LIMIT_SIGN_UP_PER_HOUR` (→ `RateLimiting__Auth__PermitLimit`/`RateLimiting__SignUp__PermitLimit`, defaults 10 and 5; raised only by the fullstack e2e job), `EMAIL_ENABLED` (→ `Email__Enabled` and `PUBLIC_EMAIL_ENABLED`; default `false`: no email, accounts need no confirmation, invites are links only), `SMTP_HOST`/`SMTP_PORT`/`SMTP_SECURITY`/`SMTP_USER`/`SMTP_PASSWORD`/`SMTP_FROM` (→ `Smtp__*`; when `EMAIL_ENABLED=true`; default: the bundled Mailpit of `--profile with-mailpit`, UI on `127.0.0.1:${MAILPIT_PORT:-8025}`). `deploy/coolify/docker-compose.images.yml` uses `IMAGE_TAG` (default `main`) and `IMAGE_PREFIX`; both Coolify files use `deploy/coolify/docker-compose.yml` uses `EDITION` (build arg, default `standard`); both Coolify files use `WEB_IMAGE` (as a pair with `EDITION`, see §15), `BRAND_PRODUCT_NAME`, `BRAND_SUPPORT_EMAIL`, the `PUBLIC_BRAND_*` variables, `DATABASE_URL` and `APP_URL` (required), `APP_ENVIRONMENT` (default `staging`), `EMAIL_ENABLED` (default `false` → `Email__Enabled`/`PUBLIC_EMAIL_ENABLED`), the `SMTP_*` (only with `EMAIL_ENABLED=true`), and `TRUSTED_PROXY_NETWORKS` (optional, same default). All compose files pass `TELEGRAM_BOT_TOKEN` (optional → `Telegram__BotToken` of api and worker) and `WEB_PUSH_PUBLIC_KEY`/`WEB_PUSH_PRIVATE_KEY` (optional → `WebPush__*` of api and worker). Both files also pass `GOOGLE_CLIENT_ID`/`GOOGLE_CLIENT_SECRET` and `MICROSOFT_CLIENT_ID`/`MICROSOFT_CLIENT_SECRET` (→ `Auth__External__*`, optional). `LLM_PROVIDER`/`LLM_API_KEY`/`LLM_MODEL`/`LLM_BASE_URL` (→ `Llm__*`, worker) and `IMPORT_ENABLED`/`IMPORT_BLOCKED_DOMAINS` (→ `Import__*`, api and worker), in all compose files.

All backend options are bound to typed options classes with `ValidateDataAnnotations().ValidateOnStart()` — a misconfigured container fails fast and Coolify keeps the old version running.

### Key ring certificate

The key ring (`data_protection_keys`, shared by api and worker) signs login cookies and email links and encrypts the passwords of linked CalDAV accounts. A certificate encrypts it, so that a copy of the database alone doesn't contain usable keys.

```bash
openssl req -x509 -newkey rsa:3072 -nodes -days 36500 -subj "/CN=scalenderplus-key-ring" -keyout key.pem -out cert.pem
openssl pkcs12 -export -inkey key.pem -in cert.pem -passout pass: | base64 -w0   # the value of the variable
rm key.pem cert.pem
```

- **Turn on:** store a copy of the value outside the server (password manager), set `DATA_PROTECTION_CERTIFICATE` as a secret and deploy. `migrate` encrypts the keys that are already stored; nobody is signed out. Older backups still contain them in clear text.
- **Change:** move the old value to `DATA_PROTECTION_PREVIOUS_CERTIFICATES` (comma-separated), set the new one and deploy. After that deployment the old one can be removed.
- **Missing or wrong certificate:** `migrate` fails and the old containers keep running. A restore therefore needs the certificate that was in use when the backup was made.
- **Rollback:** versions before this setting can't read encrypted keys. They would create new ones and sign everyone out, and linked CalDAV accounts would have to be connected again.
- **Limit:** the certificate is on the server as well. It protects copies of the database, not a server that has been taken over.

### Telegram bot

1. In Telegram, send `/newbot` to [@BotFather](https://t.me/BotFather), choose a name and a username, and copy the token (`123456789:AA…`).
2. Set `TELEGRAM_BOT_TOKEN` and redeploy. On start the worker registers the webhook `<APP_URL>/api/v1/telegram/webhook` (log line `Telegram webhook registered`); `APP_URL` must be public `https://`. The api and the worker need outbound access to `api.telegram.org`.
3. Users link a chat under *Settings → Notifications*.

**Use a separate bot for every instance** (staging, production): a bot has a single webhook, so the instance started last would take it over and linking would stop working on the other one. To change the bot, change the token and redeploy; chats have to be linked again, because a bot can only write to chats that started it.

### Web push

Notifications of browsers and installed apps, also while the app is closed.

1. Create a key pair once per instance: `npx web-push generate-vapid-keys`.
2. Set `WEB_PUSH_PUBLIC_KEY` and `WEB_PUSH_PRIVATE_KEY` and redeploy. The api and the worker refuse to start when the keys do not match.
3. Users turn it on per device in Settings → Notifications. It needs HTTPS; on iPhone and iPad the app must be on the home screen.

Keep the pair: with a new one, everyone has to turn notifications on again. The worker sends to the push services of the browser vendors (Google, Mozilla, Apple, Microsoft) and needs outbound HTTPS to them. The content is encrypted for the browser; the vendors see when a device gets a message, not what it says.

## 5. Volumes

- **None for app containers** (stateless). Data protection keys live in Postgres; files uploaded in booking forms (later: attachments) go to S3-compatible storage (`Storage__S3__*`), not local volumes.
- File storage at Hetzner: Console → *Object Storage* → create a **private** bucket (not the one for the backups), then *Security → S3 credentials* → generate keys. Set `S3_ENDPOINT=https://fsn1.your-objectstorage.com` (the bucket's location), `S3_REGION=fsn1`, `S3_BUCKET`, `S3_ACCESS_KEY` and `S3_SECRET_KEY`. Other S3-compatible services work the same way. No versioning or object lock on the bucket, or deleted files stay. Backblaze B2 keeps old versions by default: set the bucket's lifecycle to *Keep only the last version*, and choose the region *EU Central* when creating the account (it can't be changed later). The browser never talks to the bucket, so it needs no CORS rules.
- Files are encrypted with keys from the database and are in no database backup. After a restore, files deleted since then are shown as no longer available.
- Postgres data volume managed by Coolify.
- Caddy: no volume needed (TLS terminated by Traefik).

## 6. Health checks

| Endpoint | Meaning | Used by |
|---|---|---|
| `GET /health/live` | Process up (no dependencies). | Container healthcheck / restart policy. |
| `GET /health/ready` | DB reachable, migrations at expected version, required config valid. | Coolify/Traefik routing, deploy gating, uptime monitor. |
| Worker `:8081/health/ready` | DB reachable + job loop heartbeat < 2 min old. | Container healthcheck. |
| `web` `:8080/healthz` | Caddy static 200. | Container healthcheck. |
| `landing` `:8080/healthz` | Caddy static 200. | Container healthcheck. |

Health responses contain no secrets: only the overall status and each check's name and status (`{"status":"Unhealthy","checks":{"database":"Unhealthy"}}`), never descriptions or exceptions. HTTP 200 when healthy, 503 otherwise. Health requests are excluded from tracing.

## 7. Migrations

- **Separate one-shot `migrate` service** using the api image (`migrate` command → `context.Database.MigrateAsync()` under a Postgres advisory lock), run before api/worker start in every deploy. Rationale: never race migrations between multiple api replicas; failed migration = failed deploy, old containers keep serving.
- Migrations must be **expand/contract**: a release only adds (columns nullable/with defaults, new tables); removals happen one release later. This keeps the previous version working during rolling restarts and allows image rollback.
- Production also produces an idempotent SQL script artefact (`dotnet ef migrations script --idempotent`) attached to each GitHub Release for audit/manual application.
- In Development the api auto-migrates on startup for convenience; in Production `Database__AutoMigrate=false`.

## 8. Backups and restore

- The service `backup` dumps the database every 6 hours, **encrypts the dump with [age](https://github.com/FiloSottile/age) before upload** and stores it in S3-compatible storage at a different provider or region. The server only has the public key: neither the server nor the bucket's provider can read a backup. Without a key it refuses to upload.
- Why not Coolify's scheduled backups: they upload plain dumps ([docs](https://coolify.io/docs/databases/backups)), and not every provider encrypts by default ([Hetzner doesn't](https://docs.hetzner.com/storage/object-storage/faq/general/)).
- Kept: every backup 7 days, one per week 28 days, one per month `BACKUP_KEEP_DAYS` (default **180**). Old ones are only deleted after a successful backup.
- The container turns unhealthy when the last good backup is more than two intervals old, and Coolify shows the resource as degraded.
- **Losing the private key means losing all backups.** Keep it in two places that are not the server. `BACKUP_AGE_RECIPIENTS` takes several public keys, separated by spaces; each private key alone can restore.
- Additionally WAL archiving / PITR (e.g. via `pgBackRest` sidecar) once paying customers exist (target RPO 15 min, RTO 2 h).
- Restore and drill: [runbook.md §3–4](runbook.md#3-restore) with [`deploy/backup/restore.sh`](../../deploy/backup/restore.sh) (restore next to the live database, check, swap) and [`deploy/backup/drill.sh`](../../deploy/backup/drill.sh) (throwaway restore + migrate + api start). **Drill before the public beta**, then quarterly. CI runs both scripts against the compose stack.
- GDPR: data deleted for good stays in the backups until they expire, at most `BACKUP_KEEP_DAYS` plus the time the bucket keeps old versions (§15 step 2). The privacy policy must state that period. A restore carries the list of final deletions (table `erasures`) over, and `migrate` removes the deleted data again (data-model.md §11); `RETENTION_ERASURE_DAYS` (default 210) must stay longer than the oldest backup.

## 9. Operations

- Logs: JSON to stdout (Coolify log viewer); optional OTLP to Grafana/Loki/Tempo or similar.
- Uptime monitoring: external monitor on `/health/ready`; [`uptime.yml`](../../.github/workflows/uptime.yml) checks it every 15 minutes as a fallback (§15 step 6). Incidents, restore and key rotation: [runbook.md](runbook.md).
- Scaling: increase api replicas in compose (`deploy.replicas`) — stateless; worker replicas safe via `SKIP LOCKED`; scheduled cron jobs use per-job `dedupe_key` to avoid double enqueue.
- Rollback: redeploy previous image tag in Coolify (safe due to expand/contract migrations). Note: Coolify compose deploys recreate containers, so expect a few seconds of downtime per deploy unless blue/green is configured; expand/contract still matters for rollback.
- Secrets rotation: Stripe/LLM/SMTP keys via Coolify UI + redeploy; feed tokens and API tokens by users.

## 10. Self-hosting outside Coolify

Self-hosting by others needs a paid license, which is planned but not offered yet (see [plans.md](../product/plans.md#self-host-stance)).

`deploy/docker-compose.yml` + a bundled `postgres` service profile (`--profile with-db`) and `deploy/.env.example` (copy to `deploy/.env`) let anyone run `docker compose -f deploy/docker-compose.yml --profile with-db up -d` behind any reverse proxy (forward to `127.0.0.1:8080`). Billing defaults to `none`, LLM to `none`.

## 11. Staging on Coolify (step by step)

Written against Coolify **v4.3.23** (single server with Traefik v3.6 and Docker Compose v5; resources from GitHub through a Coolify GitHub App).

Coolify can get the images in two ways. The *Docker Compose Location* of the resource decides (an environment variable cannot: Coolify builds every service that has a `build:` section):

| Docker Compose Location | Images | Use it for |
|---|---|---|
| `/deploy/coolify/docker-compose.yml` | **Built on the server** from the checked-out commit. Needs no GHCR access and no GitHub Actions. | Staging, trying it out |
| `/deploy/coolify/docker-compose.images.yml` | **Ready-made** from GHCR (`IMAGE_PREFIX`, `IMAGE_TAG`), tested by CI before the deployment. | Production, small servers |

**Switching:** change *Docker Compose Location*, save, *Reload compose*, check that the domain of `web` is still set, and *Deploy*. Database and variables stay. Steps 1 and 9–11 are only needed for ready-made images; turn *Auto Deploy* off for them.

**What building needs:** about 2.5 GB of free RAM while it builds (measured: 1.3 GB for api and worker together, 0.9 GB for web), so 4 GB in total is tight next to Coolify, the database and the app; add swap or use ready-made images. About 4 GB of disk for base images and build cache. Time: 1–2 minutes on 4 cores, several minutes on 1–2 cores, every deployment that changes code. The app keeps running meanwhile but shares the CPU.

Pipeline with ready-made images: a push to `main` → `ci` green → [`images.yml`](../../.github/workflows/images.yml) publishes `ghcr.io/vandooproject/scalenderplus-{api,worker,web,poly-web,landing,poly-landing,backup}:main-<sha>` and `:main` (multi-arch) → job `deploy-staging` runs [`.github/scripts/coolify-deploy.sh`](../../.github/scripts/coolify-deploy.sh): pin `IMAGE_TAG=main-<sha>` on the Coolify resource (API, needs a token with `write`), trigger the deploy webhook (`POST /api/v1/deploy?uuid=…`), follow the Coolify deployment until `finished` (needs `read`), then poll `https://<STAGING_URL>/health/ready` until it returns 200. Missing secrets/variables skip the corresponding part with a notice instead of failing.

1. **Images reachable.** After the first `images.yml` run, check that the GHCR packages `scalenderplus-api`, `scalenderplus-worker`, `scalenderplus-web`, `scalenderplus-poly-web`, `scalenderplus-landing`, `scalenderplus-poly-landing` and `scalenderplus-backup` are private (GitHub → Packages → package settings; the software is proprietary, see [`LICENSE`](../../LICENSE)) and run `docker login ghcr.io` on the Coolify server with a token that has `read:packages`.
2. **Project and environment.** Coolify → *Projects* → *+ Add* `scalenderplus`; it gets the environment `production`; add an environment `staging` (production: §15).
3. **Database.** In `staging`: *+ New* → *Databases* → **PostgreSQL** (image `postgres:17-alpine`, same major as CI and the bundled database). Set user `scal`, database `scal` and a generated password; leave *Make it publicly available* off; *Start*. Copy the *Postgres URL (internal)* (`postgres://scal:<password>@<database-uuid>:5432/scal`) for step 6. An Npgsql connection string works too: `Host=<database-uuid>;Port=5432;Database=scal;Username=scal;Password='<password>';Maximum Pool Size=50` (quote the password if it contains `;`).
4. **Backups.** Coolify → *S3 Storages* → add an S3-compatible bucket at a different provider/region (see §8), *Validate connection*. Database → *Backups* → *+ Add* scheduled backup: frequency daily, e.g. `0 3 * * *`, enable *Save to S3*, set retention to 7 days. This is only for staging, which must not hold real data: these backups are not encrypted (§8). Production: §15 step 3.
5. **Application.** In `staging`: *+ New* → *Private Repository (with GitHub App)* (the existing Coolify GitHub App with access to `VanDooProject/sCalendarPlus`; *Public Repository* also works for the public repo) → repository `VanDooProject/sCalendarPlus`, branch `main`, **Build Pack: Docker Compose**, *Base Directory* `/`, *Docker Compose Location* `/deploy/coolify/docker-compose.yml` (build on the server) or `/deploy/coolify/docker-compose.images.yml` (ready-made images) → *Continue*. *Base Directory* must stay `/`: the build paths are relative to it. Then in the resource:
    - *Configuration → Advanced*: **Auto Deploy**: *on* when building on the server (deploys each push to `main` without waiting for `ci`), *off* with ready-made images (GitHub Actions triggers the deployment once the images exist; a Coolify deploy on push would run before they are published). *Build arguments* can keep its default (*Inject build args automatically*): the Dockerfiles are written so that Coolify adds nothing to them, which keeps secrets out of the image history.
    - *Configuration → Advanced → Predefined network*: **required**, change *Isolated network only* (the default) to **Connect to predefined network** (older Coolify versions: *Connect To Predefined Network*). The database is only reachable on the `coolify` network. Without this, the first deployment stops at `migrate` with `Database migration failed: the database is not reachable`. Application and database must also use the same destination.
    - *Domains for web*: `https://staging.example.com:8080` (the `:8080` is the container port Traefik routes to, not a public port). Leave the other services without a domain. Point the DNS record (or Cloudflare tunnel route) for the host at the server; Traefik obtains the Let's Encrypt certificate.
6. **Environment variables** (*Environment Variables*; mark `DATABASE_URL` as locked/secret). Only `DATABASE_URL` and `APP_URL` are required. Coolify lists every variable of the compose file and creates missing rows again; leave the others blank to use their defaults:

    | Variable | Staging value |
    |---|---|
    | `IMAGE_TAG` | only `docker-compose.images.yml`: `main` (overwritten with `main-<sha>` by `deploy-staging` when the token has `write`) |
    | `IMAGE_PREFIX` | only `docker-compose.images.yml`: `ghcr.io/vandooproject` |
    | `DATABASE_URL` | URL or connection string from step 3; keep *Build time* on *Available during build*, because compose checks required variables during the build too |
    | `APP_URL` | `https://staging.example.com` |
    | `APP_ENVIRONMENT` | `staging` (the SPA shows a non-production badge) |
    | `EMAIL_ENABLED` | `false` (default): no mail is sent, no SMTP settings needed, accounts count as verified, invites by link only. `true`: real delivery, then set `SMTP_HOST`, `SMTP_FROM` (required) and `SMTP_PORT` (default `587`), `SMTP_SECURITY` (default `Auto`), `SMTP_USER`, `SMTP_PASSWORD` (secret) as needed. |
    | `TELEGRAM_BOT_TOKEN` | optional (secret): bot token, see [Telegram bot](#telegram-bot) |
    | `WEB_PUSH_PUBLIC_KEY`, `WEB_PUSH_PRIVATE_KEY` | optional (the private one is secret): VAPID keys, see [Web push](#web-push) |

    `API_UPSTREAM` is fixed in both Coolify files and needs no variable; delete it if Coolify still lists it from an earlier deployment. `web` reaches the api as `scal-api` on the stack's private `upstream` network. The bare name `api` is not safe: with *Connect to predefined network* every container also joins the shared `coolify` network, where `api` can resolve to another stack's `api` (e.g. production on the same server). Container names don't work either: Coolify names them `<service>-<resource-uuid>-<timestamp>`. If `web` answers `/api/…` with 502 while `api` is healthy, `web` can't reach that name.
7. **`migrate` and health status.** `migrate` runs once per deployment (`restart: 'no'`) before `api` and `worker` (`depends_on: service_completed_successfully`); a failed migration fails the deployment and the old containers keep running. The deployment log then only says `service "migrate" didn't complete successfully`; the cause is in the container's own output: `docker logs <migrate container name from the deployment log>` on the server. It is marked `exclude_from_hc: true` (Coolify also ignores `restart: 'no'` services for the resource status), so its `exited (0)` state doesn't turn the resource *degraded*. The other services report through their image healthchecks.
8. **First deployment.** *Deploy* in Coolify, watch the deployment log (build or pull, `migrate` exits 0, `api`/`worker`/`web` healthy), then `curl https://staging.example.com/health/ready` → 200 `{"status":"Healthy",…}`.
9. **Deploy webhook and API token** (steps 9–11 only with ready-made images; when building on the server leave the GitHub secrets unset, so that `deploy-staging` is skipped). Resource → *Webhooks* → copy the **Deploy Webhook** (`https://<coolify>/api/v1/deploy?uuid=<resource-uuid>&force=false`). Coolify → *Settings → Advanced*: enable **API Access** (and restrict *Allowed IPs* only if GitHub-hosted runners can still reach it). *Keys & Tokens → API tokens* → create a token for the root team with **`deploy`** and **`read`** (follow the deployment) and **`write`** (pin `IMAGE_TAG`; without it staging runs the moving `main` tag, which Coolify pulls on every deployment). The Coolify URL must be reachable from GitHub-hosted runners (not only through an internal network or an access proxy).
10. **GitHub configuration** (repository *Settings → Secrets and variables → Actions*, or the `staging` environment that `deploy-staging` uses): secrets `COOLIFY_WEBHOOK_URL` (step 9) and `COOLIFY_TOKEN`; variable `STAGING_URL` = `staging.example.com` (host name; a scheme or path is stripped). Optionally add protection rules to the `staging` environment.
11. **Verify the pipeline.** Merge something to `main`: `ci` → `images` (`publish main images`, `deploy staging`). The job summary shows the pushed tags, the Coolify deployment status and the health check result. Re-run with *Actions → images → Run workflow* on `main`.

**First admin**: sign up in the app, turn on two-factor authentication, then run `admin grant <email>` on the server, see [abuse-takedown.md §1](abuse-takedown.md#1-make-somebody-an-admin).

Rollback when building on the server: set the commit SHA under *Git Source* to an earlier commit and redeploy (then back to `HEAD`). With ready-made images: set `IMAGE_TAG` to an earlier `main-<sha>` in Coolify and *Redeploy* (safe because migrations are expand/contract, §7); the next push to `main` pins the new tag again. Manual deployment without GitHub: `COOLIFY_WEBHOOK_URL=… COOLIFY_TOKEN=… IMAGE_TAG=main-<sha> HEALTH_URL=https://staging.example.com/health/ready .github/scripts/coolify-deploy.sh`.

## 12. A second, independent edition deployment

Each edition ([editions.md](../product/editions.md)) is a separate tenant; nothing is shared with the standard deployment except the Coolify server (optional) and the api/worker images.

1. **Own Coolify project** (e.g. `scalenderplus-poly`) with its own `staging` and `production` environments — never a second resource inside the standard project's environments.
2. **Own database** (§11 step 3) and own backup schedule and S3 bucket/prefix (§11 step 4).
3. **Application** as in §11 step 5 with the same compose file and `WEB_IMAGE=scalenderplus-poly-web`, so the `web` service runs the poly edition's image. When Coolify builds on the server, also set `EDITION=poly`; `web` refuses to start if the two do not match. With ready-made images: the GHCR package `scalenderplus-poly-web` is private like the others: run `docker login ghcr.io` with a `read:packages` token on the poly server, else its deployment fails to pull `web`. `api` and `worker` use the shared images until edition-specific backend images exist ([editions.md §2.3](../product/editions.md#23-images)).
4. **Own domain** (`APP_URL`), own SMTP sender (`SMTP_FROM`), own Stripe account and price ids (`Billing__Stripe__*`).
5. **Branding**: `BRAND_DISCREET_MESSAGES=true`, a neutral `PUBLIC_APP_NAME`, `BRAND_PRODUCT_NAME`, `BRAND_SUPPORT_EMAIL` (→ `Brand__*`) and the `PUBLIC_BRAND_*` variables (§4) with the poly brand; legal URLs point to the poly operator's imprint, privacy policy and terms.
6. **Consent**: `SIGNUP_CONSENT_VERSION` = the version of the poly web image's consent text (`src/editions/poly/consent.ts`). Without it the api accepts sign-ups without consent; with another version it rejects every sign-up.
7. **Plans**: poly Free limits via `Plans__Free__*` ([plans.md §Per-edition defaults](../product/plans.md#per-edition-defaults)); `Plans__TrialDays` as decided.
8. **Own deploy webhook and API token**; the `deploy-staging` job and its secrets are per deployment (a second GitHub environment, e.g. `staging-poly`, once the pipeline deploys both).

## 13. Landing page

The marketing site (`frontend/landing`, [overview.md §4.2](../architecture/overview.md#42-landing-structure-implemented-m7)) is a separate image and Coolify resource, so marketing changes never redeploy the app and the app never depends on it.

**Build-time settings (decision).** The landing is prerendered static HTML whose canonical URLs, `hreflang` links, Open Graph tags and `sitemap.xml` must be absolute URLs, and whose pages show the product name. Rendering them at container start (like the web app's `/config.json`) would mean rewriting every HTML file and the hydrating JavaScript, or a templating proxy in front; both are fragile for SEO-relevant markup. So these are **build args** of `landing.Dockerfile` (→ `VITE_*`, validated by `frontend/landing/src/lib/siteConfig.ts`; an invalid value fails the build), and a white-label deployment builds its own landing image (or forks the content). All are optional:

| Build arg | Default | Used for |
|---|---|---|
| `EDITION` | `standard` | `standard` or `poly` content (`src/editions/<edition>`), image name |
| `SITE_URL` | `https://www.example.com` | origin of the landing: canonical URLs, hreflang, OG images, sitemap, robots.txt, default bot user agent |
| `APP_URL` | `https://app.example.com` | sign-in (`/login`) and sign-up (`/register`) links |
| `BRAND_NAME`, `BRAND_HUE` | the edition's `brand.json` | product name in the pages, palette hue (0–360) |
| `SUPPORT_EMAIL` | none (placeholder shown) | contact on the legal and bot pages, footer |
| `IMPRINT_URL`, `PRIVACY_URL`, `TERMS_URL` | none: the built-in templates `/legal/*` | the operator's own legal pages (footer links there; the template page then links out) |
| `DPA_URL` | none: `/downloads/dpa-template.pdf` (placeholder) | the operator's data processing agreement (download on `/legal/dpa`) |
| `BOT_USER_AGENT` | `sCalendarPlusBot/1.0 (+<SITE_URL>/bot)` | user agent shown on the bot page; keep it equal to the importer's ([llm-import.md §3](../architecture/llm-import.md#3-fetching-safely)) |

The published images get `SITE_URL`, `APP_URL` and `SUPPORT_EMAIL` from repository variables (`LANDING_SITE_URL`, `LANDING_APP_URL`, `LANDING_SUPPORT_EMAIL`; poly: `POLY_LANDING_*`) in [`build-images.yml`](../../.github/workflows/build-images.yml); unset, they carry the placeholders above. The legal pages are **templates** with `[placeholders]`, clearly marked for the operator and without invented company data; complete them (fork) or point the `*_URL` args to the operator's pages before going live. The DPA download is a placeholder PDF until `DPA_URL` is set (`pnpm --filter landing render:assets` re-renders it and the OG images).

**Legal links of the app.** The web app's footer links its own template pages unless `PUBLIC_BRAND_IMPRINT_URL`, `PUBLIC_BRAND_PRIVACY_URL` and `PUBLIC_BRAND_TERMS_URL` are set (§4). With a landing, set them to the landing's pages (`https://www.example.com/legal/imprint`, `…/legal/privacy`, `…/legal/terms`), so app and landing link the same documents. The importer bot page (`/bot`) is for operators of websites the importer fetches; its user agent links it, and the app links it from the import source form once the importer UI exists (M6).

**Coolify setup.** In the same project and environment as the stack (or the poly project for `scalenderplus-poly-landing`): *+ New* → *Docker Compose* from the repository with *Docker Compose Location* `/deploy/coolify/landing.yml`, Auto Deploy off; environment `IMAGE_TAG` (`main`, or a release `X.Y.Z`), `IMAGE_PREFIX`, `LANDING_IMAGE` (`scalenderplus-landing` or `scalenderplus-poly-landing`); domain on the `landing` service `https://www.example.com:8080`. Make the GHCR packages `scalenderplus-landing`/`scalenderplus-poly-landing` public (or give the server registry credentials) as in §11 step 1. The apex domain redirects to `www` in Traefik (Coolify *Redirect to www* setting or a redirect label); the container itself redirects `/de/` → `/de` and serves `404.html` for unknown paths. Deploy manually or with the resource's webhook; the staging pipeline does not deploy the landing yet.

**Local / self-hosting.** `docker compose -f deploy/docker-compose.yml --profile with-landing up -d --build landing` builds and serves it on `127.0.0.1:${LANDING_PORT:-8090}` (`LANDING_IMAGE` + `EDITION` as a pair, `LANDING_SITE_URL`, see `deploy/.env.example`). The marketing site is not part of the self-host distribution ([plans.md](../product/plans.md#self-host-stance)); the profile exists for local checks and white-label builds.

## 14. Login with Google and Microsoft

For the hosted service only; without the variables the buttons do not appear. Each environment (staging, production) gets its own registration, because the redirect address contains the domain. The domain is the host of `APP_URL`.

**Google** ([Google Auth Platform](https://console.cloud.google.com/auth/overview), one Cloud project):

1. *Branding*: app name, support email, home page, privacy policy, authorized domain. *Audience*: **External**, then **Publish app** (in *Testing* only listed test users can sign in).
2. *Data access*: `openid`, `userinfo.email`, `userinfo.profile`. These are not sensitive, so sign-in works without Google reviewing the app. Showing the app's name and logo on the consent screen needs [brand verification](https://developers.google.com/identity/protocols/oauth2/production-readiness/brand-verification): domain verified in Search Console, public home page, privacy policy on the same domain.
3. *Clients* → *Create client* → **Web application**, authorized redirect URI `https://<domain>/api/v1/auth/external/google/callback`.
4. Client ID → `GOOGLE_CLIENT_ID`, client secret → `GOOGLE_CLIENT_SECRET` (secret; shown once).

**Microsoft** ([Entra admin center](https://entra.microsoft.com) → *App registrations* → *New registration*):

1. Supported account types: **any organizational directory and personal Microsoft accounts**. Redirect URI, type **Web**: `https://<domain>/api/v1/auth/external/microsoft/callback`.
2. *Certificates & secrets* → new client secret. It expires after at most 24 months, and Microsoft logins fail from that day: note the date.
3. *Token configuration* → *Add optional claim* → **ID** → `email`. Add [`xms_edov`](https://learn.microsoft.com/en-us/entra/identity-platform/optional-claims-reference) in the *Manifest* (`optionalClaims.idToken`: `{ "name": "xms_edov" }`) if the picker does not list it. Without it every Microsoft address is confirmed by email once; nothing breaks.
4. *Branding & properties*: home page, terms, privacy policy. Without *publisher verification* the consent screen says "unverified", and many companies let only their admins consent to such apps.
5. Application (client) ID → `MICROSOFT_CLIENT_ID`, secret **value** (not its ID) → `MICROSOFT_CLIENT_SECRET`.

Set the variables in Coolify (secrets locked) and redeploy. Keep a registration once people use it: Microsoft's user ids are specific to the app, so with a new registration nobody's Microsoft login is recognized any more.

## 15. Production on Coolify

Same as staging (§11) with these differences. Pipeline: merging the release PR → `release-please.yml` publishes the images `X.Y.Z` → job `deploy-production` pins `IMAGE_TAG=X.Y.Z` on the production resource, deploys it and waits for `https://<PRODUCTION_URL>/health/ready`. Without the secrets of step 5 the job skips the deployment with a notice.

1. **Database.** Environment `production` → PostgreSQL as in §11 step 3, with its own password. Never share a database with staging.
2. **Bucket.** At another provider or region than the server, private, with an access key for this bucket only. Turn on versioning, so that a stolen key cannot erase the backups, with a lifecycle rule that removes old versions after 14 days. Otherwise expired backups stay forever.
3. **Backups.** Create the key pair on your own computer, not on the server:

    ```sh
    docker run --rm ghcr.io/vandooproject/scalenderplus-backup:latest keygen > scalenderplus-backup.key
    ```

    Store the file in your password manager and in a second place. Then set on the application (step 4): `BACKUP_AGE_RECIPIENTS` (the `age1…` value from the file), `BACKUP_S3_ENDPOINT`, `BACKUP_S3_REGION` (if the provider needs it), `BACKUP_S3_BUCKET`, `BACKUP_S3_ACCESS_KEY`, `BACKUP_S3_SECRET_KEY`. The first backup starts with the deployment. Afterwards run the [restore drill](runbook.md#4-restore-drill) with the file from the bucket. Leave Coolify's own scheduled backups off, or at least without *Save to S3*.
4. **Application.** §11 steps 5–8 with the production domain, *Docker Compose Location* `/deploy/coolify/docker-compose.images.yml` (ready-made images, tested by CI before the release), *Auto Deploy* off and `IMAGE_TAG` = the released version (never `main`), `APP_ENVIRONMENT=production`, `EMAIL_ENABLED=true` and the `SMTP_*` settings. Without email nobody can reset a password.
5. **GitHub.** Environment `production` (*Settings → Environments*; add yourself as required reviewer to approve each deployment): secrets `PRODUCTION_COOLIFY_WEBHOOK_URL` (deploy webhook of the production resource) and `PRODUCTION_COOLIFY_TOKEN` (permissions as in §11 step 9). Their names differ from staging's on purpose, so a release can never deploy to the staging resource by falling back to a repository secret.
6. **Monitoring.** Repository *variable* `PRODUCTION_URL` (host name; on the repository, not only on the environment, because `uptime.yml` reads it too). GitHub starts scheduled runs late at times and disables them after 60 days without activity, so also point an external monitor at `https://<app>/health/ready` (1–5 min interval, alert after 2 failures).

Rollback: set `IMAGE_TAG` to the previous version in Coolify and *Redeploy*.

## 16. Stripe

Subscriptions need a Stripe account; without its keys an instance with `BILLING_PROVIDER=stripe` applies plans and limits but sells nothing. Set it up once in a sandbox (staging) and once live (production):

1. **Products**: one product "Pro" with two recurring prices in EUR, monthly and yearly ([plans.md](../product/plans.md)), tax behaviour *exclusive*. Put the price ids (`price_…`) into `STRIPE_PRICE_PRO_MONTHLY` and `STRIPE_PRICE_PRO_YEARLY`. Prices cannot be edited: to change one, create a new price and swap the id; existing subscribers keep the old price and their plan. To sell Team, add a product "Team" with a monthly and a yearly price *per unit* (one unit = one seat) and set `STRIPE_PRICE_TEAM_MONTHLY` and `STRIPE_PRICE_TEAM_YEARLY`; while they are empty nobody can create an organization.
   To sell own branding, add a product "Own branding" with two recurring *monthly* prices, €10 and €25, tax behaviour *exclusive*. Put the id of the €10 price into `STRIPE_PRICE_BRANDING_MONTHLY` (on top of Pro) and of the €25 price into `STRIPE_PRICE_BRANDING_TEAM_MONTHLY` (on top of Team, per organization). The amounts shown in the app are constants in `frontend/app/src/lib/prices.ts`: change both together. Don't offer these prices for switching in the customer portal.
2. **Tax**: activate Stripe Tax and add the registrations (e.g. OSS). Until then set `STRIPE_AUTOMATIC_TAX=false`, otherwise checkout fails.
3. **Customer portal**: allow updating payment methods, invoice history, cancelling at the period's end, and switching between the two Pro prices.
4. **Failed payments** (Billing → Revenue recovery): retries within 14 days, then *cancel the subscription*.
5. **Webhook**: endpoint `https://<app domain>/api/billing/webhooks/stripe` with the events `customer.subscription.created`, `customer.subscription.updated`, `customer.subscription.deleted`, `customer.subscription.paused`, `customer.subscription.resumed`. Its signing secret is `STRIPE_WEBHOOK_SECRET`.
6. **API key**: a restricted key with write access to Customers, Checkout Sessions, Customer portal and Subscriptions as `STRIPE_SECRET_KEY`.

Check: buy Pro with a test card (`4242 4242 4242 4242`) on staging; `/settings/billing` shows the subscription a few seconds after returning. Locally, `stripe listen --forward-to localhost:8080/api/billing/webhooks/stripe` prints a signing secret for the api and forwards the events.
