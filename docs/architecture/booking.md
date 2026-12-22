# Appointment Booking

Public pages where anyone books a free time in a calendar without an account: `/book/{slug}`, or embedded in another website. Code: `Core/Bookings` (slots, form, formats), `Application/Bookings` (pages, bookings, form validation, emails), `Api/Bookings`, `frontend/app/src/{views,components}/booking`.

## 1. Booking pages

A page belongs to one calendar, which receives the appointments. Whoever has `manage` on that calendar creates, changes and deletes its pages and sees the bookings; everyone else gets `404`/`403` as for other calendar settings (permissions.md). Inactive pages, pages of frozen calendars and pages whose creator or calendar owner is suspended answer `404` to guests; existing appointments stay and can still be cancelled. At most 50 pages per calendar (abuse limit; plan limits are undecided, see plans.md).

**Languages**: a page has a main language (`language`, `en` or `de`) and optional translations of its title, description, location, field labels, help texts and options. Guests see their language and, text by text, the main one where a translation is missing. The event's title, the stored answers and the list of appointments use the main language; emails and the appointment's page use the guest's.

## 2. Free slots

`BookingSlots.Free` is a pure function of the page's settings and the busy times. A start is offered when all of these hold:

| Setting | Rule |
|---|---|
| Opening hours (weekly, in the page's zone) and special days | The appointment lies within one range. A special day replaces the weekly hours of its date; without ranges it is closed. |
| Duration, interval | Starts are `interval` apart, counted from the start of the range (default: the duration). |
| **Free before / after** | The calendar is also free this long before and after the appointment. Example: 30 and 60 minutes, busy 12:00–13:00, duration 60: the last start before it is 10:00, the first after it 13:30. |
| Shortest notice, bookable days ahead | Start ≥ now + notice; date ≤ today + days. |
| Appointments per day | Counts this page's bookings on that date. |

The buffers may lie outside the opening hours. An appointment keeps the buffers it was booked with, also towards other pages; between two appointments the larger one of the two applying buffers counts, not their sum.

**Busy** is every event of the target calendar, whoever may see it, except cancelled ones and those marked as free. All-day events block their days unless that is switched off. Up to 20 more calendars can block times (e.g. a private one); they are read with the permissions of whoever added them and stop counting when that person loses access. Guests learn which times are free, never why others are not. If a window holds more events than a window query returns, nothing is offered.

**No double bookings**: booking takes advisory locks on all calendars involved (sorted by id), computes the slots again and only then writes. The loser gets `409 conflict` and the page shows the remaining times. A manager can still put an event on top of an appointment by hand.

## 3. Forms

The name is always asked. A page adds up to 40 fields in any order, each with a label, help text and "required". The api validates every answer; the browser checks the simple rules first.

| Type | Check | Stored as |
|---|---|---|
| `text` | minimum/maximum length; regular expression for the whole answer, with the host's own message | text |
| `textarea` | minimum/maximum length | text |
| `email` | address with a domain that has a dot | text |
| `phone` | valid number (libphonenumber); without prefix in the page's default country | E.164 |
| `address` | street, city, ISO country; postal code by the country's format where it is known | parts and formatted text |
| `billing_address` | as `address`, plus name or company; VAT id by the country's format | parts and formatted text |
| `number` | minimum/maximum | text |
| `date`, `url` | ISO date, http(s) link | text |
| `select` | one of the options, answered by its key | label in the page's main language |
| `vat_id` | VAT id by the country's format | without spaces, uppercase |
| `checkbox` | "required" means it must be ticked (consent) | `true`/`false` |
| `file` | PDF, JPEG, PNG or WebP by content, `Booking__Files__MaxMegabytes` (5) each, `Booking__Files__MaxCount` (3) per field | file names; content in the file storage |

**Flows**: a field can depend on a `select` further up (`showIf`: the select's key and one or more of its option keys). It is asked, checked and stored only when that select was asked and answered with one of these options, so flows can be nested. Conditions refer to keys, so renaming or translating an option changes no flow. The api ignores answers to fields of other flows and refuses conditions on anything but a select further up. There are no conditions on other field types and no "and" of several selects except by nesting.

**Hidden fields** stay in the page's settings but are never sent to guests; neither are fields that depend on them.

**Form builder** (`/booking/{id}/form`): fields fold to one line, move by dragging, arrow keys on the handle or the menu, and can be hidden. The preview uses the guest form's own component with the unsaved draft in the language being edited; "Check answers" runs the browser's checks only.

**Patterns** run in the api without backtracking (`BookingField.TryPattern`): linear time, but no look-around and back references. The browser checks them first with its own engine, where `\w` and `\d` are ASCII only.

**Files** need a file storage (`Storage__S3__*`, any S3-compatible service); without one the type is not offered. The browser uploads each file to the api while the form is filled in and gets a token, which the booking sends as the answer. The api encrypts the content (AES-256-GCM, one key per file, itself protected by the data protection keys in the database) before it goes to the storage, so the storage provider cannot read it, and files are lost with the database. Only managers can download files, through the api and always as a download. Files are **not scanned for viruses**; the form builder says so. Code: `BookingFiles`.

Formats are checked, not existence: nothing is looked up at a postal service or in VIES.

A booking stores the label and type with each answer, so later changes of the form don't alter old bookings. Only managers see answers, in the list of bookings. "Copy answers to the event" also writes them into the event's description, for everyone who may read the event. The event's title is the page's title; "Write the guest's name into the event's title" (off by default) appends the name, which then shows up wherever the event does, feeds and share links included.

## 4. Appointments

An appointment is an ordinary event of the calendar plus a `bookings` row. The event is authoritative: moving it moves the appointment, deleting or cancelling it cancels the appointment. The guest gets a link `/appointment?token=…` (32 random bytes, stored as SHA-256; sent to the api in the body) that shows the current time and state and cancels until the start.

**Emails** (`Email__Enabled`, off by default) are optional. With them on and an email field in the form, guests get a confirmation with the link and a mail when either side cancels. Without, the link on the confirmation page is the only one: guests see a cancellation or a new time only by opening it. Moving the event never sends a mail.

## 5. Guests' data

| Data | Kept until |
|---|---|
| Name, email, answers, language, time zone | `guestDataDays` after the appointment's end: 1–1095 per page, default `Booking__GuestDataDays` (90) |
| The same of a current customer | `guestDataDays` after a manager removes the mark |
| Uploaded files | `Booking__Files__Days` (14) after the appointment's end, or earlier with the guest's data; also for current customers |
| Uploaded files never booked with | 2 hours |
| Network address (IPv4, or the /64 network of IPv6) | `Booking__IpDays` after booking (90; `0` = never stored), also for current customers |

- The worker queues `booking.retention` every hour. It deletes the bookings that are due and takes the guest out of their events: the name out of the title, and the whole description if it holds the name or an answer. The event's older versions (`event_revisions`) are deleted, so a restore can't bring the guest back. The event stays. An appointment moved to a later time counts from there.
- **Current customer** is a mark on the booking. It applies to all bookings with the same email address in the calendar, and new ones take it over. Without an email address it applies to that booking only. Addresses are not verified.
- A manager can delete a guest's data at any time, customer or not, for one booking or all with the same email address in the calendar. Deleting a page does the same for all its bookings.
- The guest's link stops working once the booking is deleted.
- The network address limits bookings to `Booking__MaxPerIpPerDay` (20) within 24 hours on all pages together (`429 rate_limited`). It is not shown to managers.
- **Privacy notice**: above the button the form says who is responsible (`controller`), what the data is for, who sees it, how long it and the address are kept, and links the host's policy (`privacyUrl`). For remote-only pages (§6) it says that the entries are in the host's calendar on another server. Without `controller` it only says that the host is responsible, so hosts should fill it in.

Not covered here: copies guests' data has already reached, such as calendar apps that loaded the event, sent mails and backups. If a backup is restored, deletions made since on request are repeated ([data-model.md §11](data-model.md#11-retention)).

## 6. Appointments only in a remote calendar

A page can store its appointments in a calendar connected by CalDAV for live access instead of here (`remoteOnly`, `remoteCalendarId`). It is added in the settings under "Other calendar accounts" with "For booking pages only, not copied". Only whoever connected the calendar can choose it; the page stops offering times when that person no longer manages the page's calendar. Code: `RemoteBookings`.

| | Stored here | Only in the remote calendar |
|---|---|---|
| Event with name | here | there |
| Email and answers | with the booking | in the event's description there, always |
| Kept here | everything | time, buffers, language, token hash, address of the event, network address |
| Busy times | this calendar and the additional ones | those, plus the remote calendar, read on every request |
| Guest's page | current | current; if the remote calendar does not answer, as booked, with a note |
| Mail on cancellation | yes | no, the address is not stored |
| Deletion by age (§5) | booking, and the guest in the event | booking only; the event is the host's, who deletes it there |
| Deletion on request (§5) | booking, and the guest in the event | booking and the whole event, with retries; not once disconnected |
| Current customer (§5) | by email address | not offered: nothing here belongs to a person |

With mail on, the confirmation is sent from the request's data, so name and address pass through the mail queue.

**Booking**: the remote calendar cannot take part in our transaction. So (1) its busy times are read, (2) the time is reserved here under a lock on the link, (3) the event is written there, (4) the appointment is confirmed. If (3) fails, the reservation is removed, a job deletes an event that arrived after all, and the guest gets `503 service_unavailable`: nothing is booked. If the api stops in between, the job `booking.remote_cleanup`, staged with the reservation, does the same for a reservation that was never confirmed.

**Unreachable, or an incomplete answer**: no times are offered and nothing is booked, because a taken time could not be told from a free one. Cancelling still works; the job deletes the event with retries for several days.

**Disconnected** (the link was removed; the settings ask first and name the number of affected pages): the page stays remote-only and offers nothing until a manager chooses another place, so guests' data never silently ends up here. Guests with an earlier appointment are asked to contact the host. Changing the place affects new appointments only; earlier ones keep blocking their time as booked.

**Files** are not possible on remote-only pages: a page can't have both.

Limits: events other people add to the remote calendar between steps 1 and 3 are not noticed. Two accounts that connect the same remote calendar have separate links, so their pages do not lock each other out during these seconds.

## 7. Registration for events

A page of the kind `event` has no opening hours. Guests register for events of its calendar whose date is fixed, for example a workshop. The kind is chosen when a page is created and stays. Code: `RegistrationService`, `RegistrationSeats`, `RegistrationDates`.

- **Template**: the page holds title, form, rules and privacy notice for any number of linked events (up to 200). "Duplicate" copies a page with its form for another kind of workshop.
- **Dates**: a single event is one date, a series one per occurrence within `max_days_ahead`. Only events with times in the page's calendar count, and an event belongs to at most one page. A date is known by its key, `{eventId}` or `{eventId}:{recurrenceId}`; `/book/{slug}?date={key}` opens the page with it.
- **Places**: `max_attendees` of the page, or the event's own number. Only confirmed guests count. Every registration locks the event, so a date is never overbooked. Lowering the number takes no place away.
- **Deadline**: `min_notice_minutes` before the start.

| Status | When | Then |
|---|---|---|
| `confirmed` | a place is free and the page needs no approval, or a manager approved | counts as a place |
| `pending` | the page needs approval | a manager approves or declines, with a message |
| `waitlisted` | the date is full and the page has a waiting list | without approval the first one moves up as soon as a place is free; with approval a manager decides |
| `declined` | a manager declined | can still be approved |

Without a waiting list a full date answers `409 conflict`, and so does approving beyond the maximum.

**The guest** sees status and message through the link they got when registering, and by mail if the instance sends mail. We store only a hash of the link's token, so later mails can't repeat the link and refer to the first one.

**In the calendar**: registrations belong to the event but are not written into it. Its dialog shows the numbers to everyone who may see the details, and the names to managers, or to all readers with `name_in_event`. Feeds, CalDAV and share links contain neither.

**Changes of the event**: registrations follow it when it moves, when its series changes, and to the new series after "this and following". If an occurrence no longer exists or is deleted, its registrations count as cancelled, without a mail; "Cancel date" on the page deletes it too, but tells the guests. Unlinking an event closes registration and keeps the guests.

**Guests' data** follows §5, counted from the guest's date; the shared event is never changed. Remote-only storage (§6) is not possible.

## 8. Embedding

```html
<scal-booking page="first-visit" title="First visit" theme="light" lang="de"></scal-booking>
<script async src="https://app.example.com/embed.js"></script>
```

`embed.js` defines the element, which shows an iframe with `/embed/book/{slug}` that follows the height of its content. It starts whenever it is added to a page, also after the script has run. `title` (name of the iframe for screen readers), `theme` (`light`, `dark`) and `lang` (`en`, `de`) are optional. After a booking the element fires the bubbling event `scal:booked`. `<div data-scal-booking="first-visit" data-title="…" data-theme="…" data-lang="…"></div>` works too, but only if it is on the page when the script starts.

The iframe has `color-scheme: normal`: on a website with `color-scheme: dark` it would otherwise get an opaque background, also behind a transparent booking page.

Without scripts, the plain `<iframe>` shown in the app has a fixed height. The website's own CSP must allow the app's origin (`script-src`, `frame-src`).

**Website builders**: the Share tab has steps for each. The requirements come from the builders' help pages; neither has been tried on a real site yet.

| Builder | What the owner enters | Needs |
|---|---|---|
| Squarespace | the code above in a code block | plan Core, Plus or Advanced |
| Wix | a custom element: server URL `…/embed.js?page=first-visit`, tag name `scal-booking-first-visit` | Premium plan, own domain, no Wix ads; otherwise the `<iframe>` as an HTML embed |

- `?page={slug}` defines a tag of its own per booking page, because Wix does not let every user set attributes. A shared tag would not do: a tag is defined once per document, so the second booking page of a website would show the first. `theme`, `lang` and `title` can be added to that address too.
- The script finds its own address in `document.currentScript`, or in a stack trace when a builder loads it as a module. For modules `web.Caddyfile` allows every origin to read `embed.js`.
- The brand and "Powered by" belong to the page inside the iframe, never to the code, so changing them does not mean pasting it again.

Security:

- Only `/embed/*` may be framed (`deploy/caddy/web.Caddyfile`); all other pages keep `frame-ancestors 'none'` and `X-Frame-Options: DENY`.
- The session cookie is `SameSite=Lax`, so a page framed by another site is never signed in, and the SPA doesn't navigate from `/embed/*` to other routes.
- Messages to the website carry the height or "booked", no personal data.
- Any website can embed any public page; there is no list of allowed domains.
- An embedded calendar offers registration for its linked events by itself, without embedding the booking page: [embed.md](embed.md) "Registration for events".

## 9. Abuse

The public endpoints are rate limited per client IP: reading and cancelling 120/min, booking 20 and uploading files 30 per 10 minutes (`RateLimiting__BookingRead__*`, `RateLimiting__BookingCreate__*`, `RateLimiting__BookingUpload__*`). A page holds at most `Booking__Files__MaxPendingPerPage` (100) uploaded files that nobody has booked with yet. One address can also book at most 20 appointments a day (§5). There is no captcha; `max per day` limits the damage of someone filling a calendar.

"Report this page" below the page (also embedded) and below the guest's appointment opens the public report form in a new tab, filled in with the page's address. It names no product, so it also stands on pages with a customer's brand. An admin who takes the page down sets `taken_down_at`: the page answers 404 like a switched-off one and embedded calendars stop offering its registrations, but its managers can't undo it with `active`, a new address or any other setting. They see since when in the web app. Existing appointments stay, and guests can still look them up and cancel. What to do with a report: [abuse-takedown.md](../deployment/abuse-takedown.md).

## 10. Brands

A brand (`brands`, `Application/Branding`) is a customer's name, logo, color, light/dark, transparent background, imprint link and reply address. It belongs to a user (managed by them alone) or an organization (its admins and owners). A page picks one of whoever pays for its calendar (`brandId`). Plans and sizes: [plans.md](../product/plans.md#own-branding).

- `PageBranding` decides on every request whether guests see it: the owner has the add-on, the brand still belongs to whoever pays for the calendar, and brand and page are within the size. Nothing has to be switched when the add-on starts or ends.
- The public page and appointment carry `brand` (null: the standard look) and `poweredBy`. The web app shows no name at all until it knows the answer, so a customer's page never flashes ours. The browser tab shows the brand's name and logo.
- **Color**: the app takes the hue of the given color and uses its own palette steps, which are checked for contrast. Black, white and gray give a gray palette.
- **Light and dark**: the embedding website's `data-theme` wins, then the brand's setting, then the visitor's. A transparent embedded page is light instead of following the visitor, whose dark mode would put light text on a light website; `data-theme="system"` follows the visitor for websites that do so too.
- **Transparent**: only when embedded. The document's color scheme is then always `light` (its content still follows the theme), because browsers paint an iframe opaque when it differs from that of the iframe element. The iframe element needs `color-scheme: normal`, also on dark websites.
- **Logo**: PNG or WebP, at most 256 KB and 2000 pixels, recognized by its own bytes; no SVG, which can carry scripts. Stored in the database and served by us under an address with its hash (`/api/v1/public/brand-logos/{id}/{hash}`), so it is cached and a new logo gets a new address. Emails contain no logo.
- **Emails** show the brand's name as sender and in the footer, its color on the button and its reply address (`Reply-To`). The sender address stays the instance's.
- The `.ics` file never names the product.

Not included: a domain of the customer's own.

## 11. Plans

The plan of the calendar's owner allows a number of visible fields besides the name (`booking_form_fields`, Free 3), of fields with `showIf` (`booking_form_flows`, Free 0), of file fields (`booking_form_files`, Free 0) and of remote-only pages (`remote_booking_pages`, Free 0). Saving a page that gains more answers `402 plan_limit_reached`. What a page has already stays after a downgrade. Registration has no limit of its own; its form counts like any other. Rule: `PlanLimits.CheckBookingPage`.

## 12. Not included

Approval of appointments (registrations have it, §7), payments, rescheduling by the guest (cancel and book again), several people per slot or registration, choosing among several hosts, reminders.
