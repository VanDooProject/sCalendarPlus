# Screenshots

The app in mock mode (no backend), with a fixed date, viewport and locale. Regenerate with `pnpm -C e2e screenshots` (writes `docs/screenshots/`; set `PLAYWRIGHT_CHROMIUM_EXECUTABLE` for a local Chromium, see [`e2e/playwright.screenshots.config.ts`](../e2e/playwright.screenshots.config.ts)).

## Calendar

![Week view with events from several calendars, busy blocks and read-only events](screenshots/calendar-week.png)

The week view overlays all calendars you can see, each in its own colour, so club, family and personal plans sit side by side.

![Month view with timed events, all-day events and busy markers](screenshots/calendar-month.png)

The month view keeps the same per-event permissions: busy-only entries stay anonymous and read-only events carry a lock.

![Event details dialog of a shared event that can only be viewed](screenshots/event-details.png)

Event details say where an event comes from, who created it and exactly what you may do with it, here an event shared with you for viewing only.

![Event edit dialog with title, calendar, all-day toggle, dates, times and the time zone](screenshots/event-edit.png)

Events you may edit open in the same dialog that creates them: dates and times in your zone by default, the event's own time zone under "More options", and every save guarded against concurrent changes.

![Custom repeat rule: every 2 weeks on Tuesday and Thursday, ending after 10 times](screenshots/event-recurrence.png)

Events repeat with one click or a custom rule: interval, weekdays, day or weekday of the month, ending never, on a date or after a number of times. Changes apply to one event, this and the following ones, or the whole series.

## Permissions & sharing

![Event permissions: Max can edit, everyone else in the calendar sees the event as busy only, with presets and "Add a person or group"](screenshots/event-permissions.png)

Different permissions for different events in the same calendar: hide an event, show it as busy only or share it with one person or group, with presets for "Private" and "Busy only for everyone". Calendar owners, managers and the event's creator always keep access.

![Who sees what: the steps that give Max "Can edit" on the league match, with the deciding custom permission marked](screenshots/event-explain.png)

"Why can X see this?" shows how a level comes about, step by step from the calendar to the most specific custom permission, and marks the step that decides. Everyone can ask about themselves; calendar managers about anyone in the calendar.

![Busy-only blocks next to titled and read-only events in the week grid](screenshots/calendar-busy-blocks.png)

Busy-only blocks show that a colleague is unavailable without revealing title or details, right next to events you may see in full; the lock marks events you can only read.

![Calendar settings: the Sharing card with grants to Eve (Edit) and Max (View)](screenshots/calendar-sharing.png)

Calendar sharing grants individual people or whole groups a level (free/busy, view, add events, edit, manage) on top of the group defaults.

![Access by group role with Member lowered to Free/busy and the "Also revoke individual event shares" option](screenshots/calendar-role-defaults.png)

Group roles get default access per calendar; lowering a role offers to also revoke event shares given personally to those members, so nothing leaks through older per-event grants.

![Event dialog, History tab: who changed permissions, location and start time, with old and new values](screenshots/event-history.png)

Who changed what, for events, calendars and groups, as far back as the plan allows.

## Groups

![FC Lions group: members list with Owner, Admin, Member and Viewer roles](screenshots/group-members.png)

Groups have owners, admins, members and viewers; the role decides what each person gets on the group's calendars.

![Group invites: invite by email, invite link with role, expiry and usage limit, pending invitations](screenshots/group-invites.png)

Invite people by email or with a link that expires and has a usage limit; links never grant more than the member role.

## Booking

![Public booking page with a month of free days and the free times of the selected day](screenshots/booking-page.png)

Guests book a free time without an account, on the public page or embedded in a website.

![The same booking page in a customer's own brand: their name, logo and color, no product name](screenshots/booking-page-branded.png)

![Brand dialog: name, logo, color, light or dark, transparent background, imprint and reply address, with a preview](screenshots/brand.png)

With the add-on "Own branding" guests see the customer's brand instead of ours.

![Availability settings: duration, buffers before and after, notice, opening hours per weekday, special days, calendars that block times](screenshots/booking-availability.png)

A time is offered only if the calendar is free, including the time set before and after the appointment.

![Form builder with folded fields, the options of a choice and the fields they lead to, next to the live preview](screenshots/booking-form-builder.png)

![Form builder on a phone, with the switch between editing and preview](screenshots/booking-form-builder-mobile.png)

The form is put together from typed fields.

![Settings for guests' data: period until deletion, who is responsible, privacy policy](screenshots/booking-privacy.png)

![Adding a calendar on another server for booking pages only](screenshots/booking-remote-calendar.png)

![Booking form with validation messages](screenshots/booking-form.png)

Answers are checked by type before the appointment is booked.

![List of appointments with the guest's answers](screenshots/booking-appointments.png)

Managers of the calendar see the appointments with the answers.

![Link and embed code for websites](screenshots/booking-share.png)

A page is shared as a link or embedded with two lines of HTML.

![Dates of a workshop with the number of guests for each](screenshots/booking-event-dates.png)

Guests can also register for events with a fixed date: with a maximum, a waiting list and approval by the host.

![Registrations with one waiting for approval](screenshots/booking-event-registrations.png)

<img src="screenshots/booking-event-page-mobile.png" alt="Dates of a workshop on a phone with the places left" width="390">

![Month of a club calendar on a website, one event marked for registration](screenshots/embed-calendar.png)

A calendar can be embedded in a website too.

![Event with ten places left and a button to request a place](screenshots/embed-calendar-event.png)

Visitors register for its events without leaving the page.

## Account

![Sign-in page](screenshots/login.png)

A clean sign-in with password, "keep me signed in" and self-service password reset.

![Security settings: two-factor setup with QR code and manual key](screenshots/two-factor-setup.png)

Two-factor authentication with any authenticator app, with recovery codes after setup.

![Plan and billing: the Pro trial with its end, monthly and yearly prices, and meters for calendars, groups, custom permissions and members](screenshots/billing.png)

Plan and usage in one place: what applies now, what it costs to stay on Pro, and how much of each limit is used. Payment and cancellation happen on Stripe's pages.

![An organization: its Team plan with five seats, usage meters, the groups it pays for and its members](screenshots/organization.png)

An organization pays for several groups with one Team subscription, managed by more than one person.

## Mobile

<img src="screenshots/mobile-agenda.png" alt="Agenda view on a phone with busy entries and a read-only event" width="390">

On a phone the calendar opens in the agenda view, with the same busy blocks and lock icons as on the desktop.

## Dark mode

![Week view in dark mode](screenshots/calendar-week-dark.png)

Light, dark or follow the system, remembered per device.

![Profile settings in dark mode](screenshots/profile-dark.png)

Profile settings: display name, language (also used for emails), first day of the week and time zone.

## Localisation

![Week view in German](screenshots/calendar-week-de.png)

The whole app is available in English and German, including dates and times (24-hour clock in German).
