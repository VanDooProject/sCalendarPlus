# Receiving webhooks

A webhook tells your server about changes in calendars you can see. Add one under *Settings → Webhooks* or with `POST /api/v1/webhooks` ([api.md §7](../architecture/api.md#7-webhooks-v1)). The signing secret (`whsec_…`) is shown once.

## Messages

Every message is a `POST` with a JSON body:

```json
{
  "id": "019b…",
  "type": "event.updated",
  "occurredAt": "2026-11-02T10:00:00+00:00",
  "data": {
    "id": "019a…",
    "calendarId": "0199…",
    "title": "Training",
    "start": { "dateTime": "2026-11-03T18:00:00", "timeZone": "Europe/Berlin", "utc": "2026-11-03T17:00:00+00:00" },
    "end": { "dateTime": "2026-11-03T19:30:00", "timeZone": "Europe/Berlin", "utc": "2026-11-03T18:30:00+00:00" },
    "allDay": false,
    "status": "confirmed",
    "transparency": "opaque",
    "myLevel": "read"
  }
}
```

| `type` | `data` |
|---|---|
| `event.created`, `event.updated` | The event as you see it now. Without `read` access only its times and cover title (`coverTitle`). Series carry `recurrence`; changed occurrences are not included, get them with `GET /events/{id}`. |
| `event.deleted` | `id` and `calendarId`. Also sent when the event moves to a calendar the webhook does not watch, or is hidden from you. |
| `calendar.updated` | Name, description, color, time zone, `frozen`, `myLevel`. |
| `ping` | `webhookId`. Sent by *Send test message*. |

| Header | |
|---|---|
| `Scal-Signature` | `t=<unix seconds>,v1=<hex HMAC-SHA256>` |
| `Scal-Delivery` | The `id` of the message, the same for every attempt |
| `Scal-Event` | The `type` |

What to expect:

- Answer with 2xx within 10 seconds and do the work afterwards. Everything else, redirects included, counts as a failure and is sent again for up to 24 hours.
- A message can arrive twice. Remember the ids you have processed.
- Messages can arrive out of order. `data` is what you see at the time of sending, so handle `event.updated` for an event you don't know like `event.created`.

## Checking the signature

The signature is the HMAC-SHA256 of `<t>.<raw body>`, keyed with the whole secret including `whsec_`. Use the body exactly as received, before parsing it. Refuse timestamps more than 5 minutes off, so recorded messages can't be replayed.

Node.js:

```js
import { createHmac, timingSafeEqual } from 'node:crypto'

export function verify(secret, header, rawBody, now = Date.now() / 1000) {
  const { t, v1 } = Object.fromEntries(header.split(',').map((part) => part.split('=')))
  if (!t || !v1 || Math.abs(now - Number(t)) > 300) return false
  const expected = createHmac('sha256', secret).update(`${t}.${rawBody}`).digest()
  const actual = Buffer.from(v1, 'hex')
  return actual.length === expected.length && timingSafeEqual(actual, expected)
}
```

Python:

```python
import hashlib, hmac, time

def verify(secret: str, header: str, raw_body: bytes, now: float | None = None) -> bool:
    parts = dict(part.split("=", 1) for part in header.split(","))
    t, v1 = parts.get("t", ""), parts.get("v1", "")
    if not t.isdigit() or abs((now or time.time()) - int(t)) > 300:
        return False
    expected = hmac.new(secret.encode(), t.encode() + b"." + raw_body, hashlib.sha256).hexdigest()
    return hmac.compare_digest(expected, v1)
```

Test values:

| | |
|---|---|
| Secret | `whsec_test` |
| Body | `{"id":"0191","type":"ping"}` |
| Header | `t=1767225600,v1=d172bd13c6da3d5c8ad2792b30be1cd69b475eb6c2f68bb8b4beb2ad4826317e` |
