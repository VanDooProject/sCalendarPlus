# Architecture Overview

## 1. System context

```text
          Browsers (PWA)                Native calendar apps            Integrators / future native apps
               │                       (Apple, Google, Outlook)                     │
               │ HTTPS (cookie)          │ HTTPS (iCal token / CalDAV)              │ HTTPS (Bearer token)
               ▼                         ▼                                          ▼
   ┌──────────────────────┐   ┌───────────────────────────────────────────────────────────┐
   │  web (Caddy)         │──▶│  api  (ASP.NET Core, .NET 10)                              │
   │  SPA static files    │   │  /api/v1/*  /ical/v1/*  /dav/* (later)  /health/*          │
   │  reverse proxy /api  │   └───────────────┬───────────────────────────────────────────┘
   └──────────────────────┘                   │ EF Core / Npgsql
   ┌──────────────────────┐                   ▼
   │ landing (Caddy)      │         ┌───────────────────┐        ┌──────────────────────────┐
   │ static marketing SSG │         │  PostgreSQL 17    │◀──────▶│ worker (.NET 10)         │
   └──────────────────────┘         │  data + job queue │        │ jobs: LLM import, ICS    │
                                    └───────────────────┘        │ sync, reminders, emails, │
                                                                 │ webhooks, retention      │
                                                                 └─────────┬────────────────┘
                                                                           ▼
                                                     SMTP · Stripe · LLM provider · event websites
```

| Component | Responsibility | Scaling |
|---|---|---|
| **api** | REST API, auth, iCal feeds, CalDAV (later), Stripe webhooks, OpenAPI doc. Stateless. | Horizontal (N replicas). |
| **worker** | Background jobs from the Postgres job queue and cron schedules. No inbound HTTP except health. | 1–N replicas (SKIP LOCKED makes it safe). |
| **web** | Serves the Vue SPA; reverse-proxies `/api`, `/ical`, `/dav`, `/.well-known` to api so the app is **same-origin** (simple cookies, no CORS). | Static. |
| **landing** | Static marketing site (prerendered Vue). Separate domain (`www.`). | Static. |
| **postgres** | System of record, job queue, full-text search. | Vertical; managed backups. |

**Why a separate worker:** LLM calls take seconds to minutes and fetch untrusted websites. Isolating them protects API latency, lets us restrict the worker's network egress differently, and scale independently. Both share the same Application/Infrastructure code.

**Why no Redis/message broker:** Postgres covers queueing (`FOR UPDATE SKIP LOCKED`), caching needs are small (feeds use ETags), and Coolify ops stay simple. Revisit if job throughput > ~50 jobs/s.

## 2. Repository layout (monorepo)

```text
/
├── backend/
│   ├── SCalendarPlus.slnx             # XML solution format (.NET 10 default)
│   ├── Directory.Build.props          # nullable, warnings-as-errors, analyzers, LangVersion, lock files
│   ├── Directory.Packages.props       # central package versions
│   ├── src/
│   │   ├── SCalendarPlus.Core/         # domain model + permission engine + recurrence + entitlement rules (no EF, no ASP.NET)
│   │   ├── SCalendarPlus.Application/  # use cases (commands/queries), validation, ports (interfaces)
│   │   ├── SCalendarPlus.Infrastructure/ # EF Core DbContext + migrations, Ical.Net, LLM, email, Stripe, fetcher
│   │   ├── SCalendarPlus.Api/          # ASP.NET Core host: endpoints, auth, OpenAPI, iCal/CalDAV handlers
│   │   └── SCalendarPlus.Worker/       # Generic host: job runner, schedulers
│   └── tests/
│       ├── SCalendarPlus.Core.Tests/           # pure unit + property tests
│       ├── SCalendarPlus.Application.Tests/    # use cases with fakes
│       ├── SCalendarPlus.IntegrationTests/     # API + Postgres (Testcontainers), iCal golden files
│       └── SCalendarPlus.ArchitectureTests/    # NetArchTest layering rules (references every src project)
├── frontend/
│   ├── package.json                   # pnpm workspace root
│   ├── packages/
│   │   ├── api-client/                # generated OpenAPI types + typed fetch client + MSW mocks
│   │   ├── ui/                        # shared design tokens & components (used by app + landing)
│   │   └── plans/                     # plans.json: plan prices and limits (landing pricing; checked against PlansOptions)
│   ├── app/                           # Vue 3 SPA / PWA (src/editions/<edition>: build-time editions)
│   └── landing/                       # marketing site (vite-ssg; src/editions/<edition> like the app)
├── e2e/                               # Playwright: mocked/, fullstack/ and landing/ projects
├── deploy/
│   ├── docker/                        # Dockerfiles: api, worker, web, landing
│   ├── docker-compose.yml             # production-like stack (Coolify)
│   ├── docker-compose.dev.yml         # Postgres + Mailpit for local dev
│   └── caddy/                         # Caddyfiles
├── docs/
├── .github/workflows/
├── release-please-config.json, .release-please-manifest.json
└── commitlint.config.mjs
```

