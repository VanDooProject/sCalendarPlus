# Editions and White-Label

sCalendarPlus is built from **one codebase into two editions**:

| Edition | Key | Audience | Default brand |
|---|---|---|---|
| **Standard** | `standard` | Clubs, teams, families (see [vision.md](vision.md)); white-labelable per deployment | "sCalendarPlus" |
| **Poly** | `poly` | Customer edition for polyamorous, non-monogamous and kink-positive communities ("polycule calendar") | set by the customer (open question, [roadmap](../roadmap.md#open-questions-for-the-owner)) |

The per-event permission model is the same in both; the poly edition adds wording, defaults and modules that only make sense for its audience.

## 1. Tenant model

Each edition is a **fully independent tenant**: own deployment, own database, own domain, own billing (Stripe) account, own images. There is **no multi-tenancy inside one database** — no shared users, no cross-edition queries, no tenant column.

| | Standard | Poly |
|---|---|---|
| Coolify project | `scalenderplus` | own project (see [coolify.md §12](../deployment/coolify.md#12-a-second-independent-edition-deployment)) |
| Database | own | own |
| Web image | `scalenderplus-web` | `scalenderplus-poly-web` |
| api / worker images | `scalenderplus-api`, `scalenderplus-worker` | same images until poly-only backend modules exist (§2.3) |
| Domain, SMTP sender, Stripe account | own | own |

Rationale: the poly edition processes special-category data (§7); hard separation keeps a breach, subpoena or sub-processor of one tenant from touching the other, and lets each tenant have its own legal entity, terms and privacy policy.

## 2. Build-time edition separation

The edition is chosen at **build time** so poly-only code, wording and assets **never ship in standard builds** (owner requirement: nothing from the poly edition leaks into white-label versions).

### 2.1 Frontend

- Vite env `VITE_EDITION=standard|poly` (default `standard`).
- Edition-specific code lives in `frontend/app/src/editions/<edition>/` and is imported only through the Vite alias `@edition`, which points at the selected folder. The other folder is never imported, so it is never bundled.
- Shared code imports the selected edition only as `@edition`, never `editions/poly/…`, `editions/standard/…` or an `@edition/…` subpath. The lint rule `scal/editions` (`frontend/eslint.config.js`, tested in `editionLint.spec.ts`) rejects all forms that make Vite bundle a folder: static imports, dynamic `import()` (also with a template string), `import.meta.glob()` and `new URL(…, import.meta.url)`; tests are exempt.
- Static shell before `/config.json` loads: the build writes the edition's default name (`brand.json`) into `index.html`'s `<title>` and emits the edition's `favicon.svg` (default: `src/assets/favicon.svg`) as `/favicon.svg`. The poly favicon is a plain, discreet calendar glyph in the poly hue; the leak check matches it by content hash, so it can't end up in a standard build.
- Installable app (PWA): the build also emits the edition's PNG icons (`icons/icon-192.png`, `icon-512.png`, `icon-maskable-512.png`, `apple-touch-icon.png`, renderings of its favicon; default: `src/assets/icons/`) and `/manifest.webmanifest` with the edition's name, the theme colour of its hue (palette step 600) and those icons (`src/lib/webManifest.ts`). No description, so the home screen doesn't say what the app is for. The poly icons are matched by hash like the favicon; the manifest is one of the build's text files the leak check searches.

The landing (`frontend/landing`) follows the same pattern: `VITE_EDITION`, `src/editions/<edition>/` behind `@edition` (the `scal/editions` lint rule covers it), a locale overlay per edition (the poly one replaces hero, demo, features, FAQ and pricing taglines and adds the Art. 9 section to the privacy template), the edition's favicon, OG images and hue, its plan overrides and whether it markets the importer. Poly landing content is discreet: a calendar for partners, metamours, constellations and co-parents, no explicit content and no mention of the adult add-on (§7.2; a unit test rejects explicit words in the poly overlay).

### 2.2 CI leak check

A CI step builds the **standard** edition and fails if anything of the poly edition appears anywhere in `dist/` (`frontend/app/scripts/check-edition-leak.mjs`, unit tests in `editionLeak.spec.ts`). It combines:

- **Derived markers.** The markers come from the other edition's folder itself, so new poly wording is covered without maintaining a list: every string literal of its code (`.ts`/`.js`/`.vue`) and stylesheets (`.css`: `content:` values, custom property strings), every message of its JSON and the text of its `.svg` files, cut at placeholders and kept when it is not shared with the base locales or the built edition. The folder path (`editions/poly/`) must not appear either.
- **Assets in every encoding.** Asset files (`.svg`, `.css`, images, fonts) are matched as a whole: by content hash (copied files), as base64 and inside `data:` URIs, base64 or URL-encoded (Vite inlines small assets; SVGs also with collapsed whitespace and `'` quotes). Any other file type in an edition folder fails the check with an error, so nothing in it is skipped silently.
- **Word denylist.** `src/editions/poly/leak-words.json` lists words that must never appear in the standard build (constellation, konstellation, metamour, polycule, polyamor, kink, swinger, bdsm and the edition marker). They are matched case-insensitively at the start of a word in the build's text files and decoded `data:` URIs: `polyamor` finds "Polyamorous", while "polyfill" or "polyline" don't trip. The generated `third-party-licenses.md` is not searched: it holds other projects' license texts. The list lives in the poly folder, so it never ships in the standard build itself, and it is not used as markers.
- **Self-test.** The built edition's own markers must all be found in its build (and at least one of its own leak words, if it has a list), so a change in how strings are bundled cannot make the check pass blindly.

The poly build is checked the same way against the standard edition (`check:edition-leak --edition poly`). The landing runs the same script on its own build with `--root` (`node ../app/scripts/check-edition-leak.mjs --root .`, in CI and in `landing.Dockerfile`); its poly folder has its own `leak-words.json`, a superset of the app's (unit-tested). String literals in an edition folder are markers, so edition code uses flags rather than shared identifiers (e.g. `importer: false`, not a list of pricing row keys). The lint rule of §2.1 keeps edition folders from being imported in the first place; the leak check catches what slips through anyway.

### 2.3 Images

- The web image is built per edition with build arg `EDITION`: `scalenderplus-web` (standard) and `scalenderplus-poly-web` (poly). Its build stage runs the leak check of §2.2 on exactly the assets the image ships. The image takes its name (OCI title, `SCAL_WEB_IMAGE`) from `EDITION` and refuses to start when the deployment's `WEB_IMAGE` names the other edition ([coolify.md §3](../deployment/coolify.md#3-docker-composeyml)).
- The landing image is built per edition the same way: `scalenderplus-landing` and `scalenderplus-poly-landing` (`landing.Dockerfile`, leak check in its build stage).
- `scalenderplus-api` and `scalenderplus-worker` are shared until poly-only backend modules exist (event directory, adult add-on). Those then go into **separate assemblies** that only the edition-specific api/worker images (`scalenderplus-poly-api`, `scalenderplus-poly-worker`) reference. *Spec only; not built yet.*

## 3. Runtime branding (white-label, no rebuild)

Per deployment, without rebuilding the image (web app and backend). The landing is the exception: it is static HTML with absolute URLs, so its name, hue, URLs and legal links are build args and a white-label deployment builds its own landing image ([coolify.md §13](../deployment/coolify.md#13-landing-page)). All keys are optional; unset keys fall back to the edition defaults.

### 3.1 Web (`/config.json`)

Caddy renders `brand: { name, logoUrl, hue, supportEmail, imprintUrl, privacyUrl, termsUrl }` into `/config.json` from:

| Variable | `brand.` key | Default |
|---|---|---|
| `PUBLIC_BRAND_NAME` | `name` | edition default (standard: "sCalendarPlus"); also the installed app's name (`/manifest.webmanifest`, rendered by Caddy from the build's manifest) |
| `PUBLIC_APP_NAME` | – (manifest only) | name of the installed app on the home screen; default `PUBLIC_BRAND_NAME` |
| `PUBLIC_BRAND_LOGO_URL` | `logoUrl` | built-in logo |
| `PUBLIC_BRAND_HUE` | `hue` | `268` — OKLCH hue (0–360) of the brand palette; the app sets the browser's theme colour (`<meta name="theme-color">`) from it, the manifest keeps the edition's |
| `PUBLIC_BRAND_SUPPORT_EMAIL` | `supportEmail` | none (support link hidden) |
| `PUBLIC_BRAND_IMPRINT_URL` | `imprintUrl` | none: links lead to the built-in template page `/legal/imprint`, marked for the operator |
| `PUBLIC_BRAND_PRIVACY_URL` | `privacyUrl` | none: links lead to the built-in template page `/legal/privacy`, marked for the operator |
| `PUBLIC_BRAND_TERMS_URL` | `termsUrl` | none: links lead to the built-in template page `/legal/terms`, marked for the operator |

### 3.2 Backend

| Variable | Default | Used for |
|---|---|---|
| `Brand__ProductName` | "sCalendarPlus" | Email subjects and bodies, any product name rendered server-side (later: iCal `PRODID`, feed footer) |
| `Brand__SupportEmail` | none | Support contact in emails |
| `Brand__DiscreetMessages` | `false` | Emails and notifications without names of events, groups and people (§6.1) |

The brand of one customer on their booking pages is something else: data in the app, sold as an add-on ([plans.md](plans.md#own-branding)). It replaces the deployment's brand on those pages.

### 3.3 Identifiers that stay unbranded

Branding covers what people read. Technical identifiers that clients, other calendars or operators store and compare stay the same in every edition and deployment, deliberately:

| Identifier | Value | Why it stays |
|---|---|---|
| Problem `type` URIs | `https://scalenderplus.app/problems/{code}` | Part of the error contract ([api.md §2](../architecture/api.md#2-errors--rfc-9457-problem-details)); clients may match on them. Users see the localized `title`/`detail`, never the URI. |
| iCalendar UID domain of native events | `{id}@scalenderplus` | UIDs must never change: calendar apps de-duplicate and update subscribed events by UID, so a rename would duplicate every event. |
| Data Protection application name | `scalenderplus` | Isolates the key ring and the cookies/tokens it protects; changing it invalidates every session and protected token. |
| OpenTelemetry service names | `scalenderplus-api`, `scalenderplus-worker` | Operator-facing; dashboards and alerts key on them. |
| OpenAPI document title | `sCalendarPlus API` | The document is exported at build time and committed (`backend/openapi/v1.json`), before any deployment's `Brand__*` exists; a per-deployment title would make it drift. Developer-facing only. |

None of them reaches end users in normal use. If a tenant ever needs them branded, that is a new, versioned contract (e.g. a new problem type base), not a `Brand__*` setting.

## 4. Poly wording overlay

Poly builds merge a locale JSON overlay over the base locale messages (poly build only, so it is covered by the leak check).

| Base term | Poly term (en / de) |
|---|---|
| group | constellation / Konstellation |
| roles (owner/admin/member/viewer) | same roles; softer labels where the base wording reads corporate |

Keys, API values and permission levels are unchanged — only displayed text differs.

## 5. Feature matrix per edition

Status: **built** = on the current branch; otherwise the roadmap priority.

| Feature | Standard | Poly | Status |
|---|---|---|---|
| Per-event permissions, groups, iCal feeds, imports (core) | ✓ | ✓ | per [features.md](features.md) |
| Runtime branding (`PUBLIC_BRAND_*`, `Brand__*`) | ✓ | ✓ | built |
| Edition build + leak check | ✓ | ✓ | built |
| Cover titles ([privacy-levels.md §5](../architecture/privacy-levels.md#5-cover-titles)) | ✓ | ✓ | built (API + web) |
| Reverse trial + `GET /me/entitlements` ([plans.md](plans.md)) | ✓ | ✓ | built |
| Explicit consent at sign-up (§7.1) | – | ✓ | built |
| Poly wording overlay ("constellation") | – | ✓ | planned (ME) |
| More generous Free limits (`Plans__Free__*`, §9) | – | ✓ | configuration only |
| Discretion features (§6.1) | – | ✓ | built |
| Privacy levels 1 to 3 (end-to-end encryption, opt-in) | ✓ | ✓ | later |
| Google / Microsoft sync and import ([sync.md](../architecture/sync.md)) | ✓ | ✓ | later |
| Event directory ([event-directory.md](event-directory.md)) | – | ✓ | later |
| Adult add-on (§7.2) | – | ✓ | later |

## 6. Poly target group and use cases

Market analysis of the target group (size, willingness to pay) is the customer's responsibility, not ours.

| Use case | What the product does |
|---|---|
| **Partners** | Each person keeps their own calendar; partners get `read` on shared dates, `free_busy` on the rest. |
| **Metamours** (partners of partners) | See availability, not content: `free_busy` with a **cover title** ("Busy with Alex") instead of the real title. |
| **Constellations / overlapping groups** | One person is in several constellations; a constellation is a group, and per-event overrides decide what each one sees. |
| **Date nights** | Event shared `read` with the one partner involved, `free_busy` (with cover title) for everyone else. |
| **Overnights** | All-day or multi-day blocks visible to co-parents and nesting partners for planning, details only to the people involved. |
| **Kids' schedules** | Shared calendar with co-parents, editable by all parents; partners without parenting role get `free_busy`. |
| **Nesting partners** | Household calendar (shared flat pattern) with `edit` for both, separate from each person's dating calendar. |
| **Availability across partners** | Free/busy overlay across everyone's calendars ("when are we all free?") — builds on the availability view (M8). |

### 6.1 Discretion features (poly)

| Feature | Purpose |
|---|---|
| Neutral app name and icon option (PWA manifest) | Home screen does not reveal what the app is for. Built: `PUBLIC_APP_NAME` names the installed app only (e.g. "Calendar"); the edition's icon is a plain calendar glyph. Per deployment, not per user. |
| Discreet notification and email texts | "You have 1 new update" instead of event titles or names on lock screens and in inboxes. Built for emails, push and Telegram messages, including reminders (only the time), digests and notices about entries: `Brand__DiscreetMessages=true` for the whole deployment, because invited people have no settings yet. The list inside the app keeps the full text. Every channel that sends notifications outside the app has to use `EmailTemplate.OutsideApp`, which says no more than "You have a new notification" unless the notification has a discreet version; other emails check `BrandOptions.DiscreetMessages`. |
| Quick-hide | Built (`features.quickHide`): a header button or three quick presses of Shift show a clock, forget the loaded data and end the session, in all tabs. A reload keeps the clock; "Continue" leads to the login once the sign-out went through. |
| Session revoke | Core feature; in poly also in the card "Who can still get in?" at the top of the settings (`features.accessCheck`, `AccessCheckCard.vue`): signs out all other devices, leads to app passwords and API tokens. |
| Feed token rotation | Core feature; the same card shows how many feed links are active and leads to replacing all their addresses. |

## 7. Legal and platform obligations (poly)

### 7.1 GDPR Art. 9

Calendar entries in the poly edition reveal data about sex life and relationships — **special-category data** under GDPR Art. 9.

| Obligation | Implementation |
|---|---|
| Explicit consent (Art. 9(2)(a)) | Built: separate, unticked consent at sign-up (also before a Google or Microsoft login creates an account) naming the data category (`src/editions/poly/consent.ts`, draft wording); the api requires its version (`SignUp__ConsentVersion`, else `422 consent_required`) and stores version and time with the account (part of the data export). Withdrawn by deleting the account. Changing the text only asks new accounts; asking existing ones again is not built. |
| DPIA (Art. 35) | Draft: [poly-dpia.md](poly-dpia.md); to be completed and signed before launch by the owner on the customer side (open question). |
| Minimal sub-processors | List: [poly-dpia.md §3](poly-dpia.md#3-sub-processors). Hosting, database backups and SMTP only; no analytics, no error tracking with payloads, no third-party fonts or CDNs. |
| No LLM processing of private events | The LLM importer only reads public web pages (e.g. for the event directory); users' private events are never sent to an LLM provider. |
| Data minimisation | Privacy levels 1 to 3 as a clearly visible opt-in once built ([privacy-levels.md](../architecture/privacy-levels.md)); not the default, because lost keys mean lost data; discreet notifications (§6.1). |

### 7.2 Adult add-on

The core product and its store listings stay **a clean calendar**. Explicit content (event directory images, adult listings) is an **opt-in add-on**:

- Age verification before unlocking.
- **Web only** — never unlocked in store builds (native apps, later), not mentioned on store pages or in core marketing.
- **Separate payment provider** that accepts adult businesses; Stripe stays for the core subscription.
- Built as a poly-only module (§2.3), so it is absent from standard builds.

### 7.3 App stores

- Store builds (native apps, later) are built without the adult add-on; app store review guidelines restrict sexual content, and store listings describe a calendar for relationships and communities.
- In-app digital purchases in store apps are subject to store billing rules; keeping the adult add-on web-only also keeps it out of store billing.
- The neutral name/icon option (§6.1) must still match the store listing's declared app; check current guidelines before submission.

## 8. Positioning

The standard edition remains the primary product ([vision.md](vision.md)); the poly edition is a customer edition on the same engine. Features are built in the shared core when both audiences benefit (cover titles, privacy levels, sync) and as poly modules only when they don't.

## 9. Plan defaults per edition

Both editions use the plans and reverse trial of [plans.md](plans.md). The poly deployment overrides Free limits via `Plans__Free__*` ([plans.md §Per-edition defaults](plans.md#per-edition-defaults)).
