# iCal Feeds and CalDAV

Native calendar apps are first-class clients. **Phase 1 (MVP, M4):** read-only personalised iCalendar subscription feeds. **Phase 2 (M8):** CalDAV, read-only first, then read/write with per-event ACL enforcement.

Which clients support what, real-time updates and Google/Microsoft API sync: [sync.md](sync.md).

## 1. iCal subscription feeds (MVP)

Status: **built** (M4) — `Application/Feeds` (`FeedService`, `FeedRenderer`, `VTimeZoneBuilder`, `FeedTokenService`), share links in `Application/Calendars/ShareLinkService`, endpoints in `Api/Feeds` and `Api/Calendars/ShareLinkEndpoints`; management API in [api.md "Feeds"](api.md#feeds-implemented-m4); web UI in §1.6.

### 1.1 Feed types

| Feed | URL | Content |
|---|---|---|
| Single calendar | `/ical/v1/{token}.ics` (token scope = `calendar`) | Events of one calendar as the token owner sees them (the engine decides per event, so events shared with the owner through overrides of that calendar appear even if their calendar level dropped to `none`). |
| Aggregated | `/ical/v1/{token}.ics` (scope = `aggregate`) | Every calendar the user sees and has not hidden (`user_calendar_prefs.hidden`), plus "Shared with me". One subscription for everything — the default we recommend in the UI. |
| Shared with me | scope = `shared_with_me` | Only events shared via `user`/`group` overrides from calendars the user cannot otherwise see (rule 7). |
| Share link (anonymous) | `/ical/v1/s/{linkToken}.ics` | The calendar as the `anonymous` principal with the link's level (`free_busy` or `read`) as ceiling (permissions.md §3): `anonymous`/`everyone` overrides only restrict, so `everyone → read` on a `free_busy` link stays busy and `anonymous → none` hides the event. |

- Token = 32 random bytes, base64url (43 chars), generated with `RandomNumberGenerator`. Stored as SHA-256 hash (`feed_tokens.token_hash`, `share_links.token_hash`, unique); the URL is returned **once**, by create and rotate, never by lists or reads. The token *is* the credential, so: HTTPS only, never logged — redaction applies to app logs **and** to the proxy's access logs: the api masks everything from an `ical` path segment on in log messages, structured properties, request scopes and trace spans (`Infrastructure/Hosting/SecretRedaction`, a decorator of the logger factory, so every provider is covered) — in any case, with percent-encoded letters (`/%69%63%61%6C/`) and with `\`, `%2F` or `%5C` as separators, since logs may keep the raw spelling a client sent, and Caddy masks the request URI and Referer the same way (`deploy/caddy/web.Caddyfile`, checked by `deploy/caddy/test-log-redaction.sh` in CI). `Referrer-Policy: same-origin` is set; rotate/revoke in UI, `last_used_at` shown (written at most every 15 minutes, not on every poll).
- **Rotation** replaces the secret, keeps the settings, and the old URL answers 404 immediately. `POST /feed-tokens/rotate-all` rotates all of a user's links and returns every new URL once. A **password reset** may rotate them all too (`rotateFeedTokens: true` in `POST /auth/reset-password`, opt-in, offered by the reset page): the request has no session, so the new secrets are not shown — the links keep their settings, are marked `needsNewLink` and get a new URL when the user rotates them. ("Sign out everywhere" will offer the same with sessions, v1.)
- Also offered as `webcal://` link (`webcalUrl` in the create/rotate response) and QR code (for phone setup) in the UI.
- Revoked, unknown, malformed or expired token (and a link whose calendar is gone) → `404` (no oracle). Token of a user in deletion grace (`users.deleted_at`) → `410 Gone` (clients stop polling sooner). Both are short `text/plain` bodies, not problem details: calendar apps cannot use them, and a problem's `instance` would echo the secret path.
- Feeds are evaluated **as the token owner**: the permission engine runs per event exactly as for the API (`EventQueryService.FeedAsync`, the same choke point). A user removed from a group stops seeing those events at the next poll.
- Limits: 50 active feed links per user and 20 active share links per calendar (`Feeds__MaxTokensPerUser`, `Feeds__MaxShareLinksPerCalendar`; beyond → `409 conflict`).
- A **single-calendar link whose owner lost access** to the calendar keeps answering `200` (named after the product, with the events still shared with the owner through overrides — possibly none), not `404`: the link stays valid and fills again if access returns, and since the ETag is the hash of the body (§1.4), polling an empty feed reveals nothing about the calendar's activity. Revoking the link is the way to end it; a 404 that depended on whether shared events exist would be an oracle of its own.

### 1.2 Content rules

- `VCALENDAR` with `PRODID:-//sCalenderPlus//EN`, `VERSION:2.0`, `CALSCALE:GREGORIAN`, `METHOD:PUBLISH`, `X-WR-CALNAME` (single-calendar and share-link feeds: the calendar name — the product name once the token owner no longer sees the calendar, whose events shared with them still come; aggregate: `Brand__ProductName`; shared with me: "Shared with me" / "Mit mir geteilt"), `X-WR-TIMEZONE` (the user's zone; share links: the calendar's default zone), `REFRESH-INTERVAL;VALUE=DURATION:PT1H` and `X-PUBLISHED-TTL:PT1H` (hint only; Google ignores it and polls ~every 8–24 h — documented in the UI help). `PRODID` is a technical identifier and stays unbranded in every edition, like the UID domain ([editions.md §3.3](../product/editions.md#33-identifiers-that-stay-unbranded)); user-visible texts (calendar name of the aggregate feed, footer) use `Brand__ProductName`.
- Window: events overlapping `[start of today − include_past_days (default 90, 0–365) in the user's zone, +∞)`; recurring series are emitted **as RRULE + RDATE + EXDATE + one `RECURRENCE-ID` VEVENT per modified occurrence** (not expanded) so the file stays small; cancelled occurrences are EXDATEs. Hard cap 5,000 VEVENTs per feed (`Feeds__MaxEvents`; exceptions count), the events ending latest kept — oldest past events dropped first.
- `UID`: single-calendar and share-link feeds emit the stored UID for `read` and above; aggregated / shared-with-me feeds and all `free_busy` VEVENTs emit `{eventId}@scalenderplus` (stored UIDs are only unique per calendar and imported ones may carry text). This UID is **not opaque**: it is the event id, which the API also returns to `free_busy` viewers (window and event reads), so a busy viewer can correlate a feed entry with the API's busy block and follow it across edits and polls — by design, it reveals no field busy viewers cannot see anyway. What it hides is the stored UID (an import's text, e.g. `therapy-42@clinic.example`).
- `RELATED-TO` (the series a split series came from) only when that series is in the same document with its full content, as the UID it is written with there (the stored UID in single-calendar feeds, `{eventId}@scalenderplus` in the others); otherwise it is left out — a target outside the feed, busy-only or in another calendar would leak its stored UID or point at something the viewer cannot see.
- **No value starts a line**: the writer drops CR, LF and every other control character (C0 but TAB, DEL, C1 incl. NEL) and U+2028/U+2029 from every content line, whatever property writes it (`URL`, `UID`, `RRULE`, `CATEGORIES`, …), and quotes `TZID` parameter values containing `;`, `:` or `,` — stored rows that predate validation, and imports, cannot inject properties or components. The api already refuses event URLs with whitespace or control characters and stores them normalized (`Uri.AbsoluteUri`, http/https only).
- `SEQUENCE`, `DTSTAMP` and `LAST-MODIFIED` (= `updated_at`; exceptions: their own), `CREATED`, `STATUS`, `TRANSP`, `URL`, `CATEGORIES`, `RELATED-TO` (split series), times as `TZID` wall clock (all-day: `VALUE=DATE`, end exclusive).
- `VTIMEZONE` components generated for every TZID used (`VTimeZoneBuilder`, from the bundled NodaTime tzdb): one observance per transition from the zone interval of the earliest emitted time up to last year, then — if the zone has the same two yearly transitions for four years — yearly `RRULE` observances (`FREQ=YEARLY;BYMONTH=…;BYDAY=…`, valid for infinite series), otherwise the explicit transitions of the next twelve years; zones without transitions get one `STANDARD`. No `RDATE` lists: ical.js reads only their first value and ignores `DTSTART` next to them. Most clients use their own database for IANA ids anyway; the component must still agree with ours (tested, §1.5).
- `VALARM`s: **not** included (subscribed feeds with alarms are annoying and alarms are per-user anyway). "Include my reminders" per feed token follows with reminders (v1).
- `ATTENDEE`/`ORGANIZER` omitted in subscription feeds (prevents native apps from sending iTIP replies to our feed); RSVP happens via link in the description.
- Serialization is our own small writer (`IcsWriter`: escaping, 75-octet folding without splitting UTF-8 sequences, CRLF) rather than Ical.Net's object model: deterministic output for golden files and no second date/zone model in the request path. Ical.Net is used in the tests to re-parse the output (§1.5).

### 1.3 Permission projection and access labels

| Effective level | VEVENT output |
|---|---|
| `none` | Omitted. |
| `free_busy` | `SUMMARY:<coverTitle>` if the event (or the occurrence) has a cover title ([privacy-levels.md §5](privacy-levels.md#5-cover-titles)), else `<busy label>` ("Busy" / "Beschäftigt"), `CLASS:CONFIDENTIAL`, `TRANSP:OPAQUE`, only DTSTART/DTEND/RRULE/RDATE/EXDATE/RECURRENCE-ID, the UID `{eventId}@scalenderplus` (never the stored one; see §1.2) and `DTSTAMP` = creation (edits of hidden fields leave no trace) kept. Exceptions stripped identically: only those that change what busy viewers see get a VEVENT (moved, or another cover title); transparent occurrences become EXDATEs, exceptions that only change hidden fields disappear. Transparent events omitted — a transparent series entirely, even if single occurrences are opaque (the API window shows those; the feed errs on hiding). No access label, no `X-SCALENDERPLUS-*`, no `SEQUENCE`/`STATUS`/`LAST-MODIFIED`. |
| `read` | Full content + **read-only label**. |
| `edit` / `manage` | Full content + **editable label**. |

Label settings per feed token (`label_mode`):

| Mode | read-only example | editable example |
|---|---|---|
| `prefix_emoji` **(default)** | `🔒 Board meeting` | `Board meeting` (unmarked) |
| `prefix_emoji_both` | `🔒 Board meeting` | `✏️ Training` |
| `suffix_text` | `Board meeting [read-only]` / `[schreibgeschützt]` | `Training [editable]` / `[bearbeitbar]` |
| `description_only` | title unchanged | title unchanged |
| `none` | no title marker, no footer | |

Defaults rationale: in most shared calendars the majority of events a member sees are read-only *or* editable depending on role; marking only read-only events keeps titles clean for owners (who can edit everything) while warning members before they try. Custom texts for Pro users follow with billing (a `label_texts` column then).

**Description footer** (all modes except `none`), appended after a separator, localized to the token owner's locale (en, de):

```text
—
🔒 Read-only for you · View in sCalenderPlus: https://app.example.com/e/0192f…
```

or

```text
—
✏️ You can edit this event: https://app.example.com/e/0192f…/edit
```

(`sCalenderPlus` is `Brand__ProductName`, the links start with `App__PublicBaseUrl`; the web app's `/e/{id}` routes are described in §1.6.)

Machine-readable: `X-SCALENDERPLUS-ACCESS:read|edit|manage` and `X-SCALENDERPLUS-EVENT-ID:<uuid>` on every non-busy VEVENT of personal feeds.

**Share-link feeds** carry no access labels, footer or `X-SCALENDERPLUS-*` properties (their holders have no account to edit with); texts in the link creator's locale.

Note: native apps let users edit subscribed events locally only in a few cases (they're generally read-only in subscriptions); local changes are never synced back via iCal. The labels mainly tell users *where* they can edit (our app, later CalDAV).

### 1.4 Caching, ETags and performance

- **Token check first**: every request resolves and validates the token (well-formed, known, not revoked/expired, owner not deleted) before ETag or cache lookup — a revoked token never reaches a cached render.
- **State** (internal, never sent) = SHA-256 (16 bytes, base64url) of: max(`calendar_changes.seq`) per included calendar, each included calendar's `acl_version` and row version (name, settings), for "Shared with me" the latest `calendar_changes.seq` of the events whose overrides name the user or their groups (index `(event_id, seq)`), the ids of the calendars the user sees and the id, `acl_version` and row version of the calendars of those shared events the user does not see (found through the sync log), user `acl_version`, `acl_version` of the user's groups, the token settings (scope, label mode, past days), the owner's locale, zone and plan, the window's first day (date bucket), `Brand__ProductName`, `App__PublicBaseUrl` and the feed format version (`FeedRenderer.FormatVersion`). Share-link feeds: link id and level, the calendar's state, locale, zone and date bucket. Computed by a handful of small queries that load no event rows (token, owner, memberships, visible calendars and their grants, hidden prefs, group versions, sync-log maxima). The state changes on *any* change that could affect the render — including ones the viewer cannot see — so it is only the cache key; an input it missed (e.g. a shared event whose sync-log rows were trimmed after 90 days) costs at most one cache duration (10 min) of stale answers: after that the feed is rendered and its ETag is the body's again.
- **ETag** = `W/"<hash>"` of the **rendered body** (SHA-256, 16 bytes, base64url; weak because the api compresses). An edit of fields a busy viewer cannot see, or activity in a calendar an ex-member's link still names, changes the state but not the body, so the viewer's ETag — and `Last-Modified` — stay the same (tested). The body hash is deterministic, so replicas agree on it.
- `If-None-Match` (weak comparison, `*` too): a render cached under token + state whose body ETag matches → `304` without loading events (tested with an EF command interceptor); after a state change (or eviction) the feed is rendered again and a body equal to the client's still answers `304`.
- `Last-Modified` = since when this replica has served the current body: the token's last body ETag and its time are kept in the cache for 7 days (a few bytes, high priority), so a re-render with an unchanged body keeps it; when that entry is gone it restarts at the render time (never earlier). `If-Modified-Since` (only without `If-None-Match`) answers `304` when it is at or after `Last-Modified`.
- Rendered feeds are cached in-process (`FeedCache`, a dedicated `MemoryCache` keyed by token hash + state, absolute 10 min, size-limited by body bytes, `Feeds__CacheSizeMegabytes` default 64) to absorb burst polling. Optional distributed output cache later.
- `Cache-Control: private, max-age=300`. Content-Type `text/calendar; charset=utf-8`. gzip/brotli compression by the api for `text/calendar` only (JSON responses stay uncompressed: BREACH) and by Caddy (`encode zstd gzip`).
- **Revocation latency** (documented in UI): server side immediate; a client may keep showing stale data until its next poll (Apple ~15 min–1 h, Google up to 24 h). Removing access cannot recall data already synced — the UI says so when restricting an event that feeds have already delivered.
- Rate limits (excess → `429 rate_limited` with `Retry-After`):
  - 60 requests/hour **per feed token** (token bucket: burst 10, one token per minute; `RateLimiting__Feed__*`), partitioned by `u:`/`s:` (personal / share link) and the SHA-256 of the `{token}` route value — not the raw path, so every spelling of a URL (case of `/ical/v1/` and `.ics`, a trailing slash) shares one bucket; unknown tokens get buckets too.
  - 600 requests/hour **per client IP** over all feed requests (fixed window; IPv6 grouped by /64; `RateLimiting__FeedPerClient__PermitLimit`/`__Window`), part of the global limiter: it throttles guessing with ever new tokens, which the per-token buckets cannot. The address is the one after the trusted forwarded headers (`ReverseProxy__*`), as for the auth limits. A household or office behind one address polling many feeds stays far below it.
- Metrics: feed requests, 304 ratio, render time, events per feed (from the ASP.NET Core and Npgsql instrumentation; dedicated feed metrics later).

### 1.5 Golden-file tests

The repo has no Verify, so golden files are committed `.ics` fixtures (`backend/tests/SCalenderPlus.Application.Tests/Feeds/Golden`, CRLF kept by `.gitattributes`), compared byte for byte by `FeedGoldenTests` (`SCAL_UPDATE_GOLDEN=1` rewrites them for review): busy in en/de (cover titles, stripped exceptions, opaque UIDs), read in en/de, edit/manage, every label mode (suffix text in en and de), multi-calendar UIDs, share links and time zones (northern and southern DST, half-hour offsets, UTC, an irregular zone, a long-running series). A sidecar `*.instants.json` lists the UTC instants of every timed VEVENT and the first occurrences of every series by the bundled tzdb.

Cross-parser validation (CI fails on unparsable or inconsistent output):

- **Ical.Net** (`CrossParserTests`): every golden file parses with the same events, times and texts; every generated `VTIMEZONE`, evaluated by Ical.Net's recurrence engine, reproduces exactly the tzdb transitions 2023–2035 for Berlin, New York, Sydney, Kolkata, Casablanca, São Paulo, Chatham and UTC. (Ical.Net 5.2 decodes an escaped backslash before `n` as a newline; the fixtures avoid that sequence, ical.js decodes it correctly.)
- **ical.js** in Vitest (`frontend/packages/api-client/src/__tests__/icalGolden.spec.ts`): parses every golden file, checks line length and the absence of `ATTENDEE`/`ORGANIZER`/`VALARM`, resolves every TZID through the file's own VTIMEZONEs (ical.js has no zone database) to the sidecar's instants, and expands every series to the same occurrences across DST. The frontend CI job also runs when the golden files change.
- End to end (`IntegrationTests/Feeds`): projection per level through HTTP, scopes, hidden calendars, Shared with me, ETag/304 without event query, ETag changes on override and event changes, an unchanged busy ETag and `Last-Modified` after a hidden edit, revocation over a cached render, share-link ceilings, line-break injection through stored rows, rate limits (per token across URL spellings, per client IP) and log capture (incl. percent-encoded and backslash spellings).

### 1.6 Web UI

Built in `frontend/app` (`components/feeds`, `views/settings/FeedsView.vue`, `composables/feeds.ts`, `composables/eventLink.ts`, en/de under `feeds`, `shareLinks`, `eventLink`):

- **Settings → Calendar feeds** (`/settings/feeds`): the user's links (name or what it shows — all calendars, one calendar, shared with me —, label mode, past days, last used, created); never a secret. "New link" chooses the scope (aggregate preselected as the recommendation), the calendar for `calendar`, the label mode (with an example per mode), an optional name and how far back (0/30/90/365 days). "New address" (rotate) and "Revoke" ask first and repeat the recall caveat of the calendar apps guide; "Replace all addresses" (rotate-all) lists every new address once. Links with `needsNewLink` (after a password reset with rotation) show a warning and a "Get new address" button that rotates without asking (the old address is dead already).
- **Shown once**: create and rotate open the address in a dialog — the https URL with a copy button, an "Open in calendar app" `webcal://` link and a QR code drawn locally (`QrCode.vue`). The QR code encodes the `webcal://` URL: phone cameras hand that scheme to the calendar app's subscribe flow, while an https `.ics` link would only download a one-time import. Closing the dialog drops the secret; the list query never contains it.
- **Per calendar**: "Subscribe in calendar app" in the sidebar menu of each calendar and as a "Calendar apps" card in calendar settings. Without a calendar link for it, it creates one (defaults); with one — whose address cannot be shown again — it offers a new address for the newest such link (rotate) or another link. Both link to `/help/calendar-apps`.
- **Share links** (calendar settings, `manage` only): list (level, expiry or expired, last used), create (busy times only / events with details, optional label, expiry never/7/30/90/365 days; address shown once like above), revoke with the recall caveat. Unverified users see why they cannot create one (`email_not_verified` is also mapped from the api); frozen calendars allow revoking only.
- **Event links** `/e/{id}` and `/e/{id}/edit` (signed-in routes; signed-out visitors log in first and come back): load `GET /events/{id}` and replace themselves with `/calendar?date=…` at the event's start in the user's zone (a series that started before today opens at today); the calendar opens the details dialog, or the edit dialog for `/edit` when the user may edit (otherwise the details). `404`/`403` show "Event not available" with a link to the calendar.
- **Password reset**: the reset page has an opt-in "Also rotate my calendar feed links" (`rotateFeedTokens: true`) and, after it, says where to get the new addresses.

## 2. ICS import

- **MVP (implemented, M4):** one-time upload (`.ics` file, ≤ 5 MB, ≤ 5,000 VEVENTs) into a calendar with `Lc ≥ contribute`; uploader becomes creator; recurrence/exceptions/VTIMEZONE preserved; preview with counts before commit — migration path from Google/Outlook. As built (`Application/Import`, api.md "ICS upload"):
  - **Reading**: an in-house reader (`IcsReader`, the counterpart of `IcsWriter`; data-model.md §9 explains why not Ical.Net — the importer needs raw RRULE text for `Core/Recurrence` and raw TZIDs, and must stay bounded on hostile input): unfolding (CRLF or LF), quoted parameters, TEXT unescaping, balanced components, nesting ≤ 10, the VEVENT count checked while reading (`422 ics_too_many_events`); planning has a 10-second budget (`422 ics_too_complex`: each series is bounded, but 5,000 `COUNT=5000` series would cost about half a minute); anything else that is not an iCalendar object is `422 ics_invalid`. Ical.Net stays a test dependency: the import tests cross-check the fixtures with it.
  - **Mapping** (`IcsImportPlanner`, pure): one item per UID — a single event or a series master with `RRULE` (the supported subset, data-model.md §9), `RDATE`/`EXDATE` (several lines, comma lists, other TZIDs, capped at 100/1,000) and its `RECURRENCE-ID` overrides as `event_exceptions` (moved times, own title/description/location/status/transparency; values equal to the series inherit; `STATUS:CANCELLED` overrides as cancelled occurrences). An override is a complete VEVENT, so a missing DESCRIPTION/LOCATION removes it for that occurrence. Overrides of occurrences the series does not have, `RANGE=THISANDFUTURE` and timed ↔ all-day switches are skipped with a warning; overrides without their series in the file become single events with a UID of their own.
  - **Time zones** (`IcsTimeZones`): IANA ids; Windows names (`W. Europe Standard Time`, CLDR mapping in NodaTime) and Windows display names (`(UTC+01:00) Amsterdam, Berlin, …`, matched by city) from Outlook/Exchange; path-prefixed ids (`/mozilla.org/…/Europe/Berlin`); `X-LIC-LOCATION` of the VTIMEZONE. The VTIMEZONE's own rules are never used (tzdb is authoritative). Floating times and unknown TZIDs are read in the file's `X-WR-TIMEZONE`, else the calendar's zone (warned). UTC times of single events are stored in that zone (same instant); UTC series keep `UTC` so their occurrences keep their instant (RFC 5545). DST gaps shift forward as for every event (warned).
  - **Limits and lenience**: values beyond the event limits are truncated (title 500, description 20,000, location 1,000, 20 categories) and invalid URLs dropped — warned, not refused; events that cannot be represented are skipped with a reason (`start_missing`, `time_invalid`, `recurrence_not_supported` — a sub-daily rule, BYHOUR, two RRULEs —, `recurrence_invalid`, `cancelled` single events).
  - **Dedupe**: by UID among the calendar's live events (a deleted event's UID is free again) and within the file; duplicates are left out, existing events are **not updated** (one-time import, not a sync). Missing or unusable UIDs (spaces, commas, > 255 characters) get a stable generated one (`ics-{sha256…}@import.scalenderplus` of the original UID or of the event's start/end/title/rule), so a re-upload of the same file creates 0 duplicates.
  - **Privacy**: imports never set permission overrides (the calendar's defaults apply, like llm-import.md §9); `CLASS:PRIVATE`/`CONFIDENTIAL` events are imported but flagged (`private_event`) in the preview so the uploader can restrict them afterwards. No plan limit applies (plans count calendars, groups, members and overrides, not events). Verified email required (features.md: imports).
  - **Commit**: the same file is sent again with `dryRun=false`; in one transaction under the calendar's advisory lock (the UID check of event creation) the UIDs are checked again and the events inserted through `EventWriter` (one `calendar_changes` upsert each). Audit: one `calendar.ics_imported` record on the calendar with the totals (not one per event).
  - Fixtures: `backend/tests/SCalenderPlus.Application.Tests/Import/Fixtures/` (a Google Calendar export with a weekly series across DST, EXDATEs, a moved, a renamed and a cancelled occurrence, all-day single/multi-day/yearly events with an override, a UTC event, another zone, a COUNT series marked private, a cancelled event, an untitled one; an Outlook export with Windows zone names).
- **v1 (implemented): ICS subscriptions** (`Application/Subscriptions`, api.md "ICS subscriptions"). A calendar subscribes to an external `.ics` URL (level `manage`, verified email); the worker imports it and keeps the events up to date.
  - **Scheduling**: the worker looks for due subscriptions every minute (`Subscriptions__TickInterval`) and queues one `ics.sync` job each (dedupe key per subscription, safe with several workers). The interval is the subscription's, or the plan's minimum when that is longer, plus up to 5 % so subscriptions do not stay in step.
  - **Fetching** (`Infrastructure/Net/CalendarFetcher`): public addresses only, checked on the address the socket connects to (`PublicHttpHandler`: no DNS rebinding), ports 80 and 443, at most 3 redirects and none from https to http, 5 MB after decompression, 30 seconds. `ETag`/`Last-Modified` are sent back. `Outbound__AllowPrivateNetworks=true` lets self-hosted instances reach their own network, on any port; every calendar manager can then reach it too.
  - **Reading** is the upload's (`IcsReader`, `IcsImportPlanner`): same limits, time zones and warnings.
  - **Comparing** (`IcsSyncPlanner`, pure): events match by UID within the subscription. New ones are created, changed ones updated in every field an import sets (color, permission overrides and creator stay), `STATUS:CANCELLED` cancels. A UID the calendar has from elsewhere is left out. An event that has not ended and is missing is cancelled after **2 runs in a row**; it is confirmed again when it returns. Ended events stay.
  - **Local changes win**: an imported event that is edited, moved or deleted in the app (`locally_modified_at`) no longer follows the subscription, as a whole and not field by field.
  - **Failures** never touch events. They are shown as `lastError`, double the interval (at most a day) and pause the subscription after 5 in a row and 3 days without success. It pauses at once when whoever added it can no longer manage the calendar; whoever resumes it takes over as creator. Frozen calendars are skipped without counting as a failure.
  - **Privacy**: the URL is often a secret. The api returns only its host, and it is not logged, traced or audited. It is stored in clear text, since the worker needs it. Links of this app itself are refused (they would import in circles).
  - **Removing** a subscription deletes its events, except those changed locally; `keepEvents=true` keeps all as ordinary events.

## 3. CalDAV server

### 3.1 Scope

A minimal, interoperable subset of RFC 4918 (WebDAV), 4791 (CalDAV) and 6578 (sync) in the API under `/dav/` (`Api/CalDav` for HTTP and XML, `Application/CalDav/CalDavService` for everything else). No maintained .NET CalDAV server library exists; the subset is small and our storage already mirrors iCalendar.

| Feature | |
|---|---|
| Discovery: `/.well-known/caldav` (301 to `/dav/`), `current-user-principal`, `calendar-home-set` | ✓ |
| `PROPFIND` (depth `infinity` is answered like `1`), `getctag`, `getetag`, `current-user-privilege-set` | ✓ |
| `REPORT calendar-query` | `VEVENT` with a time range and/or a UID; other filters `403 supported-filter`. `expand` is ignored: the client gets the series |
| `REPORT calendar-multiget`, `sync-collection` | ✓ (`limit` smaller than the result: `403 number-of-matches-within-limits`) |
| `GET`, `HEAD`, `PUT`, `DELETE` with `If-Match` / `If-None-Match: *`, `MOVE` between calendars | ✓ |
| `PROPPATCH` | answered, every property refused: names and colors are managed in the web app |
| `MKCALENDAR`, `ACL`, `LOCK`, scheduling (RFC 6638), VTODO, attachments | ✗ |

**Sign-in:** HTTP Basic with the account's email address and an **app password** (`app_passwords`, [api.md](api.md#app-passwords)): 24 random characters, stored as a SHA-256 hash, one per device. The scheme is bound to `/dav`: the session cookie and the account password don't work there, an app password works nowhere else. A password reset revokes all of them. Requests are limited per client IP (`RateLimiting__CalDav__*`, default 1200 per minute).

### 3.2 Resource mapping

- `/dav/calendars/{userId}/{calendarId}/` per calendar the user sees and hasn't hidden, plus `…/shared/` ("Shared with me", only while it has events). Paths of other users are `404`.
- One resource per event with its exceptions. The name is `{eventId}.ics`, or what the client chose on `PUT` (`caldav_resources`).
- The content is **the feeds' projection** (`FeedRenderer.RenderObject`): busy events without details, a "read-only" footer in the description of events the user can't edit. Events they can edit carry no marker, because clients send the text back when they save.
- `getetag` is the hash of that content, so a permission change gives a new ETag and the client fetches again. `PUT` returns no ETag: what we store isn't byte for byte what was sent (RFC 4791 §5.3.4).
- `sync-collection` reads `calendar_changes`. The token carries the last sequence number, its time and a hash of the user's access; if the access changed, everything visible is reported again and everything that may have been visible as removed. Tokens expire after 60 days (`403 valid-sync-token`: the client starts over). The last two minutes are always repeated, because sequence numbers of concurrent transactions don't commit in order. "Shared with me" has no `sync-collection`, only a ctag.

### 3.3 Writing

| Request | Rule | Response |
|---|---|---|
| Listing, `REPORT` | Events with level `none` are never listed; `GET` is `404`. | |
| `current-user-privilege-set` of a calendar | `read`; from `contribute` also `write-content`, `bind`, `unbind`; from `edit` also `write` | |
| `current-user-privilege-set` of an event | `read`; `write-content` and `unbind` if the user may edit it | |
| `PUT` of a new event | needs `contribute`; the user becomes its creator | `201` / `403 need-privileges` |
| `PUT`, `DELETE` of an event without `edit` | refused, also if unchanged | `403 need-privileges` |
| Stale `If-Match`, or `If-None-Match: *` on an existing name | refused | `412` |
| A UID the calendar already has, under another name | refused | `403 no-uid-conflict` |
| Not one usable `VEVENT` series, or over the limits (1 MB) | refused | `403 valid-calendar-object-resource` / `max-resource-size` |
| `MOVE` | the rules of moving an event in the web app | `201` |
| Calendar of an owner on the Free plan | read-only ([plans.md](../product/plans.md)) | `403 need-privileges` |

`PUT` changes only what differs, so event permissions, categories of the web app and other data CalDAV doesn't know stay. Reminders (`VALARM`) belong to the user who set them (`event_alarms`); others never see them. Attendees are not stored: invitations are managed in the web app only.

Some clients ignore privileges and let the user edit locally; our `403` makes them revert or show a sync error.

### 3.4 Testing

`CalDavServerTests` covers discovery, sign-in, writes, permissions and sync over HTTP. Checked by hand with the Python `caldav` library (3.7). **Not yet checked with Apple Calendar, Thunderbird and DAVx⁵ on real devices.**

## 4. CalDAV client

Users connect an account on another CalDAV server (Zoho, iCloud, Fastmail, Nextcloud, …) and link its calendars with calendars here ([api.md](api.md#connected-caldav-accounts), Settings → Calendar feeds). Google and Outlook are not covered: they don't offer CalDAV with a password.

### 4.1 Connecting

- `Application/CalDav/CalDavClient` finds the calendars from any address: server, principal, home or one calendar. It uses only what every server has: ctag, ETag listing, `calendar-multiget` with single `GET`s as fallback. No `sync-collection`.
- `Infrastructure/Net/DavTransport`: https on ports 443 and 8443, public addresses only (as in §2), bounded answers. A redirect or a listed address gets the password only on the same host, below it, or within iCloud's domain. `Outbound__AllowPrivateNetworks` lifts the network limits, e.g. for a Nextcloud in the same network.
- The password is encrypted with the shared Data Protection key ring and never returned, logged or audited. After three refused sign-ins in a row (`needsReconnect`) the account waits for a new password.

| Mode | |
|---|---|
| `two_way` | Changes go both ways. Not on the Free plan of the calendar's owner (then as `pull_only`, with a notice) |
| `pull_only` | Remote changes arrive, nothing is sent |
| `live_only` | Never copied: `IRemoteCalendars` asks the server on demand, for booking pages. A database check keeps these links without a local calendar |

### 4.2 When it runs

The worker looks every `CalDavClient__TickInterval` (20 s) for links that are due (every `CalDavClient__Interval`, 10 min) or whose calendar changed here, at most every 30 s per link. A run lists the remote calendar only if its ctag changed, and every 6 hours regardless. Failures double the interval, up to a day. It acts as the user who connected the account and stops when they can no longer manage the calendar.

### 4.3 Rules

Per event, `caldav_linked_events.base` keeps the last common state as our own rendering. What differs from it was changed, so neither an echo nor a server that rewrites events causes writes.

| Situation | Result |
|---|---|
| Changed on one side | taken over on the other |
| Changed on both sides | merged by property; the same property: ours wins. Start, end and recurrence count as one property, changed occurrences are taken over together |
| Changed on one side, deleted on the other | the change wins |
| The first sync finds the same UID on both sides | joined, the remote version counts |
| More than 10 events and more than half of the calendar disappear remotely | nothing is deleted until the user confirms |
| Event with permissions of its own | not sent, and removed there if it got them later, unless `sendRestricted`. Events that came from there keep syncing |
| Event the user who connected the account can't edit or see | left alone |
| Event we can't represent (unsupported rule, no `VEVENT`) | skipped and counted, tried again when it changes |

`IcsMerge` writes a change into the remote text and leaves everything we don't store as it was: attendees, alarms, conference links, `X-` properties. Writes use `If-Match`; a conflict is resolved in the next run. Reminders are not synced.

**Permissions end at the border:** whoever sees the calendar on the other server sees every event sent to it. The dialog says so.

Limits: 10,000 events per calendar, 200 writes per run (the rest follows a minute later), 10 accounts per user, 50 links per account.

### 4.4 Testing

`CalDavSyncTests`, `CalDavConnectionTests` and `RemoteCalendarsTests` run against our own server in a second host, `IcsMergeTests` covers the merge. Checked by hand with Radicale 3.9. **Not yet checked with a real Zoho, iCloud, Fastmail or Nextcloud account.**
