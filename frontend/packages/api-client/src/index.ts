/**
 * sCalendarPlus API client: types generated from `backend/openapi/v1.json` by openapi-typescript
 * (`pnpm --filter @scalendarplus/api-client generate`) and a typed openapi-fetch client.
 * See docs/architecture/api.md §6.
 */
import type { components } from './schema'

export { createApiClient, type ApiClient, type ApiClientOptions } from './client'
export { errorCodes, isErrorCode } from './errors'
export type { components, operations, paths } from './schema'

export type HealthResponse = components['schemas']['HealthResponse']

/** The signed-in user (`GET /api/v1/me`). */
export type MeResponse = components['schemas']['MeResponse']

/** JSON Merge Patch body of `PATCH /api/v1/me` (requires `If-Match`). */
export type UpdateProfileRequest = components['schemas']['UpdateProfileRequest']

/** A group as the signed-in member sees it (`GET /api/v1/groups/{id}`, with `ETag`). */
export type GroupResponse = components['schemas']['GroupResponse']

/** A page of `GET /api/v1/groups` (`{ items, nextCursor }`). */
export type GroupListResponse = components['schemas']['GroupListResponse']

/** A member of a group (`GET /api/v1/groups/{id}/members`); `etag` is the `If-Match` for changing it. */
export type MemberResponse = components['schemas']['MemberResponse']

/** A page of `GET /api/v1/groups/{id}/members`. */
export type MemberListResponse = components['schemas']['MemberListResponse']

/** A pending group invite (`GET /api/v1/groups/{id}/invites`); never contains the token. */
export type InviteResponse = components['schemas']['InviteResponse']

/** Body of `POST /api/v1/groups/{id}/invites`: with `email` an email invite, without an invite link. */
export type CreateInviteRequest = components['schemas']['CreateInviteRequest']

/** Result of creating an invite; `url` (links only) contains the token and is shown once. */
export type CreateInviteResponse = components['schemas']['CreateInviteResponse']

/** A group role, lowest to highest: `viewer`, `member`, `admin`, `owner`. */
export type GroupRole = 'viewer' | 'member' | 'admin' | 'owner'

/** Result of `POST /api/v1/auth/login`: a session, or the request for a second factor. */
export type LoginResponse = components['schemas']['LoginResponse']

/** Stable error `code` of a problem response (api.md §2); map to i18n messages, never to `title`. */
export type ErrorCode = components['schemas']['ErrorCode']

/** RFC 9457 problem details body of every error response (`application/problem+json`). */
export type ProblemDetails = components['schemas']['ProblemDetails']

/** Versioned REST base path; same-origin (proxied by `web`). */
export const API_BASE_PATH = '/api/v1'

/** Status of two-factor authentication (`GET /api/v1/me/two-factor`). */
export type TwoFactorStatus = components['schemas']['TwoFactorStatusResponse']
export type DataExportResponse = components['schemas']['DataExportResponse']

/** An entry of the notification list (`GET /api/v1/notifications`). */
export type NotificationResponse = components['schemas']['NotificationResponse']

/** Body of `PATCH /api/v1/me/notifications`; members left out stay unchanged. */
export type UpdateNotificationSettingsRequest =
  components['schemas']['UpdateNotificationSettingsRequest']

/** A signed-in browser of the user (`GET /api/v1/auth/sessions`). */
export type SessionResponse = components['schemas']['SessionResponse']

/** A passkey of the user (`GET /api/v1/me/passkeys`). */
export type PasskeyResponse = components['schemas']['PasskeyResponse']

/** A personal API token (`GET /api/v1/api-tokens`); never contains the secret. */
export type ApiTokenResponse = components['schemas']['ApiTokenResponse']

/** Notification settings and the linked Telegram chat (`GET /api/v1/me/notifications`, with `ETag`). */
export type NotificationSettingsResponse = components['schemas']['NotificationSettingsResponse']

/** A calendar visible to the signed-in user (`GET /api/v1/calendars`). */
export type CalendarResponse = components['schemas']['CalendarResponse']

/** What an invite token leads to (`POST /api/v1/invites/preview`, anonymous): group, inviter, role, expiry. */
export type InvitePreviewResponse = components['schemas']['InvitePreviewResponse']

/** An event, occurrence or busy block (`title: null`, times only) as the api returns it. */
export type EventResponse = components['schemas']['EventResponse']

/** My category filter (`GET /api/v1/me/event-filter`; `etag` is the `If-Match` of changing it). */
export type EventFilterResponse = components['schemas']['EventFilterResponse']