### Layering rules (pragmatic clean architecture)

- `Core` depends on nothing but NodaTime. It contains the parts that must be provably correct: permission engine, recurrence expansion helpers, plan-limit rules, dedupe-key computation.
- `Application` depends on `Core`. Use cases are plain classes (`CreateEventHandler`) invoked directly by endpoints — **no MediatR** (indirection without benefit; MediatR is also commercially licensed now). Application **may use `AppDbContext` directly** via an `IAppDbContext` interface — no generic repository layer over EF.
- `Infrastructure` implements ports (`ILlmExtractor`, `IEmailSender`, `IBillingProvider`, `IWebFetcher`, `IClock`).
- `Api` and `Worker` are composition roots only.
- Architecture rules enforced by NetArchTest-based tests in `SCalendarPlus.ArchitectureTests` (a separate project because it must reference every layer, including the hosts). "Composition root only" means: nothing references Api/Worker, Api and Worker do not reference each other, and neither touches EF Core or Npgsql directly (data access goes through Application/Infrastructure).

## 3. Backend key libraries

| Concern | Choice | Why / alternatives |
|---|---|---|
| Web framework | ASP.NET Core **Minimal APIs** with endpoint groups | Less ceremony, native OpenAPI metadata, fast. Controllers would also work; we don't need them. |
| OpenAPI | `Microsoft.AspNetCore.OpenApi` (built-in) + **Scalar** UI in dev | First-party doc generation since .NET 9; Swashbuckle no longer default. |
| Validation | .NET 10 built-in minimal API validation (DataAnnotations) + explicit domain checks | FluentValidation only if rules outgrow attributes. |
| ORM | **EF Core 10 + Npgsql**, `EFCore.NamingConventions` (snake_case) | Requirement; migrations in Infrastructure. Raw SQL (via EF `SqlQuery`) for hot listing queries. |
| Time | **NodaTime** (+ `Npgsql.EntityFrameworkCore.PostgreSQL.NodaTime`) | `ZonedDateTime`/`LocalDate`/IANA tzdb done right; `DateTime` is a known source of TZ bugs. |
| iCalendar | **Ical.Net** (v5) | Mature RFC 5545 parse/serialize + RRULE evaluation. Wrapped behind `IICalendarSerializer` so we can patch/replace. |
| Auth | **ASP.NET Core Identity** (cookie auth, TOTP 2FA; **passkeys** in .NET 10 from v1), PAT bearer handler (custom) | Proven password hashing, lockout, 2FA. OpenIddict added later for OAuth2/PKCE for native apps. No self-made JWT for the web (cookies are safer for a same-origin SPA). |
| Jobs / scheduling | **Own Postgres job queue** (`jobs` table, `SKIP LOCKED`) + **Cronos** for cron parsing, run by a `BackgroundService` | Transparent, zero extra infra, transactional enqueue with business data (outbox for free). Alternatives: Hangfire (good dashboard, but extra schema and pro features licensed), Quartz.NET (heavyweight clustering config). |
| HTML processing | **AngleSharp** | Sanitize/strip HTML, extract JSON-LD, readable text. |
| LLM | Provider abstraction `ILlmExtractor`; default **Anthropic** via official Anthropic .NET SDK; `OpenAiCompatibleExtractor` for self-host/local models | See [llm-import.md](llm-import.md). |
| Email | **MailKit** via SMTP (`IEmailSender`, worker only); use cases queue mails with `IEmailOutbox` as `email.send` jobs (sent after commit, retried). Templates: a minimal code-based layout (`EmailTemplate`: subject, paragraphs, call-to-action → text + HTML, all values encoded); **Fluid** (Liquid) once copy needs to be editable outside code | Provider-agnostic; Mailpit in dev and tests. |
| Telegram | Own minimal Bot API client (`ITelegramBot`, 3 calls) on `HttpClient`; `telegram.send` jobs, webhook for linking chats | Optional notification channel. The bot token is part of every URL, so logs and traces are off for this client. |
| Billing | **Stripe.net** behind `IBillingProvider` | See [plans.md](../product/plans.md). |
| Resilience | `Microsoft.Extensions.Http.Resilience` (Polly v8) | Retries/timeouts for LLM, fetch, webhooks. |
| Rate limiting | Built-in `Microsoft.AspNetCore.RateLimiting` | Per IP / per token / per feed token. |
| Observability | `ILogger` JSON console + **OpenTelemetry** (traces, metrics, OTLP exporter optional) | Coolify collects stdout; OTLP if operator wants. |
| Testing | **xUnit v3** on Microsoft.Testing.Platform (`global.json` `test.runner`), **Testcontainers** (Postgres), **Respawn**, **CsCheck** (property tests; plain C#, no F# runtime, works with any test framework), **Verify** (snapshot/golden iCal files) | |
| Ids | UUIDv7 (`Guid.CreateVersion7()`) | Time-ordered → good B-tree locality; safe to expose. |

## 4. Frontend key libraries

| Concern | Choice | Why / alternatives |
|---|---|---|
| Framework | **Vue 3** (`<script setup>`, TS strict) + **Vite** | Requirement. |
| Package manager | **pnpm** workspaces | Fast, strict; monorepo-friendly. |
| Routing / state | Vue Router; **TanStack Query (vue-query)** for server state (the session is the `['me']` query); small module-level composables for UI state (theme, toasts); **Pinia** only once shared client state outgrows them | Server cache, invalidation, optimistic updates without hand-written stores. |
| API client | **openapi-typescript** (types) + **openapi-fetch** | Tiny runtime, types straight from OpenAPI; no codegen of classes. See [api.md](api.md). |
| Calendar grid | **FullCalendar** v7 (MIT; `@fullcalendar/vue3` bundles daygrid, timegrid, list, interaction and the themes; named time zones via `temporal-polyfill`) | Mature, handles DnD/resizing; ships plain CSS files (no runtime `<style>` injection, so the CSP keeps `style-src 'self'`). Premium (resource) plugins not needed. Alternative: Schedule-X. |
| Styling / components | **Tailwind CSS v4** + **Reka UI** (headless, accessible primitives) wrapped as `Ui*` components in `packages/ui`; icons **Lucide** (`@lucide/vue`, tree-shaken); **Inter** self-hosted (`@fontsource-variable/inter`, CSP `font-src 'self'`) | Accessible primitives + design tokens; dark mode via CSS variables. |
| Forms | Auth/settings forms: a small `useForm` composable (client rules + problem `errors` per field); **VeeValidate** + Zod schemas when the event editor needs cross-field rules | |
| QR codes | **uqr** (encoder only, ~10 kB), rendered as SVG in the page | The 2FA secret never leaves the browser for a QR service. |
| i18n | **vue-i18n** (en, de) | |
| Dates | **Temporal polyfill** (`temporal-polyfill`) | Correct time zones in the browser; aligns with NodaTime concepts. |
| PWA | **vite-plugin-pwa** (Workbox `generateSW`) | Install, offline shell (precached app files only), update prompt, web push (`public/push-sw.js`). |
| Mocks | **MSW** handlers in `packages/api-client` | Shared by dev "mock mode", Vitest and Playwright mocked e2e. |
| Unit tests | **Vitest** + Vue Test Utils | |
| Landing | **vite-ssg** + shared `ui` package | Prerendered static HTML for SEO; same stack as app. |

### 4.1 Web app structure (implemented, M3)

- **Routes** (`frontend/app/src/router.ts`, every page and layout its own chunk): the shell (`layouts/AppShell.vue`: sidebar with navigation and the calendar list, top bar with language, theme and user menu, a drawer below `lg`) holds `/calendar`, `/groups`, `/settings/profile`, `/settings/security`, `/settings/billing` (hidden for plan `selfhost`), `/settings/organizations` (for members of one, and where one can be created), `/organizations/:organizationId`; the auth layout holds `/login`, `/register`, `/forgot-password`, `/reset-password`, `/verify-email` (email links) and `/invite`. Route meta: `requiresAuth` (signed out → `/login?next=<path>`; `next` is accepted only as an in-app path), `guestOnly` (signed in → `next` or the calendar), `title` (i18n key of the document title). After client-side navigation the page's `h1` gets the focus.
- **Session**: `GET /me` is the `['me']` query (`composables/session.ts`); a `401` there means signed out (`null`), not an error. The guard awaits it (`ensureQueryData`); login/2FA put the returned user in the cache and refetch the `ETag` that profile changes send as `If-Match`; logout clears the whole query cache. Any other request answering `401 unauthenticated` ends the session centrally (`appContext.ts`): cache cleared, protected page → login with `next`, toast.
- **Errors**: openapi-fetch results go through `call()` (`lib/apiError.ts`), which throws `ApiError` (status, problem, `code`, field `errors`, `Retry-After`) or `NetworkError`. Messages come only from i18n: `errors.code.<code>` for every `ErrorCode` of the contract (the client exports the codes as a runtime list checked with `satisfies Record<ErrorCode, true>`; a type assertion fails `typecheck` when the English messages miss one, and a test checks every locale), `rate_limited` names the wait from `Retry-After`. Forms show field errors under the fields and a form-level alert (`role="alert"`) and focus the first invalid field; mutations without local handling become an error toast; `app.config.errorHandler` catches the rest.
- **Theme**: light/dark/system, stored in `localStorage` (`scal.theme`) and applied before the first paint by `public/theme-init.js` (a file, because the CSP forbids inline scripts); the `dark` class on `<html>` switches the `--scal-*` variables of `packages/ui/src/tokens.css`.
- **i18n**: en/de JSON, precompiled at build time by `@intlify/unplugin-vue-i18n` (runtime-only vue-i18n: smaller and no runtime code generation under the CSP). The language follows the stored choice, the browser and, after login or a profile change, the profile's `locale`.
- **Groups** (`views/groups`, `composables/groups.ts`, issue #55): `/groups` lists the user's groups (role, member count) and creates one; `/groups/:groupId` is a layout (name, role, member count, frozen notice) with route tabs `members`, `invites` (admins and owners) and `settings`; the sidebar lists the groups too. Query keys live below `['groups']` (`groupKeys`), so accepting an invite or leaving invalidates all of it; member and invite lists refetch whenever shown. Which actions appear is computed client-side from the roles (`lib/groupRoles.ts`, a mirror of `MembershipPolicy`, permissions.md §6.1: role changes up to the actor's assignable role, removals, billing transfer, invite roles; hints for the last owner and the billing owner), but every action handles the api's answer: `last_owner`, `billing_owner_transfer_required`, `billing_owner_must_be_owner`, `group_frozen`, `group_has_calendars` and `insufficient_permission` get sentences that say what to do next (`lib/groupErrors.ts`). PATCH/DELETE send `If-Match` (group `ETag`, member `etag`); a `412` reloads the group's queries and shows the "changed in the meantime" message (`useGroupChange`). Removal, leaving and demotion offer "Also revoke individual event shares" (checked by default; unchecked sends `revokeEventShares=false`). Invite links are shown once after creating (copy button); pending invites can be revoked.
- **Invite page** (`/invite?token=`): shows group, inviter, role and expiry from the anonymous `POST /invites/preview` (token in the body), sends signed-out visitors to login or sign-up with `next` back to the page, then accepts; `invite_email_mismatch` (offers to switch accounts), `email_not_verified` (resend link), `group_frozen` and `token_invalid` (expired, revoked, used — also after an automatic join) get their own states.
- **Calendar** (`views/calendar`, `lib/calendarView.ts`, `composables/calendars.ts`, issue #56): FullCalendar 7 (classic theme CSS files, palette variables mapped onto the `--scal-*` tokens in `calendar.css`) behind an own toolbar (today, previous/next, month/week/day/agenda, range title as the `h1`; shortcuts t, n/p, m/w/d/a). View and date live in the URL (`?view=&date=`); phones (< 640 px) start in the agenda. Time zone and week start come from `/me`; en/de. The window (`visibleRange`, computed with Temporal in the user's zone: month = six weeks) is fetched with `GET /events?expand=occurrences&timeZone=` under the key `['events', { from, to, timeZone, calendarIds, sharedWithMe }]`; `calendarIds` narrows to the shown calendars, except with "Shared with me" on (those events belong to calendars the user cannot see), then the window is fetched whole and filtered on the client. `truncated` shows a notice offering a shorter view. Busy items (`free_busy`, `title: null`) are striped blocks labelled with their `coverTitle` (`aria-label` "<cover title> (busy)") or "Busy", not focusable or clickable; transparent busy items and items without times draw nothing. Read-only events carry a lock and `aria-label` (full indicators: #60). Clicking an event opens read-only details (`EventDetailsDialog`). The sidebar (`CalendarLayerList`) toggles calendars and picks colors through `PUT /calendars/{id}/prefs` (If-Match: the overlay's `etag` or `*`; optimistic, 412 reloads) for calendars of `GET /calendars` only; "Shared with me" is a per-device toggle in `localStorage` (`scal.calendar.sharedWithMe`).
- **Recurrence** (`components/calendar/RecurrenceEditor.vue`, `lib/recurrence.ts`, issue #59): the event dialog's "Repeat" offers presets that follow the start date, a custom builder (interval, weekdays, day / nth / last weekday / last day of the month) and the end (never, date, number of times). The start's weekday always belongs to the rule, because the start counts as an occurrence. Rules the builder cannot express (`BYSETPOS`, several month days, …) show as "Current rule" and are sent back unchanged. Saving or deleting an occurrence first loads the series: "this and following" is offered only on occurrences of the rule at the series' wall-clock time (not on `rdates` or DST-shifted ones) and "this event" not for a changed rule; on the first occurrence "this and following" means "all". `recurrence` is sent only when the rule was edited or names days and the start moved to another one, always with the series' `rdates`/`exdates` (moved like the start). For "all", the series start moves to a date of the new rule. For a split, an unchanged `COUNT` stays the total (the new series gets the rest). "Delete this and following" ends the series with `UNTIL`. `droppedExceptions` are listed before the dialog closes.
- **Event permissions** (`components/calendar/EventPermissions.vue`, `EventAccessExplain.vue`, `lib/eventPermissions.ts`, issue #61): the event details dialog has tabs (WAI-ARIA tabs). "Permissions" appears only at event level `manage` (permissions.md §4.4): `GET /events/{id}/overrides`, rows with principal icons (user, group with minimum role, anyone with the link, everyone in the calendar) and the override levels in plain words (Hidden, Busy only, Can view, Can edit), adding people from my groups, my groups and everyone, presets "Private" (`everyone → none`) and "Busy only for everyone" (`everyone → free_busy`), saved as one `PUT` with `If-Match`. `violations` of `422 override_invalid`/`403 external_sharing_not_allowed` are shown under the offending rows; `412` takes the new `etag` and keeps the edits; `402`, `calendar_frozen` get their own sentences. "Why can I see this?"/"Who sees what" renders `GET /events/{id}/access/explain` as a timeline (step kinds → en/de sentences, the decisive step marked); calendar managers pick another person. Others see their level with a "Why?" link. Events with `hasOverrides` carry a shield icon ("Custom permissions", also in the event's `aria-label`). "Move" (`EventMoveDialog`, event level `manage`) offers the calendars where the user may add events and sends `POST /events/{id}/move` with the event's `etag`; `409 override_invalid_in_target` lists the blocking entries (principal, level, reason).
- **Booking** (`views/booking`, `components/booking`, `composables/booking.ts`): `/booking` manages the pages (tabs appointments, form, settings, link and website); the public `/book/:slug`, `/embed/book/:slug` and `/appointment?token=` need no session and have their own layouts. See [booking.md](booking.md).
- **Cover titles** ([privacy-levels.md §5](privacy-levels.md#5-cover-titles)): the event dialog has an optional "Cover title" field (≤ 200, with a hint who sees it); create sends it only when set, edits merge-patch it (`null` when cleared), occurrence edits send it in the occurrence patch. The details dialog shows editors and readers "Others who only see busy time see: …"; the permission editor and the explainer show what "Busy only" principals see.
- **Editions and branding** ([editions.md](../product/editions.md)): `VITE_EDITION` (default `standard`) picks one folder of `src/editions/` through the `@edition` alias (`vite.config.ts`); an edition exports its id, leak-check marker, brand defaults (`brand.json`: name, hue), locale overlays (merged over the base messages in `i18n.ts`) and feature flags, and may ship its own `favicon.svg` (else `src/assets/favicon.svg`). The build writes the edition's name into `index.html`'s `<title>` and emits its favicon, so neither flashes the standard brand. At runtime `config.ts` reads `brand` from `/config.json` (name, logo, hue, support and legal links; invalid values fall back to the edition defaults): the name replaces `app.name` and the document title, the hue is set on `<html>` as `--scal-brand-hue` (the palette in `packages/ui/src/tokens.css` darkens its text-bearing steps for green to cyan hues so every hue keeps WCAG AA; tested). App code never imports an edition folder directly (ESLint rule), and the CI leak check keeps poly strings and files out of the standard build.
- **History** (`components/HistoryList.vue`, `composables/history.ts`, `lib/history.ts`): `GET /audit` as a list of sentences with old and new values, 20 at a time; a tab of the event dialog (event level `manage`), a card in the calendar settings (`manage`, includes the events) and in the group settings (admins, owners). Ids become names from the response's `names`; unknown actions read "Changed", unknown fields are left out. At the end it says how far back the plan goes, with a link to the billing page when it is the reader's own Free plan.
- **Organizations** (`views/organizations`, `components/organizations`, `composables/organizations.ts`): members see who belongs to it, admins also usage and groups, owners also the Team subscription, name and deletion. Plan card, usage meters and the return from the checkout are shared with the billing page (`PlanCard`, `PlanUsage`, `useCheckoutReturn`).
- **Plan and trial**: `GET /me/entitlements` is the `['entitlements']` query (`composables/entitlements.ts`); while `trialEndsAt` is set (never for `selfhost`) the top bar shows "Pro trial: N days left" (`role="status"`, dismissible for the browser session). **Billing page** (`views/settings/BillingView.vue`, `composables/billing.ts`): plan, checkout, portal and usage meters; after `?checkout=success` it asks for up to 30 seconds until the subscription has arrived. **Upgrade dialog** (`components/PaywallDialog.vue`, `composables/paywall.ts`, `lib/planLimits.ts`): every action that can answer `402` — creating a group or calendar, email and link invites, accepting an invite, saving event permissions, inviting attendees, moving an event, saving a booking page — passes the error to `offerUpgrade(error, { owner })`, which opens one contextual dialog: the limit (`limit.key`) as title and a `used of max` meter, the plan's wording from `plan`/`trialEndsAt` (Free, the Pro trial with its end date, paid Pro, Team, self-hosted), what Pro would change (Free only), "only the owner can upgrade" when the plan is someone else's (e.g. the group's billing owner), and "See plans" (the billing page) or, while the instance has no checkout, "Upgrades are coming soon"; `feature_not_in_plan` gets the same dialog without a meter. The form keeps its own inline message. "Not now" hides the dialog for that limit key (or feature) for 14 days (`localStorage` `scal.paywall.notNow`, failures ignored); "OK" just closes it.
- **Legal pages**: every page has a footer with imprint, privacy policy and terms (`LegalLinks.vue`: in `AuthLayout`, `AppShell` and the 404 page) plus the support address when configured; sign-up names the terms and the privacy policy. Each link goes to the deployment's own page (`PUBLIC_BRAND_IMPRINT_URL`, `_PRIVACY_URL`, `_TERMS_URL` in `/config.json`) when set, else to a built-in page (`/legal/imprint|privacy|terms`, public, `views/legal/LegalView.vue`): a minimal template with bracketed placeholders, clearly marked for the operator with the variable to set (the privacy template describes what the software stores; no invented company data).
- **Installable app (PWA)**: production builds register a Workbox service worker (`src/pwa.ts`, `vite.config.ts`) that precaches the built app (HTML, scripts, styles, fonts, icons) and answers navigations with `index.html`, so the shell opens offline. It routes nothing else: api responses, `/ical/` feeds, `/config.json` and the manifest always come from the network and are never cached (navigations to the proxied paths are excluded too). A new build installs in the background and waits; `UpdatePrompt.vue` offers "Reload" (activates it) or "Later". The edition's `/manifest.webmanifest` and icons come from the build ([editions.md §2.1](../product/editions.md#21-frontend)); Caddy replaces the manifest's name with `PUBLIC_BRAND_NAME` (`deploy/caddy/manifest.webmanifest.tmpl`), the app the theme colour with `PUBLIC_BRAND_HUE`. The strict CSP already allows `worker-src 'self'` and `manifest-src 'self'`. Dev and mock mode register no service worker (MSW owns the scope). Installability (no Chromium installability errors under the production CSP), the offline shell and the update prompt were verified with Playwright against the Caddy image config.
- **Offline agenda** (`lib/offlineAgenda.ts`, `composables/offlineAgenda.ts`, `OfflineAgenda.vue`): while signed in, the app keeps the next 14 days of the shown calendars in `localStorage` (title, time, place, color; no descriptions or people) and refreshes them on start, after event changes, on focus and every 15 minutes. It is read-only and replaces the "can't reach the server" page, or a calendar window that was not loaded before the connection was lost. The copy is **not encrypted**, so it exists only after a login with "Keep me signed in" (the checkbox says so) and is deleted at once by signing out (also without a connection), by a `401` (session ended on the server), by the next login and when its days are over. `localStorage` rather than IndexedDB, because deleting is synchronous and holds for every open tab.
- **Calendar apps guide**: `/help/calendar-apps` (signed in, linked from the footer) renders the subscription guide of [guides/calendar-apps.md](../guides/calendar-apps.md) in en/de.
- **Mock mode**: the MSW handlers keep a small session (`mockAuth`: signed in, pending second factor, profile with a version-based `ETag`, 2FA state) and answer `401` for protected paths while signed out; `mockGroups` holds groups, members and invites with the server's role rules and `ETag`s (the mock user owns "FC Lions", is a member of "Book club"; `mockInviteTokens` lead to "Choir", a frozen group, an email invite for someone else or nowhere); `mockCredentials` lists the inputs that trigger 2FA, rate limits or invalid links. `mockCalendars` holds calendars (owned group and personal ones, a read-only group calendar, Adam's calendar shared at `free_busy`), overlays and a seed anchored to the current week (a weekly series with a cancelled occurrence; series are expanded from their RRULE, all-day events, busy blocks, a "Shared with me" event; `truncateAt` simulates `truncated`). `overrides` holds event overrides ("Training" through the creator floor refuses external shares such as Olga, "Dentist" is private, the league match is shared with Max) and the explainer answers with a small copy of the engine. Mock mode starts signed in; `localStorage['scal.mock.session'] = 'signed-out'` starts at the login page (used by the mocked e2e suite).

### 4.2 Landing structure (implemented, M7)

`frontend/landing` is prerendered with vite-ssg into one static HTML file per page and locale and hydrated in the browser (only the hero demo's viewer switch and the pricing period switch are interactive).

- **Pages and locales** ([`src/lib/routes.ts`](../../frontend/landing/src/lib/routes.ts)): home (hero about per-event permissions with a "seen as …" demo, features, pricing, FAQ), `legal/{imprint,privacy,terms,dpa}` and `bot`; English at the root (`/`, `/bot`), German under `/de` (`/de`, `/de/bot`); every page links its translations (`hreflang`, `x-default` = English) and has a canonical URL, description and Open Graph tags with a per-locale OG image (1200×630, committed PNGs rendered by `scripts/render-assets.mjs`, no product name in them). `robots.txt` and `sitemap.xml` (with alternates) are generated at build time; a prerendered `404.html` (noindex) is served for unknown paths.
- **Messages**: plain JSON per locale (`src/locales`), looked up by a tiny helper (`src/lib/messages.ts`; no vue-i18n, nothing switches locale at runtime); a missing key fails the prerender.
- **Editions**: like the app ([editions.md §2](../product/editions.md#2-build-time-edition-separation)): `VITE_EDITION`, `src/editions/<edition>` behind the `@edition` alias, a locale overlay per edition, the edition's favicon, OG images and hue, plan overrides and whether it markets the importer. The leak check runs on the landing build too.
- **Pricing**: generated from [`@scalendarplus/plans`](../../frontend/packages/plans/plans.json) (plans.md), with the edition's overrides; no number is written in a page.
- **Design**: Tailwind v4 with the shared `ui` tokens (`tokens.css`), self-hosted Inter, light/dark from the system preference (`public/theme-init.js`). No inline scripts or styles (strict CSP); `scripts/check-dist.mjs` fails the build otherwise and checks every page's SEO tags.
- **Site settings are build-time** (`src/lib/siteConfig.ts`: `VITE_SITE_URL`, `VITE_APP_URL`, `VITE_BRAND_NAME`, `VITE_BRAND_HUE`, `VITE_SUPPORT_EMAIL`, `VITE_{IMPRINT,PRIVACY,TERMS,DPA}_URL`, `VITE_BOT_USER_AGENT`): the canonical URLs, sitemap and OG tags need absolute URLs in the static HTML, so a white-label deployment builds its own landing image ([coolify.md §13](../deployment/coolify.md#13-landing-page)).

## 5. Cross-cutting decisions

- **Same-origin deployment**: `app.example.com` serves SPA and proxies the API → session cookie `__Host-scal`, `SameSite=Lax`, `HttpOnly`, `Secure`; CSRF protection via required header `X-Requested-With: scal` on unsafe methods plus antiforgery token for form posts. Native clients use bearer tokens (no cookies).
- **Configuration** via environment variables only (`Section__Key`), validated at startup (`ValidateOnStart`). See [coolify.md](../deployment/coolify.md).
- **Multi-tenancy**: single database, row-level ownership via the permission engine; no Postgres RLS in MVP (all access goes through the engine; RLS considered as defense-in-depth later).
- **Time**: all instants stored as `timestamptz` (UTC); wall-clock + IANA zone kept for events; server never uses the host time zone. `IClock` (NodaTime) injected for testability.
- **Feature flags**: table `feature_flags`, overridden by `Features__{key}`; read on every use, so a switch applies at once on all replicas (`FeatureFlagService`). Admins switch them in the console (api.md "Administration").
- **Security headers**: CSP (strict, no inline scripts), HSTS, Referrer-Policy `same-origin` (feed tokens must never leak via Referer). No page may be framed except `/embed/*` ([booking.md](booking.md) §7).
- **Audit**: domain operations call `IAuditLog.Record(action, resourceType, resourceId, before, after)`, which stages an `audit_events` row in the same unit of work as the mutation (same transaction); see data-model.md §8.
- **Outbox**: domain changes enqueue jobs (webhooks, notifications) in the same transaction via the `jobs` table.

## 6. Job types (worker)

Queue mechanics (`Application/Jobs`, `Infrastructure/Jobs`, data-model.md §8): use cases stage jobs with `IJobScheduler.Enqueue` in the same unit of work as their data (`IAppDbContext.SaveChangesAsync` commits both — transactional outbox); `EnqueueUniqueAsync` deduplicates by key for schedules. The worker runs `Jobs__Concurrency` slots that claim one due job each (`FOR UPDATE SKIP LOCKED` + lease), run its `IJobHandler` in a fresh DI scope while renewing the lease, then delete it, retry it with exponential backoff, or dead-letter it (`PermanentJobFailureException` or attempts exhausted). Delivery is at-least-once (a crashed worker's job runs again when its lease expires), so handlers must be idempotent. Handlers are registered only in the worker (`AddJobHandlers`, next to `AddJobProcessing` with the senders they need); the api only enqueues — its Development start validates the whole container (`ValidateOnBuild`), so a handler registered there without its sender fails the start (regression test `DevelopmentStartupTests`). Each claim attempt and lease renewal beats the `job-loop` readiness heartbeat; an idle worker polls every `Jobs__PollInterval`.

Daily jobs are registered as `RecurringJob` (type and UTC time); the worker's `RecurringJobService` keeps the next run of each queued, deduplicated by key, so several workers enqueue it once.

| Job | Trigger | Notes |
|---|---|---|
| `import.run` | cron per import source | See llm-import.md. |
| `ics.sync` | interval per ICS subscription, queued by the worker's minute tick | Conditional GET. |
| `reminder.process` | every 30 s per event with due reminders; every event change | Sends through `IUserNotifier` and computes the next due time (api.md "Reminders"). |
| `email.send` | enqueued (`IEmailOutbox`) | Retries with backoff (8 attempts); invalid/rejected recipient → dead letter. |
| `telegram.send` | enqueued (`IUserNotifier`) | Retries with backoff (8 attempts); chat gone → unlinked; rejected message → dead letter. |
| `webhook.fan_out` | enqueued in the transaction of a change, if a webhook watches the calendar | Creates the deliveries its owner may see. |
| `webhook.deliver` | after `webhook.fan_out`; every 15 s for webhooks with waiting messages | One job per webhook. HMAC-signed, retries for 24 h, auto-disable after 50 consecutive failures. |
| `history.trim` | daily 03:30 UTC | Deletes `audit_events` older than the owner's plan keeps them, 30 days after they stopped being visible; entries without a plan (accounts) after 365 days. |
| `digest.build` | every 5 min per user whose digest is due (06:00 in their time zone) | Sends through `IUserNotifier` (api.md "Digests"). |
| `retention.trim` | daily 02:30 UTC | Removes data past its period (`Retention__*`, data-model.md §11). |
| `tzdb.recompute` | on deploy when tzdb version changes | Recompute UTC instants of future events. |
| `billing.reconcile` | daily | Compare with Stripe; repair missed webhooks; cancel subscriptions of deleted accounts and organizations; set the seats of Team to those in use. |
| `billing.cancel` | enqueued when an account is deleted | Ends all its subscriptions at Stripe (api.md "Account deletion"). |
| `trial.remind` | daily | Email accounts whose reverse trial ends within 7 days, once each ([plans.md](../product/plans.md)). |
