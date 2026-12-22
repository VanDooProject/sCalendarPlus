# Embedded calendars

Status: **built** (M7). A read-only calendar inside another website, for visitors without an account.

## 1. Link

- A manager creates a share link **for a website** (`POST /calendars/{id}/share-links { level, embed: true }`, settings → share links → "For a website"). Only such links open in the widget, so publishing a calendar on a page is a decision of its own. Label, expiry and revoking are those of every share link; the same secret also works as an iCal feed.
- The code contains the secret and is shown once. On a public page the secret is public: whoever reads the page's source can read what the page shows, no more. The link's level is the ceiling ([permissions.md §3](permissions.md)).
- Plan limit `embedded_calendars`: calendars with at least one active website link per plan subject (Free: 1). Several links of one calendar count once. After a downgrade existing widgets keep working; only new ones are refused.

## 2. Page and script

```html
<scal-calendar calendar="SECRET" title="Club calendar" lang="de" theme="light" view="agenda"></scal-calendar>
<script async src="https://calendar.example.com/embed.js"></script>
```

- `embed.js` puts an iframe with `/embed/calendar#SECRET` into the element and follows its height (`scal:height` messages, checked against origin and window). `title` (name of the iframe for screen readers), `lang` (`en`, `de`), `theme` (`light`, `dark`) and `view` (`month`, `agenda`) are optional; without a view narrow frames start with the agenda. `<div data-scal-calendar="SECRET" data-title="…" data-lang="…" data-theme="…" data-view="…"></div>` works too, but only if it is on the page when the script starts.
- **Squarespace and Wix**: the dialog has the same steps as booking pages ([booking.md](booking.md) "Embedding"). For Wix the server URL is `…/embed.js#calendar=SECRET` and the tag name `scal-calendar-` plus the first 8 characters of the secret in lower case; other options can follow in the fragment (`&view=agenda`). Not tried on a real site yet.
- Without a script: the iframe itself, with a fixed height.
- **The secret never is in a request URL**: it is the page's fragment, which browsers do not send, and the page passes it to the api in the header `X-Share-Token`. Access logs, traces and `Referer` stay clean without redaction.
- `web.Caddyfile`: only `/embed/*` may be framed (`frame-ancestors *`), everything else keeps `'none'`. The session cookie is `SameSite=Lax`, so a page framed by another site is never signed in, and the router never leaves `/embed/*`.
- Times are in the calendar's time zone; the widget says so when the visitor's differs. Event details replace the calendar, because a dialog could open outside the visible part of a tall frame.
- "Powered by" appears while the calendar's plan subject is on Free.

### Registration for events

Events linked to an active booking page of kind `event` ([booking.md](booking.md) "Registration for events") are marked in the calendar. Their details show the places left (or the waiting list, or that it is full or closed) and a button to register.

- It opens `/embed/book/{slug}?date={event id}#SECRET` in the same frame; the fragment is only for "Back to the calendar", which returns to the same month and event. The element fires `scal:booked` after a registration, like an embedded booking page.
- Offered only for coming dates within the page's horizon, and only where the link shows details: a `free_busy` link, or an event restricted to busy for link holders, never reveals that there is a registration.
- Guests' names are never part of the widget.

## 3. Api

Anonymous, `X-Share-Token` required ([api.md](api.md) "Embedded calendars"). The link is looked up on every request, so a revoked one stops at once.

## 4. Abuse reports

"Report this calendar" below the widget opens the public report page in a new tab (`/report-abuse#url=…`, filled in with the widget's address). Admins resolve reports in the console, where they can revoke the link ([abuse-takedown.md](../deployment/abuse-takedown.md)). Widgets of suspended accounts (creator of the link or owner of the calendar) answer 404, like share-link feeds.

## 5. App shell and service worker

Embed pages do not register the service worker, and an installed one leaves `/embed/*` to the network: the cached app shell carries `frame-ancestors 'none'`.