/** My personal overlay of a calendar (`hidden`, `color`; `etag` is the `If-Match` of changing it). */
export type CalendarPrefsResponse = components['schemas']['CalendarPrefsResponse']

/** The calendar behind a website link, for the widget (`GET /api/v1/embed/calendar`). */
export type EmbeddedCalendarResponse = components['schemas']['EmbeddedCalendarResponse']

/** An event as visitors of a website see it; `title: null` = busy. */
export type EmbeddedEventResponse = components['schemas']['EmbeddedEventResponse']

/** A grant on a calendar (`GET /api/v1/calendars/{id}/grants`; `etag` is the `If-Match` of changing it). */
export type GrantResponse = components['schemas']['GrantResponse']

/** An event permission override (`GET/PUT /events/{id}/overrides`). */
export type AttendeeResponse = components['schemas']['AttendeeResponse']
export type OverrideResponse = components['schemas']['OverrideResponse']

/** The overrides of an event with their `etag`. */
export type EventOverridesResponse = components['schemas']['EventOverridesResponse']

/** `GET /events/{id}/access/explain`: the effective level and the engine's steps. */
export type AccessExplanationResponse = components['schemas']['AccessExplanationResponse']

/** One step of the explainer (`kind` in snake case). */
export type ExplainStepResponse = components['schemas']['ExplainStepResponse']

/** A web page imported into a calendar (`GET /calendars/{id}/web-imports`; `etag` is the `If-Match`). */
export type WebImportResponse = components['schemas']['WebImportResponse']

/** Who may approve the entries of an import, besides the calendar's managers. */
export type ImportApproverResponse = components['schemas']['ImportApproverResponse']

/** An imported entry that waits for approval (`GET /approvals`; `etag` is the `If-Match` of editing it). */
export type ApprovalResponse = components['schemas']['ApprovalResponse']

/** What an imported entry says, or the event it changes. */
export type ApprovalContentResponse = components['schemas']['ApprovalContentResponse']

/** A booking page as its managers see it (`GET /booking-pages/{id}`, with `ETag`). */
export type BookingPageResponse = components['schemas']['BookingPageResponse']

/** Settings of a booking page (`PUT /booking-pages/{id}`; creating adds `calendarId`). */
export type SaveBookingPageRequest = components['schemas']['SaveBookingPageRequest']

/** A field of a booking form. */
export type BookingFieldEntry = components['schemas']['BookingFieldEntry']

/** An appointment with the guest's answers, as managers see it. */
export type BookingResponse = components['schemas']['BookingResponse']

/** A booking page as guests see it (anonymous). */
export type PublicBookingPageResponse = components['schemas']['PublicBookingPageResponse']

/** A free time. */
export type BookingSlotResponse = components['schemas']['BookingSlotResponse']

/** An appointment as its guest sees it. */
export type GuestBookingResponse = components['schemas']['GuestBookingResponse']

/** A new appointment with the guest's link. */
export type CreatedBookingResponse = components['schemas']['CreatedBookingResponse']

/** An answer with label and type of the field at booking time. */
export type BookingAnswerResponse = components['schemas']['BookingAnswerResponse']

/** Deletion state of my account (`GET /me/deletion`): the schedule, the grace period and what blocks it. */
export type AccountDeletionResponse = components['schemas']['AccountDeletionResponse']

/** A group I own alone (with other members) or a calendar of mine shared with others: blocks deleting the account. */
export type AccountDeletionBlocker = components['schemas']['AccountDeletionBlocker']

/** What fields for files take. */
export type BookingFileLimitsResponse = components['schemas']['BookingFileLimitsResponse']

/** Report of `POST /api/v1/calendars/{id}/ics-upload` (preview with `dryRun=true`, or the import). */
export type IcsUploadResponse = components['schemas']['IcsUploadResponse']

/** One event of an uploaded file and what the upload does with it (`action`: create, duplicate, skip). */
export type IcsUploadItem = components['schemas']['IcsUploadItem']

/** A webhook of the user (`GET /api/v1/webhooks`); never contains the signing secret. */
export type WebhookResponse = components['schemas']['WebhookResponse']

/** An entry of a webhook's delivery log (`GET /api/v1/webhooks/{id}/deliveries`). */
export type WebhookDeliveryResponse = components['schemas']['WebhookDeliveryResponse']

/** Events and dates of a page for registrations (`GET /booking-pages/{id}/dates`). */
export type BookingDatesResponse = components['schemas']['BookingDatesResponse']

/** A date guests can register for, with its numbers. */
export type BookingDateResponse = components['schemas']['BookingDateResponse']

/** A date as guests see it (anonymous). */
export type PublicBookingDateResponse = components['schemas']['PublicBookingDateResponse']
