# Privacy Levels and Cover Titles

Each calendar has a **privacy level** that decides what the server can read. Only level 0 is built; levels 1 to 3 are specified here. Cover titles (§5) are built for level 0.

Encryption is **opt-in** in every edition and **free** on every plan: a lost key means lost text, so nobody gets it by default, but the choice is always visible (§6).

## 1. Levels

| Level | Key | What is encrypted end-to-end | Status |
|---|---|---|---|
| **0** Standard | `standard` | Nothing; the server reads everything. | built (default) |
| **1** Private details | `details_encrypted` | Description, location, URL, categories. | later |
| **2** Private content | `content_encrypted` | As 1, plus title and color. | later |
| **3** Sealed | `sealed` | Everything, including times and the calendar's name (§1.1). | later |

Always readable for the server at levels 1 and 2: times, time zone, recurrence, status, transparency, cover title, reminder offsets, the calendar's name and description, members, permissions, attendees and their answers, and who changed what when.

Levels 1 and 2 keep times readable, because the server needs them for feeds, CalDAV, sync, free/busy, reminders and blocked times in other calendars. Level 3 gives all of these up.

The level is chosen when the calendar is created and can **only be raised**, up to level 2. Level 3 stores events differently and has no permissions per event, so events are copied into a new calendar instead. Raising encrypts existing events, including deleted ones, on the owner's device and removes their texts from the audit log. Copies in backups and in calendar apps stay until they expire; the dialog says so. To lower it, events are copied into a new calendar.

### 1.1 Level 3: month blobs

The server stores opaque blobs and knows only the members, their roles, blob sizes and access times.

- **Content:** one blob per month with all events that start in it, plus one blob for recurring events and events longer than a month, which clients always load. A further blob holds the calendar's name, description and settings.
- **Names:** `HMAC(key derived from the calendar key, month)`, so the server doesn't learn the month. Sizes are padded to steps.
- **Concurrent writes:** `If-Match` on the blob's version; on `412` the client loads the new version, merges by event id and retries.
- **Older versions** are kept for 30 days, so a faulty client can't destroy a month.
- **Permissions:** only for the whole calendar, as `read`, `edit` and `manage`; the server enforces who may load and store blobs. There is no `free_busy`, no `contribute` and no override, because the server can't filter.
- **Not available:** feeds, share links, CalDAV, sync, free/busy for others, booking pages, server-side imports, server reminders, API access to contents.
- **On the device:** recurrence, search, conflict checks and reminders (scheduled by the packaged apps; the web app only while open).
- **All keys lost:** everything is lost, including times.

## 2. What works at levels 1 and 2

| Aspect | 0 `standard` | 1 `details_encrypted` | 2 `content_encrypted` |
|---|---|---|---|
| Our own web app and apps | everything | everything except the server-side imports below | as 1 |
| iCal feeds, share links | full projection | title and times | times with cover title, else "Busy" |
| CalDAV server, reading | full projection | title and times | times with cover title, else "Busy" |
| CalDAV server, writing (§2.1) | ✓ | times and title | times and cover title |
| CalDAV client, Google / Microsoft sync ([sync.md](sync.md)) | full or busy-only | outgoing: title and times; incoming: times and title | outgoing: times with cover title, else "Busy"; incoming: times only |
| Free/busy, conflict checks | ✓ | ✓ | ✓ |
| Reminders | email, Telegram, push with title | neutral text by default, title optional | neutral text ("Event at 18:00") |
| Recurrence expansion | server | server | server |
| Search, category filter | server | titles on the server, the rest on the device | on the device |
| Booking pages | ✓ | calendar blocks times; bookings go into a separate level 0 calendar | as 1 |
| `.ics` upload | server | parsed and encrypted on the device | as 1 |
| `.ics` subscription, LLM import | ✓ | ✗ (use a separate level 0 calendar) | ✗ |
| API tokens, `/changes` | full | encrypted fields as ciphertext | as 1 |
| All keys lost | n/a | details lost | title and details lost |

### 2.1 Writing from calendar apps

Apps such as Apple Calendar have no key, so everything they send reaches the server in clear text. Writing is therefore a switch per calendar, **off by default**, with a hint that the text typed there is public.

| Sent by the app | Level 1 | Level 2 |
|---|---|---|
| Times, recurrence, status | stored | stored |
| Title | stored as title | stored as **cover title**; the busy label sent back unchanged is ignored |
| Description, location, URL, categories | not stored | not stored |

`PUT` returns no `ETag` ([ical-caldav.md](ical-caldav.md)), so the app fetches the event again and shows what was stored. An event without an encrypted title shows its cover title in our apps, which offer to add private texts. Existing encrypted texts are never changed by such a write.

Events that arrive through the CalDAV client at level 2 bring times only. Their titles are not taken over as cover titles, because busy-only viewers would then see them.

## 3. Mapping to permission levels

