# REST API (v1)

The web app, future native apps and third-party integrators use **the same public API**. There is no private "BFF-only" API — everything the UI can do is documented and versioned.

## 1. Conventions

| Topic | Decision |
|---|---|
| Base path | `/api/v1`. Breaking changes → `/api/v2` (both served in parallel ≥ 12 months). Removals, renames, newly required request inputs, changed types and tighter request limits are breaking; other additive changes, including new enum values, are not. |
| Format | JSON, `camelCase`, UTF-8. Enums as lowercase strings (`"free_busy"`). |
| IDs | UUIDv7 strings. |
| Time values | Timed: `{"dateTime":"2026-11-02T18:00:00","timeZone":"Europe/Berlin"}`; all-day: `{"date":"2026-11-02"}`. Instants (`createdAt`) are RFC 3339 UTC. Ranges in queries: `from`/`to` RFC 3339 instants. |
| Concurrency | Every mutable resource returns `ETag`; `PATCH`/`PUT`/`DELETE` require `If-Match` (missing → `428`, stale → `412`). |
| Partial update | `PATCH` with JSON Merge Patch (`application/merge-patch+json`). |
| Idempotency (v1) | `POST` accepts optional `Idempotency-Key` header (stored 24 h per principal) — needed once native/mobile clients exist; not in MVP. |
| Pagination | Cursor-based: `?limit=50&cursor=…` → response `{ "items": [...], "nextCursor": "…" \| null }`. Max limit 200. Opaque cursor = base64url of (sort key, id). Exception: event window queries return the whole window (bounded by window size limits). |
| Filtering/sorting | Explicit query params per endpoint (`?calendarIds=…&q=…`); no generic query language. |
| Rate limits | Plan limits (plans.md) apply to **bearer tokens** only; cookie sessions (the web app) get a generous per-user abuse limit (600/min, sliding) so normal UI use never hits Free's 60/min; auth endpoints per client IP (login, 2FA, confirmation, password reset: 10/min; sign-up: 5/h; IPv6 grouped by /64); group invites per user (creating: 50/h, accepting: 10/min) and invite previews per client IP (30/min); abuse reports per client IP (10/h); iCal feeds per feed URL (60/h, bursts of 10). `429 rate_limited` + `Retry-After` (seconds). Limits are in memory per api replica and configurable (`RateLimiting__*`, `Api/RateLimiting`). Responses to API tokens carry `RateLimit-Limit` (per minute) and `RateLimit-Remaining`. Sign-up also rejects disposable-email domains (`422 email_domain_not_allowed`; bundled list + `SignUp__BlockedEmailDomains`). |
| Deprecation | `Deprecation` and `Sunset` headers; listed in changelog. |
| Localization | `Accept-Language` affects problem `title`/`detail` texts only; data is never localized. |

## 2. Errors — RFC 9457 Problem Details

All errors are `application/problem+json`:

```json
{
  "type": "https://scalenderplus.app/problems/plan-limit-reached",
  "title": "Plan limit reached",
  "status": 402,
  "detail": "Your plan allows 10 events with custom permissions. Upgrade to Pro for unlimited.",
  "instance": "/api/v1/events/0192f.../overrides",
  "code": "plan_limit_reached",
  "limit": { "key": "events_with_overrides", "max": 10, "used": 10 },
  "plan": "free",
  "trialEndsAt": null,
  "traceId": "00-4bf92f..."
}
```

| Status | `code` |
|---|---|
| 400 | `validation_failed` (+ `errors: { "field": ["msg"] }`, keys are the camelCase JSON member paths), `bad_request` (malformed request: invalid JSON, wrong parameter type), `token_invalid` (email confirmation / password reset link or group invite invalid, expired, revoked or used) |
| 401 | `unauthenticated`, `token_expired`, `invalid_credentials` (login: unknown email, wrong password or second factor, locked out — deliberately indistinguishable) |
| 403 | `insufficient_permission` (+ `required`, `actual` levels), `two_factor_required`, `external_sharing_not_allowed` (+ `violations`), `email_not_verified`, `csrf_header_missing`, `reauthentication_failed` (wrong password/code when confirming a sensitive change), `invite_email_mismatch` (email invite used by an account with another verified address) |
| 404 | `not_found` (also for `none`-level resources — no existence leaks; also unknown routes) |
| 405 | `method_not_allowed` |
| 409 | `conflict`, `email_disabled` (email invite or password reset on an instance without email), `permission_self_lockout` (defensive), `calendar_frozen`, `override_invalid_in_target` (+ `violations`), `uid_conflict`, `last_owner`, `billing_owner_transfer_required`, `billing_owner_must_be_owner`, `group_frozen`, `group_has_calendars` (+ `calendarCount`), `transfer_would_freeze` (+ `limit`, `plan`, `trialEndsAt`) |
| 402 | `plan_limit_reached` (+ `limit`, `plan`, `trialEndsAt`), `feature_not_in_plan` (+ `feature`) |
| 412 / 428 | `precondition_failed`, `precondition_required` |
| 413 / 415 | `payload_too_large`, `unsupported_media_type` |
| 422 | `recurrence_invalid` (malformed RRULE/RDATE/EXDATE, UNTIL before the start), `recurrence_not_supported` (valid RFC 5545 outside the supported subset, naming the part), `time_zone_invalid`, `email_domain_not_allowed`, `override_invalid` (+ `violations`) (all + `errors` with the field, like `validation_failed`), `ics_invalid`, `ics_too_many_events` (+ `limit`), `ics_too_complex` (ICS upload) |
| 429 | `rate_limited` |
| 500 / 503 | `internal_error` (no details; correlate via `traceId`), `service_unavailable` |

`code` values are stable and part of the contract; the frontend maps them to i18n messages and upgrade prompts.

Implementation:

- **Catalogue**: `SCalenderPlus.Application.Errors.ErrorCodes` holds every code (constants); `SCalenderPlus.Api.Problems.ProblemCatalogue` gives each exactly one status and title (a test enforces the 1:1 mapping). A new code is added to both, never renamed or reused.
- **Producing errors**: use cases throw `AppException(code, detail, extensions)`; handlers may return `ApiProblems.Create(code, detail, extensions)`. Both yield the status/title from the catalogue and keep extra members (`limit`, `required`, …).
- **Everything else** goes through `AddProblemDetails` + `UseExceptionHandler` + `UseStatusCodePages` (`Api/Problems/ProblemDetailsSetup.cs`): framework status codes (unknown route, wrong method, binding failures, bare `StatusCode` results) get the default code of their status; validation problems (`HttpValidationProblemDetails`, built-in minimal API validation via `AddValidation`) get `validation_failed`; unhandled exceptions become `internal_error` without exception details. Every problem gets `type` = `https://scalenderplus.app/problems/<code-with-dashes>`, `instance` = request path and `traceId`.
- Exceptions: the system endpoints `/health/*` keep their own JSON body (also for 503), so probes stay simple.
- **OpenAPI**: the document has the `ErrorCode` enum and the `ProblemDetails` schema, and every `/api/v1` operation gets a `default` `application/problem+json` response; the typed client exports `ErrorCode` and `ProblemDetails`.

## 3. Authentication

