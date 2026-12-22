# Data Model

PostgreSQL 17, EF Core migrations, `snake_case` naming. All primary keys are UUIDv7 (`uuid`). All instants are `timestamptz` (UTC). Every mutable table has `created_at`, `updated_at` and an optimistic concurrency token (Postgres `xmin` mapped as row version). Soft delete only where noted (`deleted_at`). The EF Core migration history lives in `__ef_migrations_history`; migrations are applied by the `migrate` command under a Postgres advisory lock (see [coolify.md §7](../deployment/coolify.md#7-migrations)).

## 1. Entity overview

```text
users ─┬─< group_members >─ groups ─?─ organizations
       │                       │
       │         owner (user|group)
       │                       ▼
       ├────────────────── calendars ──< calendar_grants
       │                       │──< share_links
       │                       │──< web_import_sources ──< web_import_runs, web_import_items, web_import_candidates, web_import_approvers
       │                       ▼
       └── creator ──────── events ──< event_overrides
                               │──< event_exceptions (recurrence instances)
                               │──< event_attendees
                               │──< event_revisions
                               │──< event_reminders (per user)
users ──< feed_tokens, api_tokens, user_calendar_prefs, user_event_filters, telegram_links, notifications, notification_preferences, push_subscriptions, passkeys (Identity)
subscriptions, plan_limits, audit_events, calendar_changes, jobs, webhooks, webhook_deliveries
```

## 2. Identity and groups

### `users` (extends ASP.NET Identity `IdentityUser<Guid>`)

| Column | Type | Notes |
|---|---|---|
| id | uuid PK | UUIDv7, assigned by the api |
| email, normalized_email | text | unique on normalized (`ix_users_normalized_email`) |
| user_name, normalized_user_name | text | Identity requires them; always equal to the email (login is by email) |
| display_name | text | ≤ 100 |
| locale | text | `en`, `de` |
| time_zone | text | IANA id, validated against tzdb |
| week_start | smallint | 1=Mon … 7=Sun (NodaTime `IsoDayOfWeek`) |
| time_format | text | `auto` (as usual for the locale, default), `12h`, `24h` |
| acl_version | bigint | bumped on membership/role change and on grants/overrides naming the user (permission caches) |
| created_at, updated_at | timestamptz | maintained by the user store |
| deleted_at | timestamptz null | deletion requested (14-day grace period; feeds answer 410); the `account.purge` job deletes the row after it (api.md "Account deletion") |
| consent_version, consented_at | text ≤ 50 null, timestamptz null | explicit consent given at sign-up ([editions.md §7.1](../product/editions.md#71-gdpr-art-9)); null when none was asked |
| is_admin | boolean | admin of the instance; only the command `admin grant` sets it |
| suspended_at, suspension_reason | timestamptz null, text null | suspended by an admin: no sign-in, feeds, share links and booking pages answer 404 |
| trial_reminder_sent_at | timestamptz null | when the trial-end email was queued; set at most once per account |
| email_confirmed, password_hash, security_stamp, concurrency_stamp, lockout_end, lockout_enabled, access_failed_count, two_factor_enabled, phone_number, phone_number_confirmed | | ASP.NET Core Identity columns; `concurrency_stamp` changes on every update |

Identity tables `user_claims`, `user_logins`, `user_tokens` (TOTP authenticator key; recovery codes as SHA-256 hashes, never in clear text) — `IdentityUserContext<AppUser, Guid>`, no Identity roles (roles are per group). `user_logins` holds the Google/Microsoft logins (provider, its id of the account, and in `provider_display_name` the address it stated; api.md §3.6). `user_passkeys(credential_id bytea PK, user_id, data jsonb)` holds the passkeys (public key, name, signature counter …; api.md §3.4).

### `user_sessions`

`id, user_id, created_at, last_seen_at, user_agent`, index `(user_id, last_seen_at)`. One row per signed-in browser; deleting it signs that browser out (api.md §3.4). Deleted with the user, on logout, and once expired (14 days without a request).

### `telegram_links`

`user_id PK FK → users (cascade), chat_id bigint null, chat_name text null (≤ 200), linked_at null, code_hash bytea null unique, code_expires_at null, silent_types text[], off_types text[], updated_at` — index `(chat_id)` (not unique: several users may link the same group). `chat_id` null = not linked; unlinking keeps the row and with it the chosen types. `code_hash` is the SHA-256 of the pending one-time link code (15 minutes). The arrays hold the notification types (`group_invite`, …) that differ from the default "with sound", so new types are on.

### `notifications`

`id (UUIDv7) PK, user_id FK → users (cascade), type varchar(50), event_id null (no FK), title, text, link null, created_at, read_at null` — indexes `(user_id, id)` and `(created_at)`. Rendered when sent. Rows with an `event_id` are shown only while the user can read the event. The link of a group invite contains its one-time token; that token only works for the invited address. The worker deletes rows older than 90 days.

### `notification_preferences`

`user_id PK FK → users (cascade), email_off_types text[], push_off_types text[], digest (0 off, 1 daily, 2 weekly), digest_since null, digest_next_at null, updated_at` — partial index `(digest_next_at)` where not null. `email_off_types`: the types not sent by email; `push_off_types`: not sent to browsers. `digest_since`: start of the changes the next digest covers (by `events.updated_at`, index `(calendar_id, updated_at)`). No row = all types on, no digest. Telegram's settings are in `telegram_links`.

### `push_subscriptions`

`id (UUIDv7) PK, user_id FK → users (cascade), endpoint varchar(2048) unique, p256dh bytea, auth bytea, created_at` — index `(user_id)`. A browser that gets the user's notifications. `endpoint` is a secret URL of the browser vendor's push service.

### `organizations` (Team plan)

`id, name (≤ 100), created_by, created_at, updated_at`. The organization itself is the billing subject of its groups.
`organization_members(organization_id, user_id, role [0 member, 1 admin, 2 owner], joined_at, PK(organization_id, user_id))`. Membership gives no access to calendars.

### `groups`

| Column | Type | Notes |
|---|---|---|
| id | uuid PK | |
| name, description | text | name ≤ 100, description ≤ 1000 (null = none) |
| organization_id | uuid null | FK → organizations (restrict); set: the organization's plan governs |
| owner_user_id | uuid FK → users (restrict) | **billing owner**: one of the role-owners; the plan of this user governs without an organization |
| acl_version | bigint | bumped on grants/overrides naming the group |
| frozen_at | timestamptz null | over plan limit: no invites/role changes |
| member_list_visibility | smallint | 0 all members (default), 1 members and above (hidden from viewers) |
| created_at, updated_at, xmin | | `xmin` = concurrency token |

Groups are **hard-deleted** (owners only): `group_members` and `group_invites` cascade. Group-owned calendars reference `owner_group_id` with `ON DELETE RESTRICT`, so a group that still owns calendars cannot be deleted until they are transferred or deleted (the api answers `409 group_has_calendars`); `calendar_grants` and `event_overrides` naming the group are deleted with it by the use case (no FK on `principal_id`).

### `group_members`

`group_id FK (cascade), user_id FK → users (cascade), role smallint (0 viewer,1 member,2 admin,3 owner), joined_at, updated_at, xmin` — PK `(group_id, user_id)`, index `(user_id)`. Every membership change bumps the member's `users.acl_version`.

### `group_invites`

`id, group_id FK (cascade), email null, normalized_email null, token_hash bytea unique, role smallint, max_uses, uses (CHECK 0 ≤ uses ≤ max_uses), expires_at, created_by (no FK, kept as tombstone), created_at, revoked_at null, xmin` — index `(group_id)`, partial index `(normalized_email) WHERE normalized_email IS NOT NULL AND revoked_at IS NULL`. Email null = invite link (role ≤ member, several uses); email invites are single-use. Email invites (and pending event shares) bind only to an account whose **verified** email matches: confirming an address joins its pending invites. Pending = not revoked, not expired, `uses < max_uses`; revoked/expired invites are deleted after 30 days (§11), the audit trail is in `audit_events`.

## 3. Calendars and grants

### `calendars`

| Column | Type | Notes |
|---|---|---|
| id | uuid PK | |
| owner_user_id / owner_group_id | uuid null | exactly one set (CHECK `ck_calendars_one_owner`); FKs → `users` / `groups` with `ON DELETE RESTRICT` (owned calendars are transferred or deleted before the account or group goes) |
| name, description, color | text | name ≤ 100, description ≤ 1000 (null = none), color `#rrggbb` lowercase |
| default_time_zone | text | IANA, validated against tzdb |
| creators_manage_own_events | bool | default true (permissions rule 6) |
| creators_may_share_externally | bool | default false (permissions rule 7) |
| group_role_defaults | jsonb | `{"admin":"manage","member":"contribute","viewer":"read"}` (stored for personal calendars too, ignored there) |
| acl_version | bigint | bumped on grant/override/share-link/role-default/setting/ownership/freeze change |
| frozen_at | timestamptz null | over plan limit |
| archived_at | timestamptz null | |
| created_at, updated_at, xmin | | `xmin` = concurrency token |

Index: `(owner_user_id)`, `(owner_group_id)`. Calendars are hard-deleted (owners only); grants, events and their `calendar_changes` cascade. There is no `owner_type` column: the owner kind follows from which owner column is set.

### `calendar_grants`

| Column | Type | Notes |
|---|---|---|
| id | uuid PK | |
| calendar_id | uuid FK → calendars (cascade) | |
| principal_type | smallint | 0 user, 1 group (CHECK) |
| principal_id | uuid | no FK (polymorphic); deleted with the group (and, later, the user) |
| min_role | smallint null | group principals only, stored (default 0 viewer); null for users (CHECK) |
| level | smallint | `CalendarLevel` 1 free_busy … 5 manage (CHECK; numbers differ from `EventLevel`) |
| created_by | uuid | no FK, kept as tombstone |
| created_at, updated_at, xmin | | `xmin` = concurrency token |

Unique `(calendar_id, principal_type, principal_id, min_role)` `NULLS NOT DISTINCT` (one grant per user); index `(principal_type, principal_id)` to find "calendars shared with me / my groups".

### `share_links`

`id, calendar_id FK → calendars (cascade), token_hash bytea unique (SHA-256 of the 32-byte secret), level smallint (CalendarLevel 1 free_busy | 2 read, CHECK ck_share_links_level), label ≤ 100 null, embed bool (made for a website: also opens in the widget, [embed.md](embed.md)), expires_at null, revoked_at null, created_by (no FK, tombstone), created_at, last_used_at null` — index `(calendar_id)`. The level is a ceiling for link holders (permissions §3); the feed is `/ical/v1/s/{token}.ics` ([ical-caldav.md §1](ical-caldav.md#1-ical-subscription-feeds-mvp)). Revoked rows stay (audit), revoked and expired links answer 404. Creating and revoking bumps `calendars.acl_version`. No passwords: iCal clients cannot send them.

### `user_calendar_prefs`

`user_id, calendar_id, hidden bool, color_override, default_reminders jsonb, sort_order` — PK `(user_id, calendar_id)`. Personal overlay; never affects others.

### `user_event_filters`

`user_id PK, categories text[], updated_at`. The personal category filter of the web UI; no row = no filter.

## 4. Events

### `events`

| Column | Type | Notes |
|---|---|---|
| id | uuid PK | |
| calendar_id | uuid FK → calendars (cascade) | events go with their (hard-deleted) calendar |
| uid | text | iCalendar UID (≤ 255, RFC 5545-safe printable ASCII), unique per calendar among live events; `{id}@scalenderplus` for native events, preserved for imports/CalDAV. Multi-calendar feeds emit `{id}@scalenderplus` instead (the same external UID may exist in two calendars). |
| creator_user_id | uuid null | null for system/import (then import source creator acts as creator); kept as tombstone after user deletion (no FK, no floor). Preserved on series split. |
| title | text | ≤ 500 chars |
| cover_title | text null | ≤ 200 chars; what `free_busy` viewers see instead of "Busy" (cover title, [privacy-levels.md §5](privacy-levels.md#5-cover-titles)); null = "Busy" |
| description | text | markdown subset, ≤ 20k |
| location | text | ≤ 1000 |
| url | text | absolute http(s), ≤ 2000 |
| status | smallint | 0 confirmed / 1 tentative / 2 cancelled |
| transparency | smallint | 0 opaque / 1 transparent |
| color | text null | `#rrggbb`; null = the calendar's color |
| categories | text[] | iCalendar CATEGORIES (free text; `category_ids` may follow in v1) |
| all_day | bool | |
| start_local, end_local | timestamp (no tz) | wall clock for timed events |
| start_date, end_date | date | for all-day events (end exclusive) |
| time_zone | text null | IANA; null only for all-day |
| start_utc, end_utc | timestamptz | computed first occurrence instant (all-day: `start_date 00:00Z − 14h` / `end_date 00:00Z + 14h`, so window queries in any viewer zone find it); CHECK `end_utc >= start_utc` |
| rrule | text null | RFC 5545 RRULE value of a series master in canonical form (`UNTIL` bound to the series: UTC for timed, a date for all-day series) |
| rdates, exdates | timestamp[] | wall clock in `time_zone` (all-day: dates at midnight) — authoritative like `start_local`; EXDATEs are nominal occurrence starts |
| series_until_utc | timestamptz null | end of the last occurrence (moved exceptions included); null = infinite |
| series_start_utc | timestamptz null | start of a moved exception before the first occurrence (widens `occurs_range`); null otherwise |
| related_to | text null | iCalendar RELATED-TO: UID of the series this one was split from |
| occurs_range | tstzrange | **generated** (stored): single events `[start_utc, end_utc)` (zero-length events `[start_utc, start_utc]`, so they still overlap windows); series masters `[least(start_utc, series_start_utc), coalesce(series_until_utc, 'infinity')]` (inclusive: a zero-length last occurrence ends where it starts) |
| has_overrides | bool | fast path for permission engine |
| sequence | int | iCal SEQUENCE, incremented on significant change |
| category_ids | uuid[] | v1 |
| ics_subscription_id | uuid null | FK `ics_subscriptions` (set null): the subscription that imported the event |
| missed_syncs | int | syncs in a row in which an imported event was missing |
| locally_modified_at | timestamptz null | an imported event was edited, moved or deleted here: syncs leave it alone |
| deleted_at | timestamptz null | soft delete (needed for sync & restore); purged after 90 days (§11) |
| created_at, updated_at, xmin | | `xmin` = concurrency token |

Indexes:

- GiST `(calendar_id, occurs_range) WHERE deleted_at IS NULL` (`ix_events_calendar_id_occurs_range`, extension btree_gist) → window queries per calendar (one lateral index scan per visible calendar, `EventQueryService.WindowSql`).
- Unique `(calendar_id, uid) WHERE deleted_at IS NULL` (a deleted event's UID may be reused, e.g. by CalDAV); unique `(ics_subscription_id, uid) WHERE ics_subscription_id IS NOT NULL` (deleted events included, so they are not imported again).
- CHECK `ck_events_times`: all-day rows have dates (end > start) and no wall clock/zone, timed rows the reverse.
- GIN `event_search_vector(title, description, location) WHERE deleted_at IS NULL` (`ix_events_search`) and the same expression on `event_exceptions` (`ix_event_exceptions_search`): `simple` config after `unaccent`. An expression index instead of a stored `tsvector` column keeps the vector out of every event read. Queries must use the same expression (`EventQueryService.SearchSql`).

### `event_exceptions` (modified/cancelled occurrences of a recurring event)

| Column | Type | Notes |
|---|---|---|
| id | uuid PK | |
| event_id | uuid FK → events (cascade) | series master |
| recurrence_id | timestamp | original (nominal) occurrence start as wall clock in the series' zone; all-day: the date at midnight (iCal RECURRENCE-ID) |
| cancelled | bool | exported as EXDATE |
| title, cover_title, description, location, status, transparency | nullable | null = inherit from master; empty cover_title/description/location = removed for this occurrence |
| start_local/end_local or start_date/end_date | nullable | moved occurrence (same kind and zone as the series; no `time_zone` column) |
| start_utc, end_utc | timestamptz null | derived instants of a moved occurrence (all-day: padded) |
| created_at, updated_at | | |

Unique `(event_id, recurrence_id)` as a **deferrable** constraint `uq_event_exceptions_event_id_recurrence_id` (re-keying shifts several keys in one transaction; created by migration SQL because EF Core cannot model deferrable constraints); CHECK `ck_event_exceptions_times`. Keyed by wall clock, not UTC as first planned: the wall clock is authoritative (§10), so a tzdb update never orphans an exception; the api shows the UTC form. No row version of its own: every exception change touches the master (its `xmin` guards concurrent edits). Read only through `EventQueryService` and written through `EventWriter` (architecture test). Exceptions inherit the series ACL (MVP).

### `event_overrides`

| Column | Type | Notes |
|---|---|---|
| id | uuid PK | |
| event_id | uuid FK | |
| principal_type | smallint | 0 user, 1 group, 2 anonymous, 3 everyone |
| principal_id | uuid null | |
| min_role | smallint null | |
| level | smallint | `EventLevel` 0 none … 3 edit (overrides never grant `manage`; CHECK `level BETWEEN 0 AND 3`) |
| created_by | uuid | who set the entry at its current level (no FK, tombstone) |
| created_at | timestamptz | |

FK `event_id → events` (cascade; events are soft-deleted, their overrides stay for a restore). CHECK `ck_event_overrides_principal`: users and groups have an id (groups also `min_role`), `anonymous`/`everyone` neither. Unique `(event_id, principal_type, principal_id, min_role)` (NULLS NOT DISTINCT); index `(principal_type, principal_id) WHERE principal_type IN (0,1)` to find "events shared with me" and the entries of a removed member or deleted group. Written only by `EventOverrideService` (replace) and the permission lifecycle (revocations, group deletion); `events.has_overrides` is kept in step in the same transaction.

### `booking_pages`, `booking_page_busy_calendars`, `booking_page_events`, `bookings`, `booking_files`

See [booking.md](booking.md).

- `brands`: `id, owner_user_id FK → users (cascade), organization_id FK → organizations (cascade), name (≤ 60), color (#rrggbb), theme, transparent_background, imprint_url, reply_to, logo_hash, created_by, created_at, updated_at` — customers' own brands ([booking.md §10](booking.md#10-brands)); exactly one of the owners is set. `booking_pages.brand_id` refers to it (set null). `brand_logos`: `brand_id PK/FK (cascade), content_type, content bytea`, apart so that lists never load images.
- `booking_pages`: `id, calendar_id FK → calendars (cascade), kind, requires_approval, max_attendees null, waitlist, slug unique (≤ 60), title, description, location, language, translations jsonb, active, taken_down_at null (by an admin, for good), time_zone, duration_minutes, slot_interval_minutes, buffer_before_minutes, buffer_after_minutes, min_notice_minutes, max_days_ahead, max_per_day null, all_day_events_block, details_in_event, name_in_event, guest_data_days, controller null, privacy_url null, default_country null, remote_only, remote_link_id null FK → caldav_links (set null), hours jsonb (weekly ranges by ISO weekday, ranges by date), form jsonb (fields), created_by (no FK, tombstone), created_at, updated_at, xmin` — index `(calendar_id)`.
- `booking_page_busy_calendars`: `page_id FK (cascade), calendar_id FK (cascade), added_by` — PK `(page_id, calendar_id)`; read with the permissions of `added_by`.
- `booking_page_events`: `page_id FK (cascade), event_id FK → events (cascade), max_attendees null, created_at` — PK `(page_id, event_id)`, `event_id` unique: events guests can register for.
- `bookings`: `id, page_id FK (cascade), event_id null FK → events (set null; unique unless registration), registration, recurrence_id null, status, host_message null, start_utc, end_utc, buffer_before_minutes, buffer_after_minutes, name, email null, answers jsonb (with label and type), locale, time_zone, token_hash bytea unique, customer, customer_ended_at null, client_ip null, remote_link_id null FK → caldav_links (set null), remote_href null, remote_confirmed_at null, created_at, cancelled_at null, cancelled_by smallint null (guest, host), xmin` — indexes `(page_id, id)`, `(end_utc)` without customers, `(client_ip, created_at)`. The event is authoritative for time and existence. With `remote_href` the event is only in a remote calendar and a check constraint keeps `event_id`, `name` and `email` empty (booking.md §6). Deleting a page deletes its bookings with the answers, the events stay without the guests' data. Deletion by age: booking.md §5.
- `booking_files`: `id, page_id null FK (set null), booking_id null FK → bookings (set null), field_key, name, content_type, size, protected_key, token_hash bytea, created_at, expires_at null` — the content is in the file storage under `booking/{id}`, encrypted. A row without page, or without booking after `expires_at`, is due: the worker deletes the object, then the row.

### `event_attendees`

`event_id, user_id, optional bool, status smallint (0 needs-action, 1 accepted, 2 declined, 3 tentative), shared_by_invite bool, invited_by (no FK, tombstone), invited_at, responded_at null` — PK `(event_id, user_id)`, index `(user_id)`, both FKs cascade. Internal users only; `shared_by_invite` marks invitations that created the user's `read` override (permissions rule 7). External attendees (email, RSVP token) come with iTIP later.

### `event_revisions`

`id bigint identity, event_id FK → events (cascade), revision int, snapshot jsonb, actor_user_id (no FK), actor_kind smallint (0 user, 1 system), restored_from int null, created_at` — unique `(event_id, revision)`. The content (details with the cover title, times, recurrence, exceptions; not permissions or calendar) after each change, written by `EventWriter`. Revision 1 is the state before the first change and is written together with revision 2, so events that never change have no rows. Changes by the sync of an ICS subscription and changes of reminders alone add none. Removing a booking guest's data deletes all rows of the event. It also clears the values of the event's audit entries. At most 100 per event; the daily job `history.trim` deletes versions that were replaced longer ago than the plan's `HistoryDays`, the newest one always stays.

### `event_reminders`

`event_id FK → events (cascade), user_id FK → users (cascade), minutes_before int, next_fire_at null` — PK `(event_id, user_id, minutes_before)`, partial index `(next_fire_at)` where not null. Recomputed when the event or the user's time zone changes; recurring events store only the next fire time. `null` = nothing left to send. Channels are chosen per user and type in the notification settings, not per reminder.

### `calendar_changes` (sync log)

`seq bigint identity PK, calendar_id FK → calendars (cascade), event_id (no FK), change smallint (0 upsert, 1 delete, 2 acl), at, xid xid8 DEFAULT pg_current_xact_id(), overrides_before jsonb` — indexes `(calendar_id, seq)`, `(event_id, seq)` (the ETag of "Shared with me" feeds: the latest change of the events shared with a user), `(calendar_id, xid, seq)`, `(event_id, xid, seq)`. `xid` orders rows for readers: they stop at the oldest running transaction, so a row that commits late is never skipped (`seq` alone would). `overrides_before` (the set before an `acl` change) tells whether a reader could see the event before, so that hidden events are never mentioned. Appended by `EventWriter` in the transaction of every event change; `acl` = the event's overrides changed: clients re-resolve it, and where it now resolves to `none` for them it counts as a delete (per-user feeds key on `users.acl_version`, bumped for the named users). Powers CalDAV `sync-collection`, webhooks and incremental client sync (`/changes?since=`). Trimmed after 90 days (clients older than that do full resync).

### `caldav_resources`, `event_alarms` (CalDAV server)

- `caldav_resources`: `event_id PK FK → events (cascade), calendar_id FK → calendars (cascade), name ≤ 255` — unique `(calendar_id, name)`. Only events whose name a CalDAV client chose; all others are `{eventId}.ics`.
- `event_alarms`: `event_id FK → events (cascade), user_id FK → users (cascade), alarms ≤ 16384 (VALARM text), updated_at` — PK `(event_id, user_id)`. The reminders a user set in a calendar app, returned only to them.

## 5. Feeds, tokens, integrations

### `app_passwords`

`id, user_id FK → users (cascade), name ≤ 100, secret_hash bytea unique (SHA-256), created_at, last_used_at null (15 min resolution), revoked_at null` — see [api.md](api.md#app-passwords).

- `feed_tokens` (built, M4): `id, user_id FK → users (cascade), scope smallint (0 calendar, 1 aggregate, 2 shared_with_me), calendar_id null FK → calendars (cascade; set exactly for scope calendar, CHECK ck_feed_tokens_scope), name ≤ 100 null, token_hash bytea unique, label_mode smallint (0 prefix_emoji, 1 prefix_emoji_both, 2 suffix_text, 3 description_only, 4 none), include_past_days int (0–365, default 90, CHECK), needs_new_link bool (secret replaced unseen by a password reset), last_used_at null (written at most every 15 minutes), rotated_at null, revoked_at null, created_at, updated_at` — indexes `(user_id)`, `(calendar_id)`. No row version: polls write `last_used_at`, settings changes are last-write-wins behind the representation's `If-Match`. Later: `label_texts jsonb` (Pro custom texts), `include_reminders bool` (with reminders).
- `data_exports` (built, M7): `id, user_id unique FK → users (cascade), status smallint (0 pending, 1 ready, 2 failed), requested_at, completed_at, expires_at, content bytea, size`; the zip of a personal data export, one per user, deleted by a job after 7 days. In PostgreSQL because there is no object storage; exports are therefore also in database backups until those expire.
- `api_tokens`: `id, user_id, name, token_prefix (the first 13 characters, for display), token_hash bytea unique, scopes text[], created_at, expires_at, last_used_at, revoked_at`.
- `webhooks` (implemented): `id, owner_id (cascade), name, url, calendar_ids uuid[] (GIN; no FK), events text[], protected_secret (encrypted), disabled_at, disabled_by_failures, failure_count, next_attempt_at, created_at, updated_at`.
- `webhook_deliveries` (implemented): `id, webhook_id (cascade), type, calendar_id, event_id, occurred_at, status, attempts, last_attempt_at, response_code, error, created_at` (trimmed after 30 days). No payload: the body is built for each attempt.

Tokens are 32 random bytes (base64url) and stored only as SHA-256 hashes; lookup by hash. Shown once at creation.

## 6. Import (see llm-import.md)

- `ics_subscriptions` (implemented, ical-caldav.md §2): `id, calendar_id (cascade), created_by, name, url, interval_minutes, enabled, next_run_at, last_run_at, last_success_at, last_error, consecutive_failures, http_etag, http_last_modified, content_hash, has_missing_events, created_at, updated_at, xmin`. Index `next_run_at WHERE enabled`.
- CalDAV client (implemented, ical-caldav.md §4):
  - `caldav_connections`: `id, user_id (cascade), name, server_url, username, protected_password (Data Protection), needs_reconnect, created_at, updated_at`.
  - `caldav_links`: `id, connection_id (cascade), url, name, mode (0 two_way | 1 pull_only | 2 live_only), calendar_id (cascade) null, send_restricted, c_tag, last_listed_at, sent_seq, next_run_at, last_run_at, last_success_at, last_error, consecutive_failures, pending_deletions, created_at, updated_at, xmin`. Unique `(connection_id, url)` and `calendar_id`; `ck_caldav_links_live_only`: `calendar_id` is null exactly for `live_only`.
  - `caldav_linked_events`: `id, link_id (cascade), href, event_id (set null), e_tag, base, sent_from_here, skipped`. Unique `(link_id, href)` and `(link_id, event_id)`.
- `web_import_sources`: `id, calendar_id, created_by (no FK), name, url, interval_hours, time_zone, hints, approval (always|when_unsure), paused_reason, next_run_at, schedule_id, last_content_hash, http_etag, http_last_modified, consecutive_failures, terms_accepted_at`.
- `web_import_approvers`: `id, source_id, principal_type (user|group), principal_id (no FK), min_role, notify`. No rows = the calendar's managers.
- `web_import_runs`: `id, source_id null (kept after deletion: quota), billing_owner_id, started_at, finished_at, status (succeeded|unchanged|failed), path (structured|llm|none), error, found, pending, published, skipped, incomplete, model, prompt_version, tokens_in, tokens_out`.
- `web_import_items`: `id, source_id, key, event_id, applied jsonb, missed_runs` — which event an entry of the page became, and the page's version last applied to it (local edits are the difference).
- `web_import_candidates`: `id, source_id, run_id, key, action (create|update|cancel), proposed jsonb, original jsonb, fields, confidence, event_id, duplicate_of_event_id, state (pending|accepted|rejected|published|obsolete), reviewed_by, reviewed_at, ends_at`.

## 7. Billing and entitlements

- `billing_customers`: `subject_type (0 user, 1 organization), subject_id, provider_customer_id unique, created_at` — PK `(subject_type, subject_id)`; created at the first checkout.
- `subscriptions`: `id, subject_type, subject_id, provider_subscription_id unique, plan, add_on, interval, seats, status, started_at, current_period_end, cancel_at, entitled_until, updated_at` — mirror of Stripe, written only by `SubscriptionSync`; `trialing`, `active` and `past_due` grant the plan, `entitled_until` is when it stopped doing so. No FK on the subject (the record outlives the account).
- `billing_events`: `id (provider event id), type, processed_at` — webhook deduplication, trimmed after 30 days.
- `add_on` in both tables: set (`branding`) when the row stands for an add-on instead of a plan; `plan` is then `free`, so such a row can never give a plan. `max_brands` and `max_pages_per_brand` are a custom size of it, null: the plan's.
- `plan_grants`: `id, subject_type, subject_id, plan, add_on, max_brands, max_pages_per_brand, ends_at, note, created_by, created_at, revoked_at` — paid plans given by an instance admin without a subscription, written only by `PlanGrantService`. Active until `revoked_at` or `ends_at`; both null: open-ended. A new grant revokes the one before. No FKs, like `subscriptions`.
- `plan_limits` (with billing, optional): `plan, key, value`. Until then limits come from configuration (`Plans__{Plan}__{Limit}`, defaults in `PlansOptions`, see plans.md); keys are the API keys of `PlanLimit` (`owned_calendars`, `owned_groups`, `members_per_group`, `events_with_overrides`, `overrides_per_event`, `api_tokens`, `editors`).
- `usage_counters`: `subject_id, key, period (yyyy-mm or 'current'), value` — e.g. LLM runs this month. Countable resources (calendars, overrides) are counted live with indexed queries, not counters, to avoid drift.

## 8. Audit and jobs

- `audit_events`: `id, at, actor_kind (user|anonymous|system), actor_user_id null, subject_id null (billing subject, for retention), resource_type, resource_id (text), action (dotted verb, e.g. group.member.role_changed), before jsonb null, after jsonb null, ip inet null (unused, §11), user_agent, correlation_id (W3C trace id of the request/job)` — index `(resource_type, resource_id, at)`, `(subject_id, at)`, `(actor_user_id, at)`. Written by use cases through `IAuditLog.Record` (explicit, semantic events rather than an EF change interceptor: actions like "role changed" carry meaning a row diff doesn't, and internal tables such as `jobs` stay out of the log); the event is staged in the same unit of work and committed by the same `SaveChangesAsync`, so it exists exactly when the mutation does. Snapshots are camelCase JSON with secrets redacted (`[Sensitive]` properties and secret-like names → `"[redacted]"`). Actor, user agent and trace id come from `IActorContext` (api: the request, after trusted forwarded headers; worker: system). Not partitioned: how long a row stays depends on the plan of its `subject_id`, so whole months can't be dropped; the daily job `history.trim` deletes in batches of 5,000 ([plans.md](../product/plans.md#event-history)). A deleted account's rows are pseudonymised, not deleted: own (`user`) snapshots removed, IP and user agent cleared, its email replaced in other snapshots; the user id stays as an unlinkable pseudonym (api.md "Account deletion").
- `data_protection_keys`: `id, friendly_name, xml` — ASP.NET Core Data Protection key ring (`PersistKeysToDbContext`), shared by api and worker replicas; encrypted with `DataProtection__Certificate` if set, else in clear text ([coolify.md §4](../deployment/coolify.md#key-ring-certificate)).
- `jobs`: `id, type, payload jsonb, run_at, attempts, max_attempts, locked_by, locked_until, last_error, dedupe_key null, created_at, dead_at null` — index `(run_at) WHERE dead_at IS NULL`; `dedupe_key` unique `WHERE dedupe_key IS NOT NULL AND dead_at IS NULL` (dead jobs don't block re-enqueueing). Claim: one `UPDATE … FROM (SELECT id … WHERE dead_at IS NULL AND run_at <= now AND (locked_until IS NULL OR locked_until <= now) ORDER BY run_at LIMIT 1 FOR UPDATE SKIP LOCKED)` that sets the lease (`locked_by`, `locked_until`) and increments `attempts`. Succeeded jobs are deleted; failed ones get `run_at` = now + exponential backoff (base · 2^(attempt−1), ±20 % jitter, capped); after `max_attempts` (or on a permanent failure) `dead_at` is set and the row stays as dead letter. Every update after the claim is conditional on `locked_by` + `attempts`, so a worker whose lease expired cannot overwrite the new owner's state. See `Infrastructure/Jobs/`.

### `abuse_reports`

`id, share_link_id null FK (cascade), booking_page_id null FK (cascade), reason smallint (0 spam, 1 phishing, 2 illegal, 3 other), details null, reporter_email null, created_at, resolved_at null, resolved_by null (no FK), resolution smallint null (0 dismissed, 1 taken down), note null`. Exactly one of the two targets is set (check constraint). Partial index on the open ones. `details` and `reporter_email` are deleted when the report is resolved. No IP address.

### `feature_flags`

`key PK, enabled, updated_by, updated_at`. Features without a row are on.

## 9. Recurrence

- The **series master** stores `RRULE`, `RDATE`, `EXDATE` and the first occurrence (wall clock + zone). Modified/cancelled instances live in `event_exceptions`, keyed by RECURRENCE-ID — a 1:1 mapping to iCalendar, so feeds and CalDAV round-trip losslessly.
- **No materialised occurrences.** Occurrences are expanded on read for the requested window by `Core/Recurrence` (`RecurrenceRule`: parser/validator of the supported subset with canonical output; `RuleDates`: the per-period date generator; `RecurrenceSet`: rule + RDATE + EXDATE with COUNT/UNTIL, windows, lookups and the series end) and `Event.Occurrences` (exceptions applied). `occurs_range` lets the index pre-select candidate series.
- **Why in-house and not Ical.Net**: `Core` depends on NodaTime only (architecture test), the window query and the plan rules need expansion inside the domain, and our time model (wall clock authoritative, DST gaps shifted forward like `EventTimes`, exact durations) must hold for every occurrence. Ical.Net (5.x, netstandard) has its own date/zone types and evaluation pipeline, would have to be wrapped outside `Core`, and pulls a full iCalendar object model into every window query. The supported subset only has day-granular parts, so a rule is a sequence of dates: ≈ 300 lines, verified against every applicable example of RFC 5545 §3.8.5.3 (golden tests) and property tests (sorted, within the window, COUNT, EXDATE, split windows, fast-forward = scan, lookups). M4 feeds serialize with a small writer of our own as well (`Application/Feeds/IcsWriter`, deterministic for golden files), and the ICS upload reads files with a small reader of our own (`Application/Import/IcsReader`: it needs raw RRULE and TZID values, and bounds on hostile input); Ical.Net is used only in the tests, to re-parse that output ([ical-caldav.md §1.5](ical-caldav.md#15-golden-file-tests)) and to cross-check the import fixtures.
- **Semantics**: DTSTART always counts as the first occurrence (RFC 5545 §3.8.5.3); `COUNT` counts rule occurrences before EXDATE removes any; an RDATE equal to a rule occurrence counts once; occurrences keep the first occurrence's local time of day (DST-stable) and its exact duration (all-day: number of days); an occurrence in a DST gap is shifted forward by the gap (its RECURRENCE-ID stays the nominal time).
- **Caps** (abuse protection): per series and window ≤ 1,000 occurrences (a 13-month window of a daily series has ≈ 400; sub-daily rules do not exist), per window response ≤ 5,000 items, `COUNT` ≤ 5,000, `INTERVAL` ≤ 1,000, ≤ 100 RDATEs, ≤ 1,000 EXDATEs, rule text ≤ 500 characters. Rules without `COUNT` jump to the window arithmetically; a rule that (almost) never matches stops after examining 1,000,000 days per expansion (and at the end of the window), and all expansions of one window query share a budget of 5,000,000 examined days (`ExpansionBudget`; `COUNT` rules cannot jump, so 5,000 of them far from their start would otherwise cost billions of steps) — beyond it the response is `truncated` — so expansion cost is bounded per request.
- **Series end**: `series_until_utc` = end of the last occurrence (COUNT: enumerated on save; UNTIL: searched backwards from UNTIL; RDATEs and moved exceptions included), null for infinite series — the upper bound of `occurs_range` and of `PlanLimits.IsActive` (an infinite series is always active). Recomputed whenever times, recurrence or exceptions change (`Event.RefreshSeriesBounds`).
- Edit modes (api.md "Recurring events"):
  - *this occurrence* → upsert exception (cancel = exception with `cancelled`);
  - *this and following* → split: set the master's `UNTIL` before the occurrence (or reduce its `COUNT`), create a new series (new UID, `RELATED-TO` the old one, same creator, copied overrides), move later RDATEs/EXDATEs and exceptions;
  - *all* → update master; exceptions keep overridden fields; if the first occurrence's wall clock moves, exceptions (and RDATEs/EXDATEs unless a new recurrence is given) are re-keyed by that shift; exceptions that no longer match an occurrence are dropped and reported (`droppedExceptions`).
- Re-evaluation if tzdb changes (`tzdb.recompute` job; later): stored wall clocks and keys stay, derived UTC values (`start_utc`, `series_until_utc`, moved exceptions' instants) are recomputed.

## 10. Time zone handling

| Case | Stored as | Rendered as |
|---|---|---|
| Timed event | `start_local` + `time_zone` (IANA) + derived `start_utc` | In viewer's zone (user setting or device), with original zone shown when different. |
| All-day event | `start_date`/`end_date` (exclusive) — no zone | Same calendar date everywhere ("floating date"). |
| Recurring timed event | Wall clock + zone → DST-stable ("every Monday 18:00 Berlin" stays 18:00 local across DST). | |
| Imported floating time (no TZID) | Interpreted in the import source's/calendar's default zone; flagged in the candidate. | |
| Nonexistent local time (DST gap) | Shifted forward by the gap (NodaTime `Resolvers.LenientResolver`); the shifted wall clock is stored; the api answers with a `time_shifted_dst_gap` warning, shown in the UI. | |
| Ambiguous local time (DST overlap) | Earlier offset; `time_ambiguous_earlier_offset` warning. | |

Rules:

- The UTC instant is **derived**, the wall clock + zone is **authoritative** (zone rules change; intent does not). Implemented in `Core/Events/EventTimes` (one zone per event: start and end share `time_zone`; seconds precision).
- The API accepts and returns `{"dateTime":"2026-11-02T18:00:00","timeZone":"Europe/Berlin"}` for timed and `{"date":"2026-11-02"}` for all-day values, plus read-only `utc` for convenience.
- iCal output uses `TZID` with generated `VTIMEZONE` components (`VTimeZoneBuilder`, from the bundled tzdb) for every zone used in the feed.
- tzdb version is tracked; NodaTime tzdb is updated with dependency updates.

## 11. Retention

The worker's daily job `retention.trim` (02:30 UTC, `Infrastructure/Retention/RetentionService`) removes data that no longer serves its purpose. Periods are settings (`Retention__*`, worker, in days; `0` switches a rule off; see [coolify.md](../deployment/coolify.md) §4).

| Data | Rule | Setting (default) |
|---|---|---|
| `audit_events.user_agent` | cleared; the entry stays | `AuditUserAgentDays` (90) |
| `audit_events.ip` | not written any more; old values are cleared on the next run, whatever their age. The column is dropped in a later release | – |
| `audit_events.before`, `after` of events, accounts and decisions about imported entries (`web_import.entry.*`) | cleared; who, what and when stay. Permission changes (`event.overrides.*`) and entries of groups and calendars keep their snapshot, without the key `email` | `AuditContentDays` (90) |
| `events` with `deleted_at` | deleted with exceptions and overrides (cascade); their `calendar_changes` rows stay. Events imported by a subscription stay until it is removed, or its next sync would import them again | `DeletedEventDays` (90) |
| `group_invites` | deleted after `revoked_at` or `expires_at` | `InviteDays` (30) |
| `web_import_candidates`, `web_import_items` | no period: texts from public web pages, deleted with the import. Rejected entries are kept so that later runs do not propose them again | – |
| `jobs` with `dead_at` (e.g. undeliverable email) | deleted with payload | `FailedJobDays` (14) |
| `user_sessions` | deleted 14 days after the last request, when the cookie has expired too | – |
| `notifications` | deleted after 90 days, by the worker every 6 hours (`NotificationTrimService`) | – (fixed) |
| `push_subscriptions` | deleted when the push service reports the browser as gone (`404`/`410`, also after sign-out), or when notifications are turned off there | – |
| `billing_customers`, `subscriptions` | no period and no foreign key to the account: which plan was paid from when to when has to outlive it (accounting). Ids only; names, addresses and invoices are at the payment provider | – |
| `brands`, `brand_logos` | with the account or organization they belong to; reply address and logo may be personal | – |
| `plan_grants` | with the account or organization it is for; the admin's note may name a person | – |
| `erasures` | deleted; must be longer than the oldest backup | `ErasureDays` (210, for 6 months of backups) |

**IP addresses** of users' actions are not stored, neither in the database nor in the logs; rate limiting keeps them in memory only. A feature that needs them for a purpose of its own (e.g. against spam from anonymous visitors) stores them with its own data and its own period.

Events are never deleted because of their age. Each statement handles 1,000 rows and commits on its own, so an interrupted run continues with the next one. A new table with personal data needs a rule here or a reason why it has none; a new kind of `event.*` or `user.*` audit entry is cleared by default.

### `erasures` (repeating deletions after a restore)

`kind (account|organization|group|calendar|event|booking), subject_id uuid, erased_at` — PK `(kind, subject_id)`, index `(erased_at)`. Ids only, no names or addresses. Written in the transaction of every final deletion: accounts by the purge, organizations, groups and calendars when they are deleted, events by `retention.trim` (an event deleted by its user is only marked until then), bookings when the host deletes a guest's data or the booking page (deletion by age repeats itself). Events that go with their calendar get no row of their own.

A restored backup can bring deleted subjects back. The restore copies the newer `erasures` rows into the restored database; `migrate`, which runs before api and worker start, then repeats those deletions with the code of the original deletion (`ErasureReplay`; no second goodbye email). The same step alone: api command `reapply-erasures` (repeatable, logs counts and ids only, exit code 1 on failure). A failure fails the deployment.

What was deleted together with an account or group has a record of its own. If such a subject still owns a calendar or is the only member of a group or an organization after those were repeated, that calendar, group or organization was handed over after the backup, and deleting it would destroy someone else's data. The subject is then kept and logged as a warning on every `migrate`, until the operator has decided ([runbook.md §3](../deployment/runbook.md#3-restore)).

Everything else with personal data needs no kind of its own: sessions, passkeys, linked logins, tokens, app passwords, connected accounts, notifications, push subscriptions, reminders and exports go with the account; the sync log, share links, abuse reports, attendees, older versions, subscriptions, booking pages and web page imports with the calendar or event; webhooks with their owner. A new table without such a foreign key needs a kind here. Single rows a user removed after the backup (e.g. a session or a feed link) do come back with it.