The permission engine ([permissions.md](permissions.md)) stays the authority for *who may see what*; keys enforce it cryptographically on top.

At level 3 every member gets the calendar key; the rest of this section applies to levels 1 and 2, except for revoking and new readers, which work the same.

| Effective level | Key material (levels 1 and 2) |
|---|---|
| `none` | No key, event not delivered. |
| `free_busy` | **Never gets a key.** Sees times and the cover title. |
| `read`, `edit`, `manage` | Can unwrap the event key. |

- Each event has a random **event key** that encrypts its content.
- **Normal case:** the event key is wrapped with the **calendar key**, and the calendar key is wrapped once per reader. A new reader needs one key, not one per event.
- **Events whose readers differ from the calendar's** (overrides): the event key is not wrapped with the calendar key, but for each reader directly.
- **Revoke:** the next authorised client creates a new calendar key for new and changed events. Content already seen **cannot be recalled** ([ical-caldav.md §1.4](ical-caldav.md#14-caching-etags-and-performance)).
- **New readers** wait until a client that holds the key wraps it for them. Until then they see the event as `free_busy`.

## 4. Key management

- **Per-user key pair** (X25519), generated on the first device. The private key never leaves devices unencrypted. It is unlocked with a **passkey** (PRF extension) where supported. The account password is not used: the server receives it at login, and weak ones could be guessed from a stolen database.
- **A password reset never loses texts.** The private key is random and independent of the password. The server stores one encrypted copy per way in (each passkey, the recovery code, the trusted person); each of them opens the same key.
- **Ways back in:** another signed-in device (QR code), a synced passkey, the **recovery code** shown at setup, for shared calendars another reader, who has to confirm it, and optionally a **trusted person** chosen in advance. The trusted person has to confirm too; the user is notified and can object for a few days.
- **No escrow:** the operator holds no spare key. The encrypted texts are lost only if none of these ways is left.
- **Substituted keys:** invite links carry a secret in the URL fragment, clients warn when a member's key changes, and two people can compare fingerprints.
- **Algorithms:** AES-256-GCM for content, HPKE (RFC 9180) for wrapping; WebCrypto and audited libraries only, no custom crypto.
- **Format:** versioned and padded. Ciphertext is bound to the calendar and a content id, not to the event id, because the server copies it when a series is split.
- The audit log and event history of encrypted calendars contain ciphertext only.
- The offline agenda ([overview.md](overview.md)) keeps encrypted fields only as ciphertext in the browser and shows them after unlocking.
- Clients validate URLs and formatting after decryption, because the server can't.

### 4.1 Delivery of the client code

The web app encrypts in the browser, but the browser loads the web app from a server. Code in the page cannot prove that the page itself is genuine, so this is handled outside of it:

- The web app's files are hosted separately from the api and the database, with separate access.
- Releases are reproducible and their checksums are published, so that a browser extension or, later, the browser itself (WAICT) can compare them.
- Packaged apps for phones and desktops carry the same code signed and never load it from a server. The signing key is not on the server, so taking over the server is not enough to change them. Users still trust the publisher and the store.

An external security review takes place before launch.

## 5. Cover titles

Built for level 0. At levels 1 and 2 it stays readable: it is the text a user deliberately makes public.

| Rule | Value |
|---|---|
| Field | `coverTitle` on events, nullable, trimmed, max 200 chars, same validation as `title` |
| Who sets it | anyone who may edit the event (`Le ≥ edit`) |
| `free_busy` viewers | see `coverTitle` (if set) instead of the generic "Busy"; still never description, location or the real title |
| `read` and above | see the real `title` **and** `coverTitle`, so editors know what outsiders see |

Status: **built** in the API and web app (event dialog, busy rendering). **From M4** feeds use it: `free_busy` VEVENTs get `SUMMARY:<coverTitle>` instead of the busy label; the same projection applies to CalDAV (M8) and Google/Microsoft sync.

## 6. Opt-in

- **Create dialog:** a "Privacy" section directly below the name with one card per level, `standard` preselected, never behind "Advanced". It lists what an encrypted level can't do before the calendar is created.
- **First encrypted calendar:** two ways back in are required: the recovery code, which is shown and partly asked back, and a passkey, second device or trusted person. Without them no encrypted calendar is created.
- **Account settings, "Encryption":** state, devices, recovery code, passkeys, trusted person and the user's own default for new calendars.
- **Calendar settings, "Encryption":** level, members waiting for a key, writing from calendar apps, raising the level.
- A lock marks encrypted calendars wherever their name appears.
- The poly edition offers the same choice and mentions it during onboarding ([editions.md](../product/editions.md)).

## 7. Comparables

Phrased cautiously; check current vendor documentation before using in marketing.

- **Proton Calendar** encrypts event content but, per its documentation, not times and recurrence: close to level 2.
- **Tuta** says it encrypts all calendar data including times and works in its own clients: close to level 3.