| Client | Mechanism |
|---|---|
| Web app (same-origin) | Cookie session (`__Host-scal`, HttpOnly, Secure, SameSite=Lax) issued by Identity; CSRF: unsafe methods require header `X-Requested-With: scal` (cannot be set cross-site without CORS preflight; CORS is closed). |
| Integrators, CLI | `Authorization: Bearer scal_pat_<random>` personal access tokens with scopes (§3.3). |
| Native apps (later) | OAuth 2.1 authorization code + PKCE via OpenIddict; access token (15 min) + rotating refresh token. |
| iCal feeds | Secret token in URL (see ical-caldav.md). |
| CalDAV | Basic auth with an app password, on `/dav` only ([ical-caldav.md §3](ical-caldav.md#3-caldav-server)). |

Token scopes: `calendars:read`, `calendars:write`, `events:read`, `events:write`, `groups:read`, `groups:write`, `account:read`; `imports:write` and `webhooks:write` come with their endpoints. Token actions are additionally limited by the user's permissions (scopes never elevate).

Unverified accounts can sign in and use their own calendars, but cannot accept email invites/pending shares, invite others, create share links or import sources (`403 email_not_verified`). Endpoints opt in with `.RequireVerifiedEmail()` (authorization policy `verified-email`, `Api/Auth/AuthPolicies.cs`), which reads the confirmation state from the database, so it applies right after confirming.

**Instances without email** (`Email__Enabled=false` in api and worker, `PUBLIC_EMAIL_ENABLED=false` in web; compose: `EMAIL_ENABLED`, which defaults to `false` in the compose files for now; the app itself defaults to `true`) are for demos and tests without SMTP: nothing is queued, the worker needs no `Smtp__*`, every signed-in account passes `verified-email` (and may accept invites), email invites and `POST /auth/forgot-password` answer `409 email_disabled`. `email_confirmed` is not written, so switching email on later asks unconfirmed accounts to confirm. The SPA hides the confirmation banner, the email invite form and the password-reset link.

Auth endpoints (`/api/v1/auth/…`): `register`, `login` (password → may answer `{ "twoFactorRequired": true }`), `login/2fa`, `logout`, `passkeys/options` + `passkeys/login` (v1), `confirm-email`, `forgot-password`, `reset-password`, `external/{provider}` (v1), `sessions` (list/revoke, v1). The signed-in user is `GET /api/v1/me` (§4).

### 3.1 Cookie sessions (implemented, M1)

- **Identity in Infrastructure**: `AppUser : IdentityUser<Guid>` (`Infrastructure/Identity`) with the profile columns of data-model.md §2; the user store also maintains `created_at`/`updated_at`. Core only sees `UserPreferences` (locale, zone, week start); Application only sees ids and the email templates (`Accounts/AccountEmails`). The api uses `UserManager`/`SignInManager`.
- **Cookies**: `__Host-scal` (session) — `HttpOnly`, `Secure` (always; the api sees `https` through trusted forwarded headers), `SameSite=Lax`, `Path=/`, no `Domain` (local development over `http://localhost` works: browsers treat localhost as a secure context). Without "remember me" it is a browser-session cookie; with it, persistent. Either way the ticket expires after **14 days of inactivity** (sliding). Every minute the session is re-validated against the user's security stamp, so a password reset or 2FA change ends other sessions within a minute. `__Host-scal-2fa` (5 min) carries a login whose second factor is pending. The api never redirects: no session → `401 unauthenticated`, forbidden → `403` problem.
- **CSRF** (`Api/Auth/CsrfProtection.cs`): every unsafe request (not GET/HEAD/OPTIONS/TRACE) below `/api` needs `X-Requested-With: scal` (exact value), otherwise `403 csrf_header_missing` — also on anonymous endpoints (login CSRF). Browsers send such a header cross-site only after a CORS preflight, and CORS is closed (no CORS middleware, no `Access-Control-*` headers). Exempt: endpoints marked `.DisableCsrfProtection()` (e.g. signed provider webhooks) and API-token requests (`Authorization: Bearer …` without the session cookie, `CsrfProtection.IsTokenRequest`). The typed client sets the header on unsafe methods.
- **Secure by default**: the `/api/v1` group requires an authenticated user; public endpoints opt out explicitly (`AllowAnonymous`) and are listed with a reason in the authorization matrix.
- **Passwords**: at least 10 characters, no composition rules (NIST 800-63B), at least 4 distinct characters. **Lockout**: 5 failed attempts in a row lock the account for 15 minutes (the response stays `invalid_credentials`); a password reset lifts it.
- **No user enumeration**: `register` always answers `202` — a new address gets the confirmation email, a registered one a "you already have an account" email (no second account, no cookie); `forgot-password` always answers `202`; failed logins are always `401 invalid_credentials` (unknown emails and locked-out accounts, which Identity refuses before checking the password, are hashed against a dummy for equal timing). `register` does not sign in: the web app calls `login` next.
- **Email links** (queued with `IEmailOutbox` in the same transaction as the change and the audit event; sent by the worker) point to web app routes below `App__PublicBaseUrl`: `/verify-email?userId=…&token=…` → `POST /auth/confirm-email {userId, token}`; `/reset-password?userId=…&token=…` → `POST /auth/reset-password {userId, token, newPassword}`. Confirming an address also joins pending group invites for it (§4 Groups). Tokens are Data Protection tokens (base64url in links), valid 1 day; a reset token is single-use (it is bound to the security stamp). A successful reset also confirms the email (the link proved mailbox ownership) and lifts a lockout; with `rotateFeedTokens: true` it also replaces the secrets of all the account's iCal feed links (old URLs 404 at once; the links are marked `needsNewLink`, see "Feeds"). `POST /auth/confirm-email/resend` sends a new confirmation link to the signed-in user.
- **Audit** (`audit_events`, resource `user`): `user.registered`, `user.email_confirmed`, `user.login_succeeded` (`after.method`: `password`, `totp`, `recovery_code`), `user.login_failed` (known accounts only), `user.locked_out`, `user.logged_out`, `user.password_reset_requested`, `user.password_reset`, `user.two_factor_enabled`, `user.two_factor_disabled`, `user.recovery_codes_regenerated`, `user.recovery_code_redeemed`.

### 3.2 Two-factor authentication (TOTP, implemented, M1)

- **Login**: for a 2FA account, `POST /auth/login` answers `200 { "twoFactorRequired": true, "user": null }` and sets only the pending-login cookie `__Host-scal-2fa` (5 minutes). `POST /auth/login/2fa { code | recoveryCode, rememberMe }` completes it (session cookie as above); wrong codes are `401 invalid_credentials` and count towards the lockout; without a pending login `401 unauthenticated`. "Remember this device" is not offered (every login asks for the second factor).
- **Management** (`/api/v1/me/two-factor`, signed in): `GET` → `{ enabled, recoveryCodesLeft }`; `POST /setup` → `{ sharedKey, authenticatorUri }` (new base32 secret, `otpauth://totp/<brand>:<email>?secret=…&issuer=<brand>&digits=6` for the QR code, `<brand>` = `Brand__ProductName`, default `sCalendarPlus`; `409` while enabled); `POST /enable { code, password }` → `{ recoveryCodes }` (10 codes, shown once; wrong code → `400 validation_failed`, wrong password → `403 reauthentication_failed`: a stolen session alone must not be able to put the account behind someone else's authenticator). Setup and enable need a verified email (`403 email_not_verified`), so whoever registered a stranger's address cannot lock its owner out with 2FA before the owner resets the password; `POST /disable { password | code }` → `204` (also clears secret and recovery codes; no-op when off); `POST /recovery-codes { password | code }` → `{ recoveryCodes }` (replaces all; `409` when 2FA is off). Disable and regenerate need the current password or a current authenticator code (`403 reauthentication_failed`) and are rate limited per IP like the auth endpoints (enable too). Wrong passwords and codes in these confirmations count towards the account lockout like failed logins (a locked account is refused, `user.locked_out` is audited), a correct one resets the count.
- **Codes**: RFC 6238 (HMAC-SHA1, 30 s, 6 digits; ±2 steps clock tolerance, Identity's `AuthenticatorTokenProvider`). Recovery codes (`XXXXX-XXXXX`) are stored only as SHA-256 hashes (`AppUserStore`), each works once; case, spaces and the dash are ignored when redeeming.
- Changes rotate the security stamp: other sessions end within a minute, the current one gets a fresh cookie.

### 3.3 API tokens (implemented, M7)

- **Format**: `scal_pat_` + 32 random bytes (base64url), sent as `Authorization: Bearer …` to `/api/v1`. Only the SHA-256 hash is stored; the secret is in the response of `POST /api-tokens` once. A request that also carries the session cookie counts as a session request.
- **Endpoints** (sessions only): `GET /api-tokens` → `{ items: [{ id, name, prefix, scopes, createdAt, expiresAt, lastUsedAt, disabled }] }` (usable ones, oldest first; `lastUsedAt` is accurate to 5 minutes); `POST /api-tokens { name, scopes, expiresInDays? }` (1–366 days, absent = no expiry; needs a verified email) → `201 { apiToken, token }`; `DELETE /api-tokens/{id}` → `204` (idempotent). Tokens never change after creation, so there is no `ETag`.
- **Scopes**: an operation is closed to tokens until its endpoint declares one with `.RequireScope(…)` (`Api/Auth/ApiTokenAuthentication.cs`); a new endpoint without it answers tokens `403`. Password, 2FA, profile changes, the tokens themselves and billing transfer stay session-only. A missing scope is `403 insufficient_permission` with `requiredScope`. A write scope does not include read. The OpenAPI document lists the `apiToken` scheme with the scope of every open operation.
- **Refusals**: unknown or revoked `401 unauthenticated`, expired `401 token_expired`, over the plan's token limit `402 plan_limit_reached`.
- **Plan** (`ApiTokenService`, evaluated on every request, so nothing is stored on a downgrade and an upgrade restores access): the oldest tokens up to `api_tokens` work, newer ones are refused; with `ReadOnlyApiTokens` (Free) write scopes have no effect and cannot be chosen (`402 feature_not_in_plan`).
- A password reset revokes all tokens of the account. Audited: `user.api_token_created`, `user.api_token_revoked`.

## 4. Resource overview

| Resource | Endpoints |
|---|---|
| **Me** | `GET/PATCH /me`, `GET/POST /me/two-factor…` (§3.2), `GET /me/entitlements` (`{ plan, trialEndsAt, limits }`, null = unlimited; implemented — usage counts later), `DELETE /me` (MVP, 14-day grace), `GET /me/export` (v1, GDPR, async job) |
| **Groups** | `GET/POST /groups`, `GET/PATCH/DELETE /groups/{id}`, `GET /groups/{id}/members`, `PATCH/DELETE /groups/{id}/members/{userId}`, `POST /groups/{id}/invites`, `GET /groups/{id}/invites`, `DELETE /invites/{id}`, `POST /invites/preview` and `POST /invites/accept` (`{ token }` in the body, not the path or query: keeps tokens out of access logs), `POST /groups/{id}/transfer` (billing owner); leaving = `DELETE /groups/{id}/members/{myUserId}` |
| **Calendars** | `GET /calendars` (all visible, with `myLevel`), `POST /calendars`, `GET/PATCH/DELETE /calendars/{id}`, `POST /calendars/{id}/transfer`, `POST /calendars/{id}/archive` |
| **Calendar grants** | `GET/POST /calendars/{id}/grants`, `PATCH/DELETE /calendars/{id}/grants/{grantId}` |
| **Share links** | `GET/POST /calendars/{id}/share-links`, `DELETE /share-links/{id}` (implemented, M4, see "Share links") |
| **Administration** | `/admin/*` (admins of the instance), `POST /abuse-reports` (anonymous) (implemented, M8, see "Administration") |
| **My calendar prefs** | `GET /me/calendar-prefs`, `GET/PUT /calendars/{id}/prefs` (hidden, color; implemented M3, default reminders later); `GET/PUT /me/event-filter` (categories) |
| **Events** | `GET /events?from&to&calendarIds&expand=occurrences` (window), `POST /events`, `GET/PATCH/DELETE /events/{id}`, `POST /events/{id}/move` (`{targetCalendarId}`, permissions §4.6, implemented), `GET /events/search?q=&limit=` and `GET /events/categories` (only `Le ≥ read`; implemented, see "Search and categories") |
| **Occurrences** | `PATCH /events/{id}/occurrences/{recurrenceId}` (this), `POST /events/{id}/split` (this and following), `DELETE /events/{id}/occurrences/{recurrenceId}` (implemented, see "Recurring events") |
| **Event overrides** | `GET /events/{id}/overrides`, `PUT /events/{id}/overrides` (replace full set, atomic), `GET /events/{id}/access/explain?userId=` (implemented); `GET /events/{id}/access` (my level + capabilities, later) |
| **Reminders** | `GET/PUT /events/{id}/reminders` (mine; implemented, see "Reminders") |
| **Attendees/RSVP** | `GET/POST /events/{id}/attendees`, `DELETE /events/{id}/attendees/{userId}`, `POST /events/{id}/rsvp` (implemented) |
| **Revisions** (v1) | `GET /events/{id}/revisions`, `POST /events/{id}/revisions/{rev}/restore` |
| **Availability** (v1) | `POST /availability` (principals + window → busy blocks, respecting permissions) |
| **Feeds** | `GET/POST /feed-tokens`, `POST /feed-tokens/rotate-all`, `GET/PATCH/DELETE /feed-tokens/{id}`, `POST /feed-tokens/{id}/rotate` (implemented, M4); the feeds themselves are `GET /ical/v1/{token}.ics` and `GET /ical/v1/s/{token}.ics` (outside `/api/v1`, see "Feeds") |
| **ICS upload** (MVP) | `POST /calendars/{id}/ics-upload?dryRun=true\|false` (implemented, M4, see "ICS upload") |
| **Imports** (v1) | `GET/POST /calendars/{id}/import-sources`, `GET/PATCH/DELETE /import-sources/{id}`, `POST /import-sources/{id}/dry-run`, `POST /import-sources/{id}/run`, `GET /import-sources/{id}/runs`, `GET /import-candidates?state=pending`, `POST /import-candidates/decide` (bulk) |
| **Changes** (later, with CalDAV/native apps) | `GET /changes?since={seq}&calendarIds=` (incremental sync; must also emit deletes when an event becomes `none` for the caller) |
| **Notifications** (v1) | `GET /notifications`, `POST /notifications/read` (implemented, see "Notifications in the app") |
| **Notification settings** | `GET/PATCH /me/notifications`, `POST/DELETE /me/telegram/link`, `POST /me/telegram/test` (implemented, see "Notification settings and Telegram"), `PUT /me/push-subscriptions`, `DELETE /me/push-subscriptions/{id}` (implemented, see "Web push") |
| **API tokens** (v1) | `GET/POST /api-tokens`, `DELETE /api-tokens/{id}` (implemented, §3.3) |
| **Webhooks** (v1) | `GET/POST /webhooks`, `PATCH/DELETE /webhooks/{id}`, `GET /webhooks/{id}/deliveries`, `POST /webhooks/{id}/test` |
| **Billing** (v1) | `GET /billing/subscription`, `POST /billing/checkout-session`, `POST /billing/portal-session`; `POST /billing/webhooks/stripe` (provider callback, outside `/api/v1` versioning) |
| **Audit** | `GET /audit?resourceType&resourceId&cursor` (managers; retention per plan) |
| **Organizations** (v1, Team) | `GET/POST /orgs`, members, seats, groups |
| **System** | `GET /health/live`, `GET /health/ready`, `GET /openapi/v1.json` (root, unversioned) |

### Me (implemented, M1)

`GET /api/v1/me` → `{ id, email, emailVerified, displayName, locale, timeZone, weekStart, twoFactorEnabled, createdAt }` with a strong `ETag` (hash of the representation). `PATCH /api/v1/me` takes a JSON Merge Patch (`application/merge-patch+json`; plain `application/json` is accepted too) of `displayName` (1–100 chars, trimmed), `locale` (`en`, `de`), `timeZone` (IANA id validated against the bundled tzdb with NodaTime; unknown → `422 time_zone_invalid` with `errors.timeZone`) and `weekStart` (`monday` … `sunday`); other invalid values are `400 validation_failed`. Absent **and `null`** members stay unchanged (all fields are required, so none can be removed). `If-Match` (the ETag, or `*`) is required: missing → `428`, stale → `412`. Changes are audited (`user.profile_updated` with before/after).

`GET /api/v1/me/entitlements` → `{ plan, trialEndsAt, limits: { ownedCalendars, ownedGroups, membersPerGroup, eventsWithOverrides, overridesPerEvent, icsSubscriptions, minIcsSyncMinutes } }`: `plan` is `free`, `pro`, `team` or `selfhost`; `trialEndsAt` is a UTC instant while the reverse trial runs, else `null`; a `null` limit means unlimited ([plans.md](../product/plans.md)). Usage counts are added in M5.

### Notification settings and Telegram

Notifications go through `IUserNotifier` (`Application/Notifications`) to every registered `INotificationChannel`: the list in the app (always), email (confirmed addresses, type not turned off), Telegram (linked chat, type not turned off) and web push (browsers turned on, type not turned off). Each works without the others. Group invites have their own email, which also goes to addresses without an account, so the email channel skips that type. Account emails (confirm address, reset password) are not notifications and never go to Telegram.

- `GET /me/notifications` → `{ telegram: { available, linked, chatName, linkedAt }, push: { publicKey }, types: [{ type, telegram, email, push }], digest }` with an `ETag` that does not cover the chat. `available`: the instance has a bot token and an `https` public URL. `type`: `group_invite`, `event_reminder`, `event_invite`, `event_change`, `digest`; `telegram`: `on`, `silent` (no sound), `off`; `email`: `true`, `false`, or `null` when its email cannot be turned off (`group_invite`).
- `PATCH /me/notifications { types?: [{ type, telegram?, email?, push? }], digest? }` changes the listed types and members (`If-Match` as usual; unknown values → `400`).
- `POST /me/telegram/link` → `{ url, groupUrl, command, botUsername, expiresAt }`: one-time deep links (15 minutes, a new one replaces the old) for the private chat or a group. Opening one sends `/start <code>` to the bot, which links the chat. No bot → `409 conflict`, Telegram unreachable → `503`. `DELETE` unlinks; so does `/stop` in the chat (in a group: for everyone who linked it), and blocking or removing the bot when the next message fails.
- `POST /me/telegram/test` → `202`, queues a test message (`409` without a chat).
- `POST /telegram/webhook` (anonymous, not in the OpenAPI document): called by Telegram, authenticated by the header `X-Telegram-Bot-Api-Secret-Token`, which is derived from the bot token. Wrong secret → `401`, no bot → `404`.

Links in messages are plain links: the reader has to be signed in. Linking and unlinking are audited (`user.telegram_linked`, `user.telegram_unlinked`).

### Web push

- `push.publicKey` of `GET /me/notifications` is the instance's VAPID key, `null` without one. The browser subscribes with it, then `PUT /me/push-subscriptions { endpoint, p256dh, auth }` → `{ id }`. Idempotent per `endpoint`. A browser has one owner: the last account that saved it. At most 20 per user, the oldest make room. `endpoint` must be `https`; no key on the instance → `409 conflict`.
- `DELETE /me/push-subscriptions/{id}` → `204`; gone already or another account's → `404`. The app also ends the subscription in the browser, on sign-out too, and saves it again on every start.
- `push.send` jobs encrypt title, text and path for the browser (RFC 8291) and sign with VAPID. `404`/`410` from the push service deletes the subscription. The worker connects to public addresses only (`PublicHttpHandler`), because endpoints come from users, and does not log them.
- Digests are not sent this way (`push: null`).
- A subscription does not end with the session: after a password change, a device that is not opened again keeps getting notifications until its owner turns them off there.

### Digests

`digest` is `off` (default), `daily` or `weekly` (Mondays), sent at 06:00 in the user's time zone. Free has weekly only: `daily` → `402 feature_not_in_plan` (`feature: daily_digest`), and after a downgrade daily ones are sent weekly.

- Contents: events added, changed, cancelled or deleted since the last digest, in calendars the user sees and has not hidden, plus events shared with them. Past events and events they added themselves are left out. At most 40 are listed, the rest is counted.
- Whether the user may read an event (`read`) is decided when the digest is built. No changes → nothing is sent.
- Sent through `IUserNotifier` as type `digest`, by email and Telegram. The list in the app leaves it out, because access to the events it names could not be checked again when it is read.

### Notifications in the app

- `GET /notifications` → `{ items: [{ id, type, title, text, link, createdAt, read }], nextCursor, unread }`, newest first. `title` and `text` are in the user's language at the time of sending, `link` is a path of the web app, `unread` counts all unread ones up to 100.
- Notifications about an event are left out, and not counted, while the user cannot read the event (level below `read`, or deleted). A page can therefore be shorter than `limit`.
- `POST /notifications/read` with `{ ids }` or `{ upTo }` (that one and all older ones) → `204`.
- Deleted after 90 days.

### Reminders

`GET /events/{id}/reminders` → `{ eventId, minutesBefore: [10, 60] }`, `PUT` with `{ minutesBefore }` replaces them. They belong to the caller, need `read` on the event (`free_busy` → `403`) and are not visible to anyone else. They apply to every occurrence of a series and continue on the new series after a split.

- At most 5 per event, `0` to `40320` minutes (4 weeks) before the start. All-day events start at midnight in the user's time zone and also take `-1439` to `-1`: `900` is 09:00 the day before, `-540` is 09:00 on the day. Anything else → `400`.
- Reminders go through `IUserNotifier` as type `event_reminder`, so the notification settings decide where they arrive.
- Access, title and times are looked up when the reminder is sent. Who cannot read the event at that moment gets nothing, but keeps the setting.
- Several reminders of one person that are due together for the same occurrence are sent as one. After an outage, reminders of occurrences that started more than 10 minutes ago are dropped.

### Groups (implemented, M1)

Rules: `Core/Groups/GroupPolicy` (pure, unit-tested), use cases: `Application/Groups/GroupService` (permissions.md §6). Every group endpoint answers **404 `not_found`** to non-members (unknown and foreign groups are indistinguishable) and **403 `insufficient_permission`** (+ `required`, `actual` roles) to members whose role is too low.

- `GET /groups?limit&cursor` → `{ items: [group], nextCursor }`: the caller's groups, ordered by creation (UUIDv7 id); `limit` 1–200 (default 50), invalid `limit`/`cursor` → `400 validation_failed`.
- `POST /groups { name, description? }` → `201` + `Location` + `ETag`: the creator becomes `owner` and **billing owner**. Name 1–100 characters (trimmed), description ≤ 1000. Any signed-in user (verification is only needed to invite).
- `GET /groups/{id}` → `{ id, name, description, myRole, billingOwnerId, memberCount, memberListVisibility, frozen, createdAt, updatedAt }` with a strong `ETag` (hash of the representation, like `/me`).
- `PATCH /groups/{id}` (admins and owners): JSON Merge Patch of `name`, `description` (empty string removes it), `memberListVisibility` (`all_members` | `members_and_above`, the latter hides the member list from viewers). `If-Match` required (428/412).
- `DELETE /groups/{id}` (owners only, `If-Match`) → `204`: hard delete; memberships and invites are deleted with the group (FK cascade), every former member's `acl_version` is bumped. Group-owned calendars must be transferred or deleted first (`409 group_has_calendars` with `calendarCount`; the `calendars.owner_group_id` FK is `RESTRICT`, so the rule also holds in the database). Calendar grants naming the group are deleted with it in the same transaction (each affected calendar's `acl_version` is bumped, audited as `calendar.grant.removed_with_group` on the calendar); so are the event overrides naming it (`CalendarGroupLifecycle` → `EventShareRevocation.RemoveGroupOverridesAsync`: `has_overrides`, `acl` sync row, calendar `acl_version`, audited as `event.overrides.removed_with_group` on each event), and the former members' individual shares on the calendars they lose follow through the membership observer.
- `GET /groups/{id}/members?limit&cursor` → `{ items: [{ userId, displayName, email, role, isBillingOwner, joinedAt, etag }], nextCursor }` ordered by user id. Every member sees the list unless `memberListVisibility` is `members_and_above` (viewers: 403); `email` is only filled for admins and owners.
- `PATCH /groups/{id}/members/{userId} { role }` (`If-Match`: the member's `etag`, or `*`) and `DELETE /groups/{id}/members/{userId}` (`If-Match`) — **leaving** is `DELETE` with one's own user id. Rules (`Core/Groups/MembershipPolicy`, permissions.md §6.1): owners manage everyone and assign every role; admins manage members and viewers only and assign at most `member` (admin acting on an admin/owner, or promoting to admin → `403`); members and viewers manage nobody; everyone may leave and lower their own role. The last owner cannot leave, be demoted or removed (`409 last_owner`); the billing owner only after transferring billing (`409 billing_owner_transfer_required`); frozen groups refuse role changes (`409 group_frozen`) but allow removals. Optional `?revokeEventShares=false` keeps the member's individual event shares (permissions.md §4.6, default `true`: removal, leaving and demotion revoke them through `EventShareRevocation`, the production `IGroupMembershipObserver`). Unknown members are `404`.
- `POST /groups/{id}/transfer { userId }` → the group: billing-owner transfer, only by the current billing owner and only to a member with role `owner` (`409 billing_owner_must_be_owner`).
- Every membership change runs in one transaction that bumps the member's `users.acl_version`, calls the `IGroupMembershipObserver`s and touches the group row (always written, even when its values are unchanged; its `xmin` serializes concurrent changes, so e.g. a billing transfer to an owner who is leaving at the same moment cannot both succeed: the later one gets `412`).
- **Invites** (`Application/Groups/GroupInviteService`): `POST /groups/{id}/invites { email?, role, expiresInDays?, maxUses? }` → `201 { invite, url }`. With `email`: a single-use invite emailed to the address (en/de: the account's locale if the address has one, else the inviter's; the response is the same either way — no account enumeration), and it replaces pending invites for that address. Without: an invite **link** (`url` = `{App__PublicBaseUrl}/invite?token=…`, returned only now) with role ≤ `member`, `maxUses` 1–1000 (default 50). Role ≤ what the inviter may assign (owners: any; admins: ≤ `member`); `expiresInDays` 1–30 (default 14 email / 7 link); frozen groups `409 group_frozen`. Creating needs a verified email (`403 email_not_verified`). Tokens: 32 random bytes (base64url), stored as SHA-256 (`group_invites.token_hash`).
- `GET /groups/{id}/invites?limit&cursor` (admins and owners): pending invites `{ id, groupId, kind (email|link), email, role, maxUses, uses, expiresAt, createdBy, createdAt }` — never the token. `DELETE /invites/{id}`: revoke (idempotent; admins only invites with role ≤ `member`; non-members `404`).
- `POST /invites/preview { token }` → `{ groupName, inviterName, role, expiresAt }` (`200`): what the invite page shows before signing in and joining. **Anonymous** (the token is the credential; CSRF header still required like on every unsafe request), rate limited per client IP (`RateLimiting__InvitePreview__*`, 30/min). It reveals nothing else — not the invited address, whether it has an account, the members or the group id; `inviterName` is null when the inviter's account is gone. Unknown, expired, revoked and used-up tokens are `400 token_invalid` alike; previewing does not use the invite.
- `POST /invites/accept { token }` → the group (`200`, `ETag`): needs a **verified** email (`403 email_not_verified`); email invites only for the invited address (`403 invite_email_mismatch`); unknown, expired, revoked and used-up tokens are all `400 token_invalid`; a member accepting again keeps their role; a frozen group takes no new members (`409 group_frozen`, also for invites created before the freeze; auto-join leaves such invites pending). Uses are counted atomically (`UPDATE … WHERE uses < max_uses`), and concurrent joins don't conflict with each other (the group row is touched without a version check). **Auto-join:** confirming an email address (`POST /auth/confirm-email`, or a password reset that confirms it) joins every pending email invite for that address in the same transaction; an unverified account never joins. Covered by backend integration tests (invite → sign-up → verify → joined) and the fullstack e2e suite (`e2e/fullstack/groups.spec.ts`: email invite → sign-up through the invite link → confirmation from Mailpit → member).
- Audit (resource `group`, subject = billing owner): `group.created`, `group.updated`, `group.deleted`, `group.member.role_changed`, `group.member.removed`, `group.member.left`, `group.member.joined` (`after`: user, role, invite, `via` email|link, `automatic`), `group.billing_owner_transferred`, `group.invite.created`, `group.invite.revoked` (before/after; tokens never).
- Plan limits (`IEntitlementService`, the billing owner's plan): creating a group beyond *owned groups* and inviting to or joining a group at *members per group* → `402 plan_limit_reached` with `limit: { key: owned_groups | members_per_group, max, used }`, `plan` and `trialEndsAt` (always present: the UTC end of the reverse trial when `plan` is its `pro`, else `null` — tells trial Pro from paid Pro). An auto-join that hits the limit leaves the invite pending.
- Extension point: `IGroupMembershipObserver` (called in the transaction of every membership change — joined, role changed, removed, left, group deleted); `EventShareRevocation` implements "membership removal revokes event shares" (issue #49).

### Calendars (implemented, M2)

Use cases: `Application/Calendars/CalendarService`; access decisions only through the pure engine (`Core/Permissions`, permissions.md §4.5) via `CalendarAccessLoader`, which builds the engine's inputs from the database (`PrincipalContext` from the caller's memberships, `CalendarAcl` from the calendar row and its grants) — events resolve through the same loader (`EventQueryService`, below). Every calendar endpoint answers **404 `not_found`** when the caller's level is `none` (unknown and invisible calendars are indistinguishable) and **403 `insufficient_permission`** (+ `required`, `actual` calendar levels) when it is visible but too low.

- `GET /calendars?limit&cursor` → `{ items: [calendar], nextCursor }`: every calendar the caller sees (owned by them or one of their groups, granted to them or one of their groups), ordered by creation (UUIDv7 id), each with **`myLevel`**. One query loads the caller's memberships; per page one query loads candidate calendars and one their grants; the engine (`ResolveCalendarLevel`, untraced) decides, and candidates that resolve to `none` (e.g. a role default `none`, a grant whose `minRole` is above the caller's role) are skipped while the page is filled. `limit` 1–200 (default 50).
- `POST /calendars { name, defaultTimeZone, description?, color?, groupId?, groupRoleDefaults?, creatorsManageOwnEvents?, creatorsMayShareExternally? }` → `201` + `Location` + `ETag`. Without `groupId` a personal calendar owned by the caller; with it a group calendar — group admins and owners only (members/viewers `403` with the required group role, non-members `404`). Name 1–100 (trimmed), description ≤ 1000, `color` `#rrggbb` (default `#4f46e5`, stored lowercase), `defaultTimeZone` an IANA id (`422 time_zone_invalid`), `groupRoleDefaults` (group calendars only) `{ admin?, member?, viewer? }` with levels `none` … `manage` (default `manage`/`contribute`/`read`); a creator whose own level would end up below `manage` gets `409 permission_self_lockout`. Counts against the plan subject's `owned_calendars` (the caller, or the group's billing owner) → `402 plan_limit_reached`; the count and the insert run in one transaction under an advisory lock on the subject, so concurrent creations cannot exceed the limit.
- `GET /calendars/{id}` → `{ id, name, description, color, defaultTimeZone, owner: { type: user|group, id }, myLevel, groupRoleDefaults (null for personal calendars), creatorsManageOwnEvents, creatorsMayShareExternally, frozen, createdAt, updatedAt }` with a strong `ETag` (hash of the representation, as the caller sees it).
- `PATCH /calendars/{id}` (`manage`; JSON Merge Patch, `If-Match` required: 428/412) of `name`, `description` (empty removes it), `color`, `defaultTimeZone`, `creatorsManageOwnEvents`, `creatorsMayShareExternally`, `groupRoleDefaults` (partial; never above the caller's level, `AccessPolicy.CanSetRoleDefault`). A change that would leave the caller below `manage` (an admin lowering the admin default) → `409 permission_self_lockout`. Lowering role defaults revokes the individual event shares of the members who lose level (permissions.md §4.6, like lowering a grant; optional `?revokeEventShares=false` keeps them). Frozen calendars (over the plan limit) → `409 calendar_frozen`.
- `DELETE /calendars/{id}` (`owner`: the owning user, or role-owners of the owning group; `If-Match`) → `204`: hard delete with its grants, events and sync log (FK cascade). Frozen calendars may be deleted.
- `POST /calendars/{id}/transfer { groupId?, groupRoleDefaults?, keepGroupAccess?, acceptFreeze? }` (`owner`, `If-Match`; `Application/Calendars/CalendarTransferService`) → the calendar with its new `ETag`. `groupId`: a group where the caller is admin or owner (below `403`, not a member `404`), with `groupRoleDefaults` as on creation; absent or null: the caller takes a group's calendar over. Nobody else can be named, so a calendar never lands on someone's plan unasked; two users hand one over through a group they share. The current owner again → `400`.
  - Events, their overrides, the grants and the share links stay (the new owner sees and revokes the links in the settings). Grants to the new owner are removed (redundant). `keepGroupAccess` (default true) turns the former group's role defaults into `group[minRole]` grants; other role-owners get the admin level. Nobody gains level by that. Whoever loses level loses their individual event shares (permissions.md §4.6).
  - Plan: if the new plan subject has no free `owned_calendars` slot → `409 transfer_would_freeze` with `limit`, `plan` and `trialEndsAt`; with `acceptFreeze: true` the calendar moves and is frozen. The new owner's other calendars are never frozen by a transfer. With a free slot a frozen calendar thaws; with the same plan subject nothing changes.
- **Grants** (`Application/Calendars/CalendarGrantService`, `manage` required; below → 403, none → 404):
  - `GET /calendars/{id}/grants?limit&cursor` → `{ items: [{ id, calendarId, principal: { type: user|group, id, minRole }, principalName, level, createdBy, createdAt, updatedAt, etag }], nextCursor }` ordered by creation; `principalName` is the user's display name or the group's name.
  - `POST /calendars/{id}/grants { principal: { type, id, minRole? }, level }` → `201` + `Location` + `ETag`. Levels `free_busy` … `manage`, never `owner` nor above the caller's level (`AccessPolicy.CanGrant` → `400 validation_failed` with `errors.level`). `minRole` only for groups (default `viewer`). Selectable principals (else `400` with `errors.principal`, unknown ids alike): users who share a group with the caller or already see the calendar; groups the caller belongs to or that already hold a grant on the calendar; never the owner or the owning group (its members get the role defaults). Inviting by email (pending shares) follows with the sharing UI. One grant per principal → `409 conflict`.
  - `PATCH /calendars/{id}/grants/{grantId} { level }` and `DELETE /calendars/{id}/grants/{grantId}` (`If-Match`: the grant's `etag`, or `*`): old and new level within `CanGrant`; a change that leaves the caller below `manage` → `409 permission_self_lockout` (e.g. a manager removing the grant they manage through; the owner can). Frozen calendars refuse new and raised grants (`409 calendar_frozen`); lowering and removing stay allowed (taking access away never waits for a plan upgrade, plans.md "Downgrades").
  - Lifecycle: removing or lowering a grant revokes the individual event shares of the people who lose level through it (permissions.md §4.6, `EventShareRevocation`); optional `?revokeEventShares=false` on `PATCH`/`DELETE` keeps them.
- `acl_version`: `calendars.acl_version` is bumped by changes of `groupRoleDefaults`, the `creators*` settings and every grant change; a grant change also bumps the `acl_version` of the user or group it names, a change of `groupRoleDefaults` that of the owning group (`AclVersions`). Creating a calendar bumps its owner's (user or group) `acl_version`; deleting one bumps the owner's and those of the users and groups its grants and its events' overrides named (their calendar lists and "Shared with me" change). The full list of mutations and what each bumps: [M2 review](../reviews/2026-10-m2-review.md#2-mutation-paths-change-log-and-acl_version).
- Audit (resource `calendar`, subject = the plan subject): `calendar.created`, `calendar.updated` (before/after; permission settings under `aclRelevant`), `calendar.deleted`, `calendar.transferred` (before/after `{ owner, frozen, groupRoleDefaults }`, subject = the new plan subject), `calendar.grant.created`, `calendar.grant.updated`, `calendar.grant.removed` (before/after `{ grantId, principal, level }`), `calendar.grant.removed_with_group` (the named group was deleted).

### My calendar prefs (implemented, M3)

The personal overlay (`user_calendar_prefs`, `Application/Calendars/CalendarPrefsService`): `GET /me/calendar-prefs` → `{ items: [{ calendarId, hidden, color, etag }] }` (only calendars with a stored overlay; may include calendars the caller no longer sees — show only those of `GET /calendars`); `GET /calendars/{id}/prefs` → the overlay or the defaults (`hidden: false`, `color: null` = the calendar's color) with `ETag`; `PUT /calendars/{id}/prefs { hidden, color? }` replaces it (`If-Match`: the ETag/`etag`, or `*`; 428/412; `color` `#rrggbb` or null, else `400`). Any level ≥ `free_busy` (`none` → `404`), frozen calendars included; personal only, so neither audited nor ACL-relevant. Rows go with the calendar and the account (FK cascade).

### Share links (implemented, M4)

Anonymous links to a calendar (permissions.md §3, `Application/Calendars/ShareLinkService`); their holders see it through the feed `/ical/v1/s/{token}.ics` as the `anonymous` principal with the link's level as ceiling ([ical-caldav.md §1](ical-caldav.md#1-ical-subscription-feeds-mvp)). Calendar `manage` required (below → `403`, none → `404`).

- `GET /calendars/{id}/share-links` → `{ items: [{ id, calendarId, level, label, expiresAt, createdBy, createdAt, lastUsedAt }] }`: links that are not revoked (expired ones too), by creation — never the secret.
- `POST /calendars/{id}/share-links { level, label?, expiresInDays? }` → `201 { shareLink, token, url, webcalUrl }`: `level` `free_busy` or `read` (`AccessPolicy.CanCreateShareLink`, else `400 validation_failed`), `label` ≤ 100, `expiresInDays` 1–3650 (absent = never). The secret (32 random bytes, base64url) and its URLs are returned only now; only the SHA-256 is stored. Needs a verified email (`403 email_not_verified`); frozen calendars `409 calendar_frozen`; at most 20 active links per calendar (`409 conflict`).
- `DELETE /share-links/{id}` → `204`: revokes (idempotent; also in frozen calendars). The feed answers `404` at once. Unknown links and calendars without a level: `404`.
- Effects: `calendars.acl_version` bumped; audit on the calendar (`calendar.share_link.created`, `calendar.share_link.revoked`, before/after `{ shareLinkId, level, label, expiresAt }`, never the secret).

### Events (implemented, M2)

Use cases: `Application/Events/EventService`; reads only through the permission-aware **`EventQueryService`** (the single choke point of permissions.md §8): it loads the event, builds the engine inputs (`CalendarAccessLoader.FindAclAsync` for the calendar ACL — without a level check, because event overrides may reach people whose calendar level is `none` — and `IEventOverrideSource` — the `event_overrides` table — for overrides, asked only for events with `has_overrides`) and resolves the caller's level with `PermissionEngine.ResolveLevel`. New rows and the sync log go through **`EventWriter`**; the architecture test `EventAccessTests` fails on any other use of `DbSet<Event>` (`IAppDbContext.Events`, `Set<Event>()`, fields/properties of that type, also inside lambdas and LINQ expressions). Every event endpoint answers **404 `not_found`** when the caller's level is `none` — also for transparent events seen at `free_busy` (permissions.md §2.1) — and **403 `insufficient_permission`** (+ `required`, `actual` event levels; for creating: calendar levels) when it is visible but too low.

- `POST /events { calendarId, title, start, end, description?, location?, url?, status?, transparency?, color?, categories?, uid?, recurrence? }` → `201` + `Location` + `ETag`: needs `contribute` on the calendar. `start`/`end`: `{ dateTime, timeZone? }` (wall clock `yyyy-MM-ddTHH:mm[:ss]` without offset, sub-seconds dropped; zone default: the calendar's `defaultTimeZone`; `end.timeZone` may be left out and must otherwise equal the start's — one zone per event) or `{ date }` (all-day, end exclusive, after the start); both must be the same kind. A local time in a DST gap is **shifted forward** by the gap (the shifted wall clock is stored) and an ambiguous one (DST overlap) takes the **earlier offset**; both are reported in the response's `warnings: [{ code: time_shifted_dst_gap | time_ambiguous_earlier_offset, field: start|end, message, requested, resolved, utc }]` (create/update responses only; not part of the ETag). Title 1–500 (trimmed), description ≤ 20,000, location ≤ 1000, `url` absolute http(s) ≤ 2000, `status` `confirmed` (default) | `tentative` | `cancelled`, `transparency` `opaque` (default) | `transparent`, `color` `#rrggbb` (default: the calendar's), `categories` ≤ 20 × ≤ 50 characters without commas, `uid` (default `{id}@scalenderplus`): 1–255 printable ASCII without spaces, quotes, backslashes, commas or semicolons, unique among the calendar's live events (`409 uid_conflict`; checked under an advisory lock on the calendar). Unknown zone → `422 time_zone_invalid` (`errors["start.timeZone"]`); frozen calendars → `409 calendar_frozen`. A `recurrence` makes the event a series (see "Recurring events" below).
- `GET /events/{id}` → the event with a strong `ETag` (hash of the representation as the caller sees it, so it changes with the caller's level too).
- `PATCH /events/{id}` (`edit`; JSON Merge Patch, `If-Match` required: 428/412): absent or `null` members stay unchanged (except `recurrence: null`, which stops a series — see below); an empty `description`, `location`, `url` or `color` and an empty `categories` list remove the value. `start` and/or `end` re-resolve the times (a missing end keeps its wall clock and follows the start's zone; switching between timed and all-day needs both). `sequence` (iCalendar SEQUENCE) is incremented when times or status change. The row's `xmin` guards the save: a concurrent change answers `412`.
- `DELETE /events/{id}` (`edit`, `If-Match`; also in frozen calendars — cleanup, plans.md) → `204`: **soft delete** (`deleted_at`; the row stays for sync and restore, its UID becomes free again). Deleting a calendar deletes its events and sync log with it (FK cascade).
- `POST /events/{id}/move { targetCalendarId }` (`If-Match` with the event's ETag: 428/412) → `200` with the event as seen in its new calendar (`Application/Events/EventMoveService`, permissions.md §4.6): event level `manage` (else `403`), the target visible (else `404`) with `Lc ≥ contribute` (else `403` with calendar levels), not the same calendar (`400`), the target not frozen (`409 calendar_frozen`; moving **out** of a frozen calendar is allowed — cleanup, plans.md "no move-in"). The overrides travel and are re-validated with `OverridePolicy.InvalidInTarget` as if the mover set them in the target → `409 override_invalid_in_target` with `violations: [{ principal, level, reason: no_override_rights_in_target | external_sharing }]` (the mover removes them first or asks a manager of the target). A target with another plan subject counts them (`402 plan_limit_reached`, under its lock); the UID must be free among the target's live events (`409 uid_conflict`, under the calendar's advisory lock). Effects: `calendar_changes` `delete` in the source and `upsert` in the target, both calendars' `acl_version` and those of the principals the overrides name bumped, audit `event.moved` (before/after `{ calendarId }`, recorded for both plan subjects when they differ). The creator stays the creator.
- **Sync log**: every create/update/delete appends `calendar_changes (calendar_id, event_id, change: upsert|delete)` in the same transaction, every change of an event's overrides an `acl` row (the future `/changes`, CalDAV `sync-collection` and webhooks read it).
- Audit (resource `event`, subject = the calendar's billing subject): `event.created`, `event.updated` (before/after), `event.deleted`, `event.moved`, `event.overrides.changed`.

### Search and categories (implemented, M7)

- `GET /events/search?q=&limit=` → `{ items: [event], truncated }`. `q` has 2–200 characters and at most 10 words; every word must occur in title, description or location as a word **prefix**, ignoring case and accents (no stemming, no matches inside a word). `limit` 1–100 (default 25). Upcoming events come first (by start), then past ones (latest first). A series appears once: as its next occurrence (its last one when it is over), or as the modified occurrence when only that one matches.
- Only events with `Le ≥ read` match (`EventQueryService.SearchAsync`): the SQL narrows the candidates, the engine decides. Events seen as busy neither appear nor change `truncated`, so a query cannot probe their titles.
- `GET /events/categories` → `{ items: [name] }`: distinct names ignoring case, sorted, at most 500, from events with `Le ≥ read`.
- `GET/PUT /me/event-filter` → `{ categories, etag }` (`If-Match` required on `PUT`: 428/412; at most 50 names of ≤ 50 characters, an empty list removes the filter). It is a view setting stored in the account: clients apply it (ignoring case; busy events are hidden while it is active), `GET /events` is not filtered.
- Categories belong to the event or series; a single occurrence cannot have its own.

### Recurring events (implemented, M2-E)

Storage and expansion: data-model.md §9; use cases `EventService` (create, "all"), `EventOccurrenceService` ("this", "this and following"); expansion in `Core/Recurrence` (in-house, see data-model.md §9 for why not Ical.Net).

- **Series**: `recurrence: { rrule, rdates?, exdates? }` on `POST /events` and `PATCH /events/{id}`. `rrule` (an `RRULE:` prefix and letter case are accepted; stored and returned in canonical form): `FREQ` `DAILY` | `WEEKLY` | `MONTHLY` | `YEARLY`, `INTERVAL` (1–1000), `COUNT` (1–5000) or `UNTIL` (not both; a date, a UTC date-time, or a floating date-time read in the series' zone — stored as UTC for timed and as a date for all-day series; before the start → `422 recurrence_invalid`), `BYMONTH`, `BYMONTHDAY` (±1–31; not with `WEEKLY`), `BYDAY` (ordinals like `2MO`/`-1FR` only for `MONTHLY`/`YEARLY`), `BYSETPOS` (with another `BY` part) and `WKST`. Sub-daily `FREQ`, `BYHOUR`/`BYMINUTE`/`BYSECOND`, `BYYEARDAY`, `BYWEEKNO`, `RSCALE`/`SKIP` and `X-` parts → `422 recurrence_not_supported`; other malformed values → `422 recurrence_invalid` (both with `errors["recurrence.rrule"]`). `rdates` (≤ 100, not before the start) and `exdates` (≤ 1000): wall clock in the series' zone (`2026-11-09T18:00:00`) for timed series, dates for all-day series (`errors["recurrence.rdates"]` / `["recurrence.exdates"]`). The start/end are the **first occurrence**, which always counts (RFC 5545); occurrences keep its local time across DST and its exact duration (all-day: its number of days).
- **Representation**: series masters carry `recurrence { rrule, rdates?, exdates? }`, `exceptions: [{ recurrenceId, cancelled?, title?, coverTitle?, description?, location?, status?, transparency?, start?, end? }]` (absent members inherit; busy projection: only exceptions that change what busy viewers see — cancelled, moved, with their own `transparency` or `coverTitle` — with `recurrenceId`, `cancelled`, `coverTitle`, `transparency`, `start`, `end` only, and a transparent occurrence without its times and cover title, since `free_busy` viewers never see "free" time) and `relatedTo` (the UID of the series a split started from). The series' `ETag` covers master and exceptions: it is the `If-Match` of every series and occurrence change.
- **Recurrence ids** (iCalendar RECURRENCE-ID, the original start of an occurrence): the UTC instant for timed series (`2026-11-09T17:00:00Z`; also `20261109T170000Z`), the date for all-day series (`2026-11-09`). Stored as the nominal wall clock in the series' zone (data-model.md §9). An occurrence's id is `{eventId}:{recurrenceId}`.
- **Window** (`GET /events`): without `expand` a series is returned **once as its master** when at least one occurrence overlaps the window (sync clients); with `expand=occurrences` every occurrence overlapping the window (exceptions applied, cancelled ones left out, moved ones where they moved to), each with `occurrenceId`, `recurrenceId`, `recurrence`, `modified` (true when it differs from the series) and `etag` = the series' ETag (calendar views). Single events are the same in both modes. The level is resolved **once per series** (exceptions have no ACL of their own); a transparent occurrence is still hidden from `free_busy` viewers. Caps: ≤ 1,000 occurrences per series and window, ≤ 5,000 items per response (`truncated: true`; beyond 5,000 candidate rows the response is the complete prefix up to the first row left out). Other `expand` values → `400`.
- **This occurrence**: `PATCH /events/{id}/occurrences/{recurrenceId}` (`edit` on the series, JSON Merge Patch, `If-Match` of the series: 428/412) with `title`, `description`, `location`, `status`, `transparency`, `start`, `end` (same kind and zone as the series, else `400`; a missing end keeps its wall clock). Stored as an exception keyed by the recurrence id; a value equal to the series' inherits again (an exception without overrides is removed), an empty `description`/`location` removes it for this occurrence. → `200` with the occurrence, `ETag` header = the series' new ETag. `DELETE /events/{id}/occurrences/{recurrenceId}` (`If-Match`) → `204`: cancels the occurrence (exception with `cancelled`, exported as EXDATE). Not a series, no such occurrence, or a cancelled one → `404` (restoring a cancelled occurrence comes with the UI, M3).
- **This and following**: `POST /events/{id}/split { recurrenceId, …merge patch of the series… }` (`edit`, `If-Match` of the series) → `201` + `Location` with the new series: the original ends before the occurrence (`UNTIL` = its start − 1 s, all-day: the day before; a `COUNT` rule keeps the occurrences before as its `COUNT`), the new series (new id, UID `{id}@scalenderplus`, `relatedTo` = the original's UID) starts at the occurrence with the **original's creator** (an `edit` user who splits gains no creator floor, permissions.md §4.6), its later `rdates`/`exdates` and exceptions, the rest of a `COUNT`, a **copy of its overrides** (authors kept; no plan check: no new privacy decision) and then the patch applied like "all" below. The first occurrence → `400` (edit the series); so are an extra date (`rdate`, not an occurrence of the rule) and an occurrence shifted by a DST gap — the new series' start anchors its rule (weekday, day of month, time of day), so the following occurrences would move. Sync log: `upsert` of both, `acl` for the new one when overrides were copied (calendar and named principals' `acl_version` bumped); audit `event.split` (original, with `newEventId`) and `event.created` (new, with `splitFrom`).
- **All occurrences**: `PATCH /events/{id}` on the series. When the first occurrence moves in wall clock (e.g. 18:00 → 19:00, or Monday → Tuesday), exception keys — and `rdates`/`exdates` unless `recurrence` is given — shift by the same amount; moved exceptions keep their own times. Exceptions that then match no occurrence (a shorter rule, a weekday the rule excludes), all of them when the series switches between timed and all-day, and all with `recurrence: null` (single event again: the first occurrence) are **dropped** and listed in the response's `droppedExceptions` (recurrence ids before the change). `sequence` increases when times, status or recurrence change; exception changes increase it on time/status changes and cancellations.
- Audit: `event.occurrence.updated`, `event.occurrence.cancelled` (before/after: the exception), `event.split`; `event.created`/`event.updated` snapshots include `recurrence` and the number of exceptions.

### Event overrides (implemented, M2)

Use cases: `Application/Events/EventOverrideService`, rules in `Core/Permissions/OverridePolicy` (permissions.md §4.4). Overrides are read and changed only by **floor holders** — event level `manage`: calendar managers/owners on every event, the creator while the creator floor applies (`creatorsManageOwnEvents`, `Lc ≥ contribute`). Who else sees the event gets `403 insufficient_permission` (`required: manage`), everyone else `404`. Rationale: the list names people (`user:Eve → read` reveals Eve) and groups; those who may change the set need it, readers and editors do not (they see their own reason through the explainer).

- `GET /events/{id}/overrides` → `{ eventId, items: [{ principal: { type: user|group|anonymous|everyone, id?, minRole? }, principalName?, level, createdBy, createdAt }], etag }` + `ETag` (ordered: users, groups, anonymous, everyone; the ETag covers principals and levels only).
- `PUT /events/{id}/overrides { overrides: [{ principal, level }] }` (`If-Match` required: 428/412) → `200` with the new set: **atomic replace** (an empty list removes all). Levels `none | free_busy | read | edit`; malformed entries (unknown type or level name, a group without id, a role on a user) → `400 validation_failed`. The set is validated by `OverridePolicy.EvaluateChange` with the calendar levels of the named users (computed by the engine from their memberships): `manage`, the same principal twice, a group the actor may not select (§4.4) or a `user` the actor may not select — added users must see the calendar or share a group with the actor; unknown ids answer the same, pending email shares come later — → `422 override_invalid` (+ `violations: [{ principal, level, reason: level_too_high | duplicate_principal | group_not_selectable | user_not_selectable }]`, `errors.overrides`); external sharing without the right to it → `403 external_sharing_not_allowed` (+ `violations` with `reason: external_sharing | removal_exposes_external_share`). Unchanged and lowered entries are not re-checked. Frozen calendars accept removals and lowerings only (`409 calendar_frozen`). Then the plan of the calendar's billing subject: `402 plan_limit_reached` for `overrides_per_event` or `events_with_overrides` (active = not ended, `PlanLimits.IsActive`; counted under an advisory lock on the billing subject; removals always pass).
- Effects in the same transaction (only when the set changes): `events.has_overrides`, `calendars.acl_version` and the `acl_version` of every user/group whose entry was added, changed or removed, a `calendar_changes` row `acl` (sync clients re-resolve the event; where it now resolves to `none` for them it is a delete), audit `event.overrides.changed` (before/after `{ overrides: ["user:{id} → read", …] }`). Replacements of one event are serialized by an advisory lock on the event.

### Access explainer (implemented, M2)

`GET /events/{id}/access/explain[?userId=]` (`Application/Events/EventAccessExplainer`) → `{ eventId, calendarId, user: { id, displayName? }, calendarLevel, level, hiddenAsTransparent?, steps: [{ kind, principal?, principalName?, role?, calendarLevel?, eventLevel?, tier?, decisive?, applied?, resourceId? }] }`. `steps` is the engine's trace (`PermissionEngine.Resolve`) unchanged, kinds in snake case (`share_link`, `calendar_owner`, `grant_matched`, `group_role_default`, `calendar_result`, `inherited_from_series`, `manager_floor`, `creator_floor`, `creator_floor_disabled`, `creator_floor_lapsed`, `base_level`, `override_matched`, `no_matching_override`, `override_applied`, `restrict_only`, `override_cap`, `link_ceiling`, `result`); `level` is the effective level (`hiddenAsTransparent: true` when the engine gives `free_busy` but the event is transparent and therefore hidden).

- Without `userId` (or with one's own id): everyone who sees the event explains their own level; level `none` → `404`.
- Another user: the caller needs calendar `manage`/`owner` on the event's calendar (they see its grants and overrides anyway; creators with only the creator floor do not) → else `403 insufficient_permission` with calendar levels. The user must be someone the caller can see — in the calendar's audience (`Lc ≥ free_busy`), named by a `user` override of the event, or sharing a group with the caller; anyone else and unknown ids → `404` (no account or membership leaks). The trace only contains what matched the explained user (their grants and role default, overrides matching them).
- The UI renders it as "Why can X see this?" (M3). Floors stop the trace (engine review P5): the floor step is the answer for managers and creators.

### Attendees and RSVP (implemented, M7)

Internal users only (`Application/Events/EventAttendeeService`). An invitation covers the whole event; for a series, all occurrences. Splitting a series copies attendees with their answers; moving an event keeps them.

- `GET /events/{id}/attendees` (event level `read`) → `{ eventId, items: [{ userId, displayName, optional, status, respondedAt? }] }`, by name; `status`: `needs_action`, `accepted`, `declined`, `tentative`.
- `POST /events/{id}/attendees` `{ userIds, optional? }` (event level `edit`, verified email) → the list. People already invited are left as they are; at most 200 per event. Anyone who cannot read the event gets a `user → read` override with the invitation. That needs event level `manage`, otherwise `403 insufficient_permission` with `required: manage` (the same for unknown ids), and follows the rules of `PUT …/overrides` (`422 override_invalid`, `403 external_sharing_not_allowed`, `402 plan_limit_reached`). The request is atomic. Frozen calendars: `409 calendar_frozen`.
- `DELETE /events/{id}/attendees/{userId}` (event level `edit`, or oneself) → `204`. The override that came with the invitation goes too if the caller has event level `manage` and the entry is still `read`; otherwise it stays. An entry that existed before the invitation always stays.
- `POST /events/{id}/rsvp` `{ response: accepted | declined | tentative }` → the list; can be repeated, also in frozen calendars. `404` when not invited.

Attendees are not part of the event representation and do not change its `ETag`. Changing the event's time keeps the answers.

Notifications (`IUserNotifier`): the invited person gets `event_invite`. Everyone invited who has not declined gets `event_change` when the time, repetition or location of the event or of one date changes, or when it is cancelled or deleted. Whoever made the change gets nothing, and nothing is sent for past events, moves to another calendar or people who can no longer read the event. Changes from CalDAV clients count too, except those of single dates of a series; changes by a calendar subscription do not.

### Event representation (excerpt)

```json
{
  "id": "0192f2c4-…",
  "calendarId": "0192f2a1-…",
  "uid": "0192f2c4-…@scalenderplus",
  "title": "Board meeting",
  "start": { "dateTime": "2026-11-02T18:00:00", "timeZone": "Europe/Berlin", "utc": "2026-11-02T17:00:00Z" },
  "end":   { "dateTime": "2026-11-02T20:00:00", "timeZone": "Europe/Berlin", "utc": "2026-11-02T19:00:00Z" },
  "allDay": false,
  "description": "…", "location": "…", "url": "…", "status": "confirmed", "transparency": "opaque",
  "color": "#4f46e5", "categories": ["board"],
  "myLevel": "read",
  "hasOverrides": true,
  "sequence": 0,
  "createdBy": { "id": "…", "displayName": "Adam" },
  "createdAt": "…", "updatedAt": "…"
}
```

(series add `recurrence`, `exceptions`, `relatedTo`; occurrences `occurrenceId`, `recurrenceId`, `modified` — see "Recurring events"; capabilities follow from `myLevel`: `edit` and `manage` may change the event, `manage` also its overrides and moves it; `GET /events/{id}/access/explain` gives the reason.) List items also carry `etag` (the `ETag` of `GET /events/{id}`); members that are null are omitted.

For `free_busy` events the API returns only `id`, `calendarId`, `start`, `end`, `allDay`, `transparency`, `myLevel` (and `sharedWithMe` when true, `coverTitle` when set), with `"title": null` and `coverTitle` when set — the client renders the `coverTitle`, else the cover title, else the localized "Busy". `read` and above get both `title` and `coverTitle`. `read` and above get `title` and `coverTitle` (nullable, max 200 chars, settable with `edit`; [privacy-levels.md §5](privacy-levels.md#5-cover-titles)). Fields are **omitted server-side**, never sent and hidden client-side; transparent events are not returned at all.

### Event window (implemented, M2)

`GET /events?from&to[&calendarIds=…][&timeZone=…]` → `{ items: [event], truncated }` — **not paged** (api.md §1), bounded instead:

- `from`/`to`: RFC 3339 instants, the window is `[from, to)`, `to` after `from` and at most **13 months** later (else `400 validation_failed` with `errors.from`/`errors.to`).
- Scope: every calendar the caller sees (`GET /calendars`), plus "Shared with me" — events whose overrides name the caller in calendars they cannot see (`user`/`group` entries above `none` naming the caller or one of their groups: one query with the window's bounds and an `EXISTS` over the index `event_overrides(principal_type, principal_id)`, at most 5,000 such events; such items carry `sharedWithMe: true`, the UI groups them into the virtual "Shared with me" calendar). `calendarIds` (repeatable, ≤ 200) narrows it; unknown or invisible ids are ignored (empty result, no existence leak).
- Each event is resolved by the engine (untraced `ResolveLevel`, ≈ 40 ns per event): `none` is left out, `free_busy` items are the busy projection (and transparent events are left out for them), the rest carry their details and `etag`. Every item has `myLevel`.
- **All-day events** are dates: with `timeZone` (IANA, else `422 time_zone_invalid`) an all-day event is returned when its dates overlap the window *in that zone* (so a viewer in UTC−10 and one in UTC+13 both see a 2 November event on their 2 November, and not on their 1 or 3 November); without it, every all-day event whose dates overlap the window in *some* zone (UTC−12 … UTC+14) is returned and the client places it. The database pre-selects them through their padded `start_utc`/`end_utc` (data-model.md §4).
- Order: by `start.utc` (all-day: the padded start), then id. At most **5,000** events: beyond, the first 5,000 are returned with `truncated: true` (query a smaller window).
- Queries (permissions.md §8): the caller's memberships, candidate calendars, their grants, then **one SQL query** over the GiST index `(calendar_id, occurs_range)` — a `LATERAL` join per visible calendar so both index columns are used (`EventQueryService.WindowSql`) — plus overrides only for events with `has_overrides` and one lookup of creator names. With 100,000 events in 20 calendars (10 visible, ≈ 1,000 events a month), a month takes ≈ 2.5 ms in PostgreSQL and p95 ≈ 80 ms end to end on a developer machine (`EventWindowPerformanceTests`: EXPLAIN must show the GiST index; the 150 ms budget is asserted locally, CI only logs it and asserts a 1 s ceiling because shared runners are too noisy for a tight timing assertion).
- `expand=occurrences` returns series as their occurrences (`occurrenceId = {eventId}:{recurrenceId}`) for calendar views; without `expand` series masters (for sync clients) — see "Recurring events". The candidate query orders by the start of `occurs_range` (a series' earliest occurrence).

### ICS upload (implemented, M4)

One-time import of an `.ics` file into a calendar ([ical-caldav.md §2](ical-caldav.md#2-ics-import), `Application/Import/IcsImportService`): `POST /calendars/{id}/ics-upload?dryRun=true|false` with the file as the body (`Content-Type: text/calendar`, UTF-8; other types `415 unsupported_media_type`). `dryRun` defaults to `true` (preview); the commit sends the same file again with `dryRun=false` — the api keeps nothing between the two.

- Needs calendar level `contribute` (creating events; below → `403`, none → `404`), a verified email (`403 email_not_verified`) and a calendar that is not frozen (`409 calendar_frozen`). At most 5 MB (`413 payload_too_large`) and 5,000 VEVENTs (`422 ics_too_many_events` + `limit: { max }`); not iCalendar → `422 ics_invalid`; a file whose planning takes longer than 10 seconds (thousands of long `COUNT` series) → `422 ics_too_complex`.
- `200 { calendarId, dryRun, counts: { total, created, duplicates, skipped, series, modifiedOccurrences, cancelledOccurrences }, warnings: [{ code, count }], items: [{ uid, title, start, end, allDay, rrule, modifiedOccurrences, cancelledOccurrences, action: create|duplicate|skip, reason, warnings }] }` — the same report for preview and commit (`created` = would be created in a preview). Items are the file's events in file order (a series once). Reasons: `exists`, `duplicate_in_file` (duplicates); `start_missing`, `time_invalid`, `recurrence_not_supported`, `recurrence_invalid`, `cancelled` (skipped). Warnings: `time_zone_unknown`, `floating_time`, `title_missing`, `truncated`, `url_invalid`, `private_event`, `end_before_start`, `time_adjusted_dst`, `uid_generated`, `dates_capped`, `rdate_period_ignored`, `occurrence_not_found`, `occurrence_ignored`, `orphan_occurrence`, `unsupported_components`.
- Dedupe by UID: an event whose UID a live event of the calendar has is a duplicate — re-uploading a file creates nothing; existing events are not updated. The uploader is the creator of every event; no overrides are set; no plan limit applies.
- Effects (commit): events and exceptions inserted in one transaction under the calendar's advisory lock, one `calendar_changes` upsert per event, one audit record `calendar.ics_imported` (resource `calendar`, after: the counts).

### ICS subscriptions

A calendar subscribes to an external `.ics` URL ([ical-caldav.md §2](ical-caldav.md#2-ics-import), `Application/Subscriptions`). Everything needs level `manage` (below: `403`, none: `404`); all writes except `DELETE` need a verified email.

- `GET /calendars/{id}/ics-subscriptions` → `{ items, minIntervalMinutes }`. An item has `name`, `host` (never the URL), `intervalMinutes`, `enabled`, `lastRunAt`, `lastSuccessAt`, `lastError`, `nextRunAt` and `eventCount`.
- `POST /calendars/{id}/ics-subscriptions/preview { url }` → the report of an upload's dry run; stores nothing. `422 ics_fetch_failed` carries `reason`: `unreachable`, `timeout`, `blocked_address`, `redirect`, `access_denied`, `not_found`, `http_error`, `too_large`.
- `POST /calendars/{id}/ics-subscriptions { url, name?, intervalMinutes? }` → `201`; the first sync is queued at once. `url` is http(s) or webcal, without credentials (`400`). `402 plan_limit_reached` (`ics_subscriptions`), `409 calendar_frozen`, `409 conflict` for a URL the calendar already has.
- `PATCH /ics-subscriptions/{id} { name?, intervalMinutes?, enabled? }` (no `If-Match`: single settings, last write wins). Resuming syncs at once.
- `POST /ics-subscriptions/{id}/sync` → `202`; `lastRunAt` changes when it is done. Paused: `409 conflict`.
- `DELETE /ics-subscriptions/{id}?keepEvents=` → `204`.
- `lastError` is a fetch `reason` or `not_ics`, `too_many_events`, `too_complex`, `calendar_frozen`, `creator_lost_access`.
- Preview, create and sync now share a limit of 30 requests per hour and user (`RateLimiting__ExternalFetch__*`).
- Audit on the calendar: `calendar.ics_subscription.created|updated|deleted` (with the host only).

### Feeds (implemented, M4)

Personal iCal feed links (`Application/Feeds/FeedTokenService`) and the feeds (`FeedService`), specified in [ical-caldav.md §1](ical-caldav.md#1-ical-subscription-feeds-mvp). Every signed-in user manages only their own links (others' and revoked ones are `404`); no verified email needed (a feed shows only what the user sees anyway).

- `GET /feed-tokens` → `{ items: [feedToken] }`, `GET /feed-tokens/{id}` → the link with `ETag`. A link is `{ id, scope (calendar | aggregate | shared_with_me), calendarId, name, labelMode (prefix_emoji | prefix_emoji_both | suffix_text | description_only | none), includePastDays, needsNewLink, lastUsedAt, rotatedAt, createdAt, updatedAt, etag }` — never the secret.
- `POST /feed-tokens { scope, calendarId?, name?, labelMode?, includePastDays? }` → `201 { feedToken, token, url, webcalUrl }` (`Cache-Control: no-store`): `calendarId` required for `calendar` (a calendar the caller sees, else `404`) and refused otherwise (`400`); `labelMode` default `prefix_emoji`, `includePastDays` 0–365 (default 90), `name` ≤ 100. `url` = `{App__PublicBaseUrl}/ical/v1/{token}.ics`, `webcalUrl` the same with `webcal://`. The secret is returned only here and by the rotations; only its SHA-256 is stored. At most 50 active links (`409 conflict`).
- `PATCH /feed-tokens/{id}` (JSON Merge Patch of `name` — empty removes it —, `labelMode`, `includePastDays`; `If-Match` required: 428/412; the ETag ignores `lastUsedAt`, so polling never breaks an edit) → the link. The URL stays.
- `DELETE /feed-tokens/{id}` → `204`: revoked; the URL answers `404` at once, also over a cached render.
- `POST /feed-tokens/{id}/rotate` → `{ feedToken, token, url, webcalUrl }`: a new secret, settings kept, old URL `404` at once; clears `needsNewLink`. `POST /feed-tokens/rotate-all` → `{ items: [those] }` for every active link.
- `POST /auth/reset-password { …, rotateFeedTokens: true }` rotates every link without showing the secrets (§3.1): `needsNewLink: true` until rotated.
- Audit (resource `feed_token`, subject = the owner): `feed_token.created`, `feed_token.updated`, `feed_token.revoked`, `feed_token.rotated` (`after.reason`: `user`, `rotate_all`, `password_reset`) — never secrets or hashes.
- The feeds `GET /ical/v1/{token}.ics` and `GET /ical/v1/s/{token}.ics` are anonymous (the secret is the credential; listed in the authorization matrix as public), outside `/api/v1`: `200 text/calendar; charset=utf-8` with a weak `ETag` (the hash of the body, [ical-caldav.md §1.4](ical-caldav.md#14-caching-etags-and-performance)), `Last-Modified`, `Cache-Control: private, max-age=300` (gzip/brotli), `304` for a matching `If-None-Match` / `If-Modified-Since`, `404` (unknown, revoked, expired, malformed) and `410` (owner being deleted) as short `text/plain` bodies — not problem details, whose `instance` would echo the secret —, `429 rate_limited` (problem, `Retry-After`) beyond 60 requests per hour per feed token (burst 10) or 600 per hour per client IP over all feeds.

### Administration (implemented, M8)

`Application/Administration`, `Api/Administration`. An **admin** is an account with `users.is_admin`, set only on the server (`admin grant <email>`, `admin revoke <email>` with the api image), never through the api. Every `/admin` operation reads the role from the database: everybody else gets `404 not_found`, an admin without two-factor authentication `403 two_factor_required`. Only cookie sessions count, whatever other credentials an admin has. The console shows accounts, numbers and reports, never contents of calendars or events.

- `GET /admin/overview` → `{ users, newUsers (7 days), suspendedUsers, openAbuseReports }`.
- `GET /admin/users?search&suspended&limit&cursor` (newest first; `search` matches parts of email address and name) and `GET /admin/users/{id}` → the account with its plan and the numbers of calendars, groups, memberships and share links.
- `POST /admin/users/{id}/suspend { reason }` and `/unsuspend` (idempotent, audited). Suspended: sign-in answers `403 account_suspended` (only with the right password, otherwise `401 invalid_credentials` as for anybody), sessions end within a minute (security stamp), API tokens answer `403 account_suspended` and app passwords `401`, personal feeds and the share links the account created or that belong to its calendars answer `404`. Nothing is deleted, and other members keep seeing its events. Admins: `409`.
- `POST /abuse-reports { url, reason, details?, email? }` → `202`: anonymous. `url` is the address of a share link's feed or of the page that embeds it (`/embed/calendar#{secret}`), `reason` `spam`, `phishing`, `illegal` or `other`. `404` when no active link has the address. Neither the address nor the sender's IP is stored; more than 20 open reports about one link are dropped. The first open report about a link sends an email to `Abuse__NotifyEmail` (if set; it says only that there is a report). The page `/report-abuse#url=…` prefills the address; it is in the fragment because it contains the link's secret.
- `GET /admin/abuse-reports?resolved&limit&cursor` and `POST /admin/abuse-reports/{id}/resolve { resolution: dismissed | taken_down, note? }`: `taken_down` (note required) revokes the link and closes all open reports about it. Resolving deletes the reporter's text and email address. Already resolved: `409`.
- `GET /admin/features`, `PUT /admin/features/{key} { enabled }`: feature switches `sign_up`, `share_links` (creating), `ics_import`; default on. A switched-off feature answers `403 feature_disabled`. `Features__{key}` set by the deployment wins and locks the switch (`409`).

### App passwords

Credentials of calendar apps that connect over CalDAV (`Application/CalDav/AppPasswordService`, [ical-caldav.md §3](ical-caldav.md#3-caldav-server)). Every signed-in user manages only their own (others' and revoked ones are `404`).

- `GET /app-passwords` → `{ items: [{ id, name, lastUsedAt, createdAt }], serverUrl }`; `serverUrl` is what the user enters in the app, together with their email address.
- `POST /app-passwords { name }` → `201 { appPassword, password }` (`Cache-Control: no-store`): `name` 1–100 characters. The secret is returned only here. At most 25 active ones (`409 conflict`).
- `DELETE /app-passwords/{id}` → `204`: the app can't sign in any more.
- `POST /auth/reset-password` revokes all of them.
- Audit (resource `app_password`, subject = the owner): `app_password.created`, `app_password.revoked`.

## Connected CalDAV accounts

Accounts on external CalDAV servers and the calendars linked from them (`Application/CalDav/CalDavConnectionService`, [ical-caldav.md §4](ical-caldav.md#4-caldav-client)). Every user manages only their own (others' are `404`). Everything except `GET /caldav-connections` and the `DELETE`s needs a verified email; requests that ask the other server are limited (`RateLimiting__ExternalFetch__*`).

- `GET /caldav-connections` → `{ items: [{ id, name, serverUrl, username, needsReconnect, links, createdAt }] }`; a link is `{ id, url, name, mode, calendarId, sendRestricted, lastRunAt, lastSuccessAt, lastError, pendingDeletions, eventCount, skippedCount }`.
- `POST /caldav-connections { name?, serverUrl, username, password }` → `201`, after a successful sign-in. Otherwise `422 caldav_failed` with `reason`: `access_denied`, `not_caldav`, `unreachable`, `timeout`, `blocked_address`, `redirect`, `http_error`, `too_large`. Same account again: `409`.
- `PATCH /caldav-connections/{id} { name?, password? }`; `DELETE /caldav-connections/{id}` → `204`, events stay on both sides.
- `GET /caldav-connections/{id}/calendars` → `{ items: [{ url, name, readOnly }] }`, asked from the server.
- `POST /caldav-connections/{id}/links { url, mode, calendarId?, sendRestricted? }` → `201`: `two_way`, `pull_only` (both with a calendar the user manages) or `live_only` (without). `two_way` on the Free plan: `402 plan_limit_reached`; already linked: `409 conflict`; frozen: `409 calendar_frozen`.
- `PATCH /caldav-links/{id} { mode?, sendRestricted? }`; `DELETE /caldav-links/{id}` → `204`.
- `POST /caldav-links/{id}/sync?confirmDeletions=` → `202`, queued. `lastError` tells what went wrong: the reasons above, `forbidden`, `calendar_gone`, `calendar_frozen`, `lost_access`, `plan_read_only`, `many_deletions`.
- Audit (resource `caldav_connection`, subject = the user, host only): `created`, `updated`, `password_changed`, `deleted`, `calendar_linked`, `link_updated`, `calendar_unlinked`.

## 5. OpenAPI generation

- Generated at build time by `Microsoft.AspNetCore.OpenApi` (OpenAPI 3.1) from endpoint metadata (`.WithName`, `.Produces<T>`, `.ProducesProblem`, typed results `Results<Ok<T>, NotFound, ProblemHttpResult>`).
- Document transformers add: security schemes, problem `code` enum, examples, `x-plan-gated` extension on gated operations.
- **Build-time export**: `dotnet build` with `Microsoft.Extensions.ApiDescription.Server` writes `backend/openapi/v1.json`, which is **committed**. CI fails if the generated file differs from the committed one (contract changes are visible in PR diffs); an integration test also asserts that the document served at `/openapi/v1.json` equals the committed file. During build-time generation the api runs inside the `GetDocument.Insider` tool with placeholder values for required options (nothing connects to them). The document's `info.version` is the fixed `v1` (not the product version) so release bumps cause no drift. Container builds skip the export (`-p:OpenApiGenerateDocuments=false`).
- System endpoints (`/health/live`, `/health/ready`) are minimal API endpoints with OpenAPI metadata (tag `System`), so they are in the document and the typed client.
- **Breaking-change check**: CI job `openapi-breaking` runs `oasdiff breaking` (`tufin/oasdiff` image) between the PR's `v1.json` and the PR base branch's; breaking changes fail the build unless the PR carries the label `api-breaking-approved` (adding/removing the label re-runs CI). Breaking are removals, renames, newly required request inputs, changed types (including a response value that can now be null) and tighter request limits (e.g. a shorter maximum length); the checks are listed in `.github/openapi-breaking-rules.txt`. Extended enums (e.g. a new error code), other additions, response fields becoming optional and all other changes do not block. On pushes the result is informational only. All API changes are written to the job summary.
- Docs UI: Scalar at `/docs` (dev and staging; prod optional via `Api__PublicDocs=true`).

## 6. Typed frontend client

```text
backend/openapi/v1.json
   └─ pnpm -C frontend --filter @scalenderplus/api-client generate
        ├─ openapi-typescript → src/schema.d.ts (types only, then prettier)
        └─ src/client.ts       → createApiClient(): createClient<paths>() from openapi-fetch (hand-written)
                                  + middleware: X-Requested-With (done); auth refresh (native) later
        src/errors.ts          → errorCodes: every ErrorCode as a runtime list (exhaustive by type)
```

- Usage: `const { data, error } = await api.GET('/api/v1/events', { params: { query: { from, to } } })` — paths, params and responses fully typed; renames break the TS build.
- Errors: the app wraps calls in `call()` (`frontend/app/src/lib/apiError.ts`), which turns problem responses into `ApiError` (with `code`, field `errors`, `Retry-After`) and missing responses into `NetworkError`; messages come from i18n per `code` (overview.md §4.1).
- Vue integration: thin composables per resource (`useEvents(range)`, `useUpdateEvent()`) wrapping TanStack Query with query keys and invalidation rules; optimistic updates for drag & drop with rollback on `412`.
- **MSW mock handlers** live next to the client (`src/mocks/handlers.ts`, export `@scalenderplus/api-client/mocks`) and are typed against the same `paths` via `openapi-msw`, so mocks break when the contract changes. Used by: dev mock mode (`pnpm --filter app dev:mock`, i.e. `vite --mode mock` with the `msw/vite` plugin serving the worker script), Vitest component tests, Playwright mocked e2e.
- The generated schema is regenerated in CI and diff-checked (like `v1.json`).
- Future native apps generate their clients from the same document (Swift OpenAPI Generator / Kotlin openapi-generator).

## 7. Webhooks (v1)

- Events: `event.created|updated|deleted`, `calendar.updated`, `import.run.completed`, `import.review.pending`.
- Payload: `{ "id", "type", "occurredAt", "data": { … resource as seen by the webhook owner … } }` — permissions are evaluated **as the webhook owner**, so webhooks never leak more than the owner could read.
- Signature header `Scal-Signature: t=<unix>,v1=<hex hmac-sha256(secret, t + "." + body)>`; 5-minute tolerance; retries with exponential backoff for 24 h; delivery log visible.
