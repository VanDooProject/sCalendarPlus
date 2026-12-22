# Plans, Limits and Pricing

## Principles

1. **Reverse trial on top of a Free plan that stays useful forever.** Every new account gets the **Pro plan's limits for 90 days** from its creation (`users.created_at`), then falls back to Free under the normal downgrade rules (over-limit stays, only growth is refused; nothing deleted, overrides stay enforced). People experience the core feature at full strength before they meet a limit. Free itself remains a complete product for a family or a small club: we gate **power** — scale, automation, fine-grained control, retention, integrations — never basic usefulness. Configured with `Plans__TrialDays` (default `90`, `0` disables, at most `3650`; other values fail start-up) and only active with billing on (`Billing__Provider=stripe`); self-host stays unlimited. The resource owner governs (principle 2): a trialing owner's group calendars have Pro limits for everyone in them. For a group's resources (its calendars, members and the overrides in its calendars) the trial counts from the earlier of the billing owner's and the group's creation (`groups.created_at`), so transferring billing to a new account never restarts it; personal resources count from the owner's account alone. **Decision:** the trial raises the calendar, group, member and override limits only; the LLM import quotas (sources, minimum interval, LLM runs per month) stay at the Free values during the trial, so new accounts can't be farmed for Pro LLM runs. LLM quotas switch to Pro values with a paid Pro plan.
2. **The resource owner's plan governs.** Limits and features on a calendar are determined by the plan of the calendar's owner (user; for group-owned calendars the group's billing owner `groups.owner_user_id`, or the organization owning the group). A free user inside a Pro-owned group calendar enjoys Pro features *in that calendar*. This makes one paying organizer enough for a whole club — the right buyer.
3. **Downgrades never delete and never leak.** Over-limit resources are frozen (read-only), not removed. Existing permission overrides **stay enforced**; only creating new ones is blocked.
4. **Limits are visible.** Every gated resource shows a usage meter; hitting a limit shows what upgrading unlocks.
5. **Server-side enforcement only** through one `IEntitlementService`; the UI merely reflects it.

## Tiers

| | **Free** | **Pro** | **Team** | **Self-host** |
|---|---|---|---|---|
| Target | Families, tiny clubs, trying it out | Organizers of clubs/communities, power users | Companies, larger associations | Own infrastructure |
| Billing subject | user | user | organization | – |
| Price (EUR, excl. VAT) | €0 | **€12 / month** or **€120 / year** | **€8 / seat / month** or €80 / seat / year, min. 3 seats | Paid license, planned (price open) |

### Seat definition (Team)

A seat is a distinct user who can **create or change content** in any org-owned calendar — effective `Lc ≥ contribute` via role default *or* direct grant, or holding an `edit` override on an org event (otherwise individual grants/overrides to viewers would bypass seats). **Read-only people are free** up to 10 × seats; beyond that each further 10 read-only people count as one seat. Clubs with 200 members and 8 organizers pay for 8 seats. This is a deliberate differentiator against per-user pricing.

How it is counted (`Core/Entitlements/Audience`, with the permission engine):

- Overrides count while their event is active (not ended), like the limit on events with overrides. Frozen calendars count too.
- A calendar whose members have the default access `contribute` makes every member of the group an editor. For a large audience, invite people as viewers or lower the calendar's access for members.
- `billing.reconcile` compares the seats in use with the subscription once a day and changes the quantity at Stripe in both directions; the difference is charged or credited pro rata. Nobody is locked out in between. While a payment is overdue the quantity stays.
- Checkout starts with the seats in use at that moment. Groups are usually brought in after it, so the first adjustment follows within a day.

### Organizations

- An organization is the billing subject of the groups brought into it; their calendars, members and overrides count against its plan, no longer against the plan of the group's billing owner. Personal calendars never belong to one.
- It has owners (subscription, name, deletion, roles), admins (groups, members, usage) and members. None of them gets access to calendars by it: access only comes from the groups, grants and overrides.
- Only an organization with Team (or on a self-hosted instance) takes groups, and there is no trial: otherwise each new organization would come with another set of Free limits.
- A group is brought in by its billing owner, who keeps that role and pays again when the group is taken out.
- When the subscription ends, the groups stay in and the Free limits apply as after any downgrade. Which calendars and groups stay active cannot be chosen for an organization: the oldest do.
- Organizations are offered only where the Team prices are configured.

### Own branding

A monthly add-on for booking pages: guests see the customer's name, logo and color on the page, in the embedded form, on the appointment's page and in emails, instead of ours. The domain and the sender address of emails stay ours.

| | On top of Pro | On top of Team | Reseller |
|---|---|---|---|
| Price (EUR, excl. VAT) | **€10 / month** | **€25 / month** per organization | by arrangement |
| Brands | 1 | 5 | custom |
| Booking pages per brand | 3 | 3 | custom |

- It needs a paid plan, or one given by an admin. The trial is none, and Free cannot buy it.
- Only booking pages that use a brand count. Pages with the standard look are not limited by it.
- It is a subscription of its own next to the plan's, always monthly. When the plan ends, the add-on is set to end with its period, so nobody pays for something they cannot use.
- Without the add-on everything keeps working: pages show the standard look and the brands stay stored. Brands can be prepared before buying, up to the same numbers.
- After a change to a smaller size the oldest brands, and the oldest pages of each, keep the look.
- A reseller's size is given by an admin together with the add-on ("Plans given by an admin"); the app only says "contact us".
- Booking pages name the product ("Powered by") on Free only.
- Self-hosted instances have it without limits.
- The numbers are configurable (`Plans__Branding__*`), and it is for sale only where its Stripe prices are set.

## Limits

| Limit / feature | Free | Pro | Team (per organization) | Why this number |
|---|---|---|---|---|
| Owned calendars | 3 | 30 | 300 | 3 covers personal + family + one club; power users split by topic. |
| Owned groups | 1 | 10 | unlimited | One club/family free; organizers of several groups pay. |
| Members per owned group | 15 | 150 | 1,000 | 15 = family or small team; a typical club section exceeds it → natural upgrade trigger. |
| **Editors** (distinct users with `Lc ≥ contribute` across all owned calendars) | 15 | 25 | unlimited, charged per seat | Stops one €12 Pro account from running a many-organizer organisation (10 groups × 150 members) that should be on Team; read-only audiences stay unlimited. |
| Group roles | fixed 4 | fixed 4 | + custom roles (later) | |
| **Events with permission overrides** (active, i.e. not ended, per owner) | **10** | unlimited | unlimited | Lets users *experience* the core feature weekly but not run a whole calendar on it. Past events don't count, so the limit doesn't punish history. |
| Override entries per event | 3 | 25 | 100 | Free covers "hide from everyone except X"; complex ACLs are power use. |
| `contribute` level & group-role defaults | ✓ | ✓ | ✓ | Core club workflow; gating it would kill adoption. |
| Share links | 1 per calendar (read or free/busy) | unlimited, with expiry | same as Pro | Gating the *more* private free/busy option made no sense. |
| Public embeddable widget | 1 calendar, with "Powered by" | unlimited, no branding | unlimited | Free widget = acquisition loop. |
| Personalised iCal feeds | ✓ unlimited | ✓ | ✓ | Native integration is the hook — never gate it. |
| Custom feed labels (own text/emoji, per-feed mode) | default labels only | ✓ | ✓ | |
| CalDAV | read-only | read/write | read/write | Two-way sync is a classic paid power feature. |
| External calendar accounts (CalDAV client) | receive only | two-way | two-way | Same line as for the CalDAV server. |
| **LLM import sources** | 1 | 10 | 50 | One school or league website free. |
| Minimum import interval | weekly | daily | hourly | Frequency drives cost. |
| LLM-processed runs / month (unchanged pages are free) | 8 | 300 | 2,000 (pooled) | Hard cost cap; ~€0.01–0.05 per run → Free ≤ €0.40/user/month worst case. |
| Max events extracted per run | 25 | 200 | 500 | |
| Auto-publish (skip review queue) | ✗ review always | ✓ | ✓ | Review on Free also limits abuse. |
| ICS subscription import (external .ics URL) | 1, every 24 h | 20, every 1 h | 100, every 15 min | No LLM cost but load. |
| Event history / audit log retention | 7 days | 1 year | 3 years | Retention is cheap to gate and valued by orgs. |
| Restore previous event version (later, M8) | ✗ | ✓ | ✓ | Not sold at paid launch. |
| Reminders | email + web push | same | same | Retention driver; keep free. |
| Email digests | weekly | daily/weekly | daily/weekly | |
| Personal API tokens | 1 (read-only scope) | 10 | 100 | Free can try the API. |
| Webhooks | ✗ | 5 endpoints | 50 endpoints | Integrations = power. |
| API rate limit (bearer tokens; web app sessions exempt, see api.md) | 60 req/min | 600 req/min | 1,200 req/min per org | |
| Own branding of booking pages | ✗, "Powered by" | add-on | add-on | See [Own branding](#own-branding). |
| Booking pages with a simple form (per page: the name and 3 more fields of any type) | ✓ | ✓ | ✓ | Three of e.g. phone, address, email and free text cover most appointments; every guest sees the product. |
| Complex booking forms: more fields, or fields that depend on an answer | ✗ | ✓ | ✓ | Businesses that route requests by form pay. |
| File uploads in booking forms | ✗ | ✓ | ✓ | Storage costs money. |
| Booking pages that store appointments only in a remote calendar | ✗ | ✓ | ✓ | Every request of a guest costs a request to another server. |
| Attachments (later) | ✗ | 1 GB | 5 GB + 1 GB/seat | |
| Admin console, org-wide audit export | ✗ | ✗ | ✓ | |
| SSO (OIDC/SAML, later) | ✗ | ✗ | ✓ | |
| Support | community | email, 2 business days | email, 1 business day | |

All numbers live in a single configuration, so marketing can tune them without a release: `PlansOptions` (`Application/Entitlements`) carries the numbers of this table as defaults, and every limit can be overridden per plan with `Plans__{Plan}__{Limit}` (empty = unlimited). Enforced so far: owned calendars, owned groups, members per group, events with overrides, override entries per event, ICS subscriptions with their minimum interval (`IcsSubscriptions`, `MinIcsSyncMinutes`; self-host: unlimited, 15 minutes), webhooks, embedded calendars, booking pages (`BookingFormFields`, `BookingFormFlows`, `BookingFormFiles`, `RemoteBookingPages`), editors, days of history, and the reverse trial (Pro limits until `trialEndsAt`). `GET /api/v1/me/entitlements` returns `{ plan, trialEndsAt, limits, usage }` (`null` = unlimited; [api.md](../architecture/api.md#me-implemented-m1)). A DB table `plan_limits` may replace the configuration with billing.

**Marketing copy of the numbers:** [`frontend/packages/plans/plans.json`](../../frontend/packages/plans/plans.json) holds the prices and limits of this page as data; the landing's pricing table is generated from it. Its unit test reads the defaults of `PlansOptions` from `EntitlementOptions.cs` and fails when an enforced limit, the set of enforced limits or `TrialDays` differs, so a changed backend default can't silently diverge from the published prices page (the CI `frontend` job runs when that file changes). The not yet enforced limits (imports, webhooks, …) are checked by review against this page. A deployment that overrides `Plans__*` builds its landing with the same numbers (edition overrides in `frontend/landing/src/editions/<edition>/index.ts`).

## Per-edition defaults

Each edition is an independent deployment ([editions.md](editions.md)) and tunes limits through its own `Plans__*` environment; prices and Stripe products are per deployment too.

| Limit | Standard Free | Poly Free (*proposal*) | Why |
|---|---|---|---|
| Events with permission overrides | 10 | unlimited or 50 | In the poly use cases nearly every event is shared selectively (date with one partner, busy for the rest); 10 would block normal use. |
| Override entries per event | 3 | 10 | Partner + metamours + constellation per event. |
| Members per owned group | 15 | 15 | Constellations are small; same as standard. |
| Trial | `Plans__TrialDays=90` | same | |

The poly landing advertises 50 and 10 (its plan overrides), so the poly deployment must set the same values. Set via `Plans__Free__EventsWithOverrides`, `Plans__Free__OverridesPerEvent`, `Plans__Free__MembersPerGroup` in the poly deployment ([coolify.md §4](../deployment/coolify.md#4-environment-variables)).

## Event history

`GET /audit` ([api.md](../architecture/api.md#history-implemented-m5)) shows who changed what in an event, calendar or group for `HistoryDays` of the owner's plan: Free 7, Pro 365, Team 1095, self-hosted unlimited. During the reverse trial the Pro value applies. The daily job `history.trim` deletes an entry 30 days after it stopped being visible. Old and new values of events are personal data of members, not only of the paying owner, so the data protection job clears them after 90 days, whatever the plan (`Retention__AuditContentDays`): older event entries say who changed what kind of thing and when, without the values. Changes of calendars, groups and permissions keep them.

## Upgrade triggers (where the paywall appears)

| Moment | Message |
|---|---|
| Creating the 11th active event with an override | "Private and locked entries are Pro's superpower — unlimited with Pro." |
| Inviting the 16th member into a group | "Your group is growing. Pro supports up to 150 members per group." |
| Creating a 2nd import source or choosing daily schedule | "Keep calendars filled automatically: 10 sources, daily, auto-publish." |
| Opening history older than 7 days | "See a year of changes with Pro." |
| Adding a webhook / 2nd API token | "Connect sCalendarPlus to your tools with Pro." |
| Org with > 1 Pro user in same group | Suggest Team (central billing, seats, admin console). |
| Trial ends in 7 days (email + in-app banner) | "Your Pro trial ends on {date}. After that the Free plan's limits apply. Nothing is deleted, but whatever is above the limits becomes read-only." |

Paywalls appear **in context, after the user tried to do something**, with a one-click upgrade and a "not now" that never nags again for 14 days. Implemented in the web app for the enforced limits ([overview.md §4.1](../architecture/overview.md#41-web-app-structure-implemented-m3)): the dialog shows the limit's numbers and the governing plan's wording from the `402` (Free, Pro trial with its end, paid Pro, Team, self-hosted); "See plans" leads to the billing page while a checkout is possible; without Stripe keys it says "coming soon". Its messages avoid fixed Pro numbers, since every limit is configurable per deployment.

## Downgrade and payment-failure behaviour

| Situation | Behaviour |
|---|---|
| Over calendar limit | Excess (newest first) become **frozen**: visible, feeds keep working; no create/edit/move-in, deletes and override *removal* allowed (so owners can clean up). The owner chooses which to keep active (`PUT /me/active-calendars`, billing page); the choice lasts, and room that appears goes to the oldest frozen one. |
| Over group limit | Excess groups frozen: membership unchanged, no invites/role changes; their calendars follow the calendar rule. Same choice (`PUT /me/active-groups`). |
| Overrides over limit (count or entries/event) | Existing overrides remain **enforced and editable only to remove**; no new overrides. |
| Members / editors over limit | Existing stay; no new members, and nothing that would make one more person an editor: joining, a higher role, a grant, a higher default access, a new group calendar, a transferred calendar or an `edit` override. Only the calendars of the plan's owner count, not ones that others shared with the group. |
| Complex booking forms, remote-only booking pages | Existing pages keep working and can be saved again; nothing may be added, and a page set back to storing here cannot return. |
| Import sources | Over-limit sources paused; schedule clamped to plan minimum; auto-publish → review. |
| Share links, API tokens, webhooks over limit | Existing share links keep working (revoking is the owner's choice); newest over-limit API tokens and webhooks (Free: all) are not used, but not deleted. |
| Custom feed labels / CalDAV write | Revert to default labels / read-only. |
| Audit/history | Older entries are hidden at once and deleted 30 days later; upgrading within that time brings them back. |
| Payment failed | Stripe dunning (3 retries over 14 days) → then downgrade as above. |
| Ownership transfer to a lower-plan subject | Same rules, applied immediately; UI warns before the transfer. For a calendar the transferred one is frozen, not the newest. |
| Reverse trial ended | A downgrade from Pro limits to Free: same rules. Entitlements are computed from `created_at`, so the limits apply at `trialEndsAt`; the daily job freezes what is over them. A reminder goes out 7 days before: one email per account (daily worker job `trial.remind`, recorded in `users.trial_reminder_sent_at`; not to accounts with a plan that is paid or given by an admin, suspended ones, unverified addresses or instances without email) and an in-app banner until dismissed. |

Freezing is done by `PlanEnforcementService` whenever a subscription changes, a calendar is deleted or transferred, a group is deleted or a group's billing is transferred, and daily at 02:30 UTC (`plans.enforce`) for everyone else. So after the end of a trial, creating is refused at once and freezing follows within a day. It never deletes anything, and upgrading unfreezes.

**Shared-quota note:** on a Free group calendar every contributor's overrides count against the billing owner's 10. A single member can exhaust it; the usage meter shows usage per creator and managers can remove overrides. Accepted for MVP; revisit with beta data.

## Plans given by an admin

An instance admin can give a user Pro or an organization Team without a subscription, for customers who pay outside Stripe, such as by invoice (`PlanGrantService`, table `plan_grants`), in the admin console in the details of the account or organization:

- With an end date or open-ended, and with a note for the admins that the customer never sees. A new grant replaces the current one, for example to extend it. It can be revoked at any time.
- Own branding can be given the same way, separately from the plan and with a custom number of brands and pages per brand. It works while the customer has a paid or given plan.
- It gives the whole plan. When it ends, the usual downgrade applies: limits at once, freezing within a day.
- It is refused while a subscription is active, because the customer would go on paying, and there is no checkout while it lasts.
- Team given this way has no seat charge: seats are shown, billing them is up to whoever writes the invoice.
- Organizations can only be created where the Team prices are configured, so without them only Pro can be given.
- With `Billing__Provider=none` nothing is limited and nothing can be given.
- Deleting the account or organization deletes its grants with their notes. The data export lists them without the note.

## Billing architecture (summary)

- `IBillingProvider` abstraction (customer, checkout, portal, subscriptions, webhook signature), implemented by `StripeBillingProvider`. With `Billing__Provider=none` it is never called: every subject resolves to plan `selfhost`.
- Stripe is the source of truth for subscriptions; we mirror state in `subscriptions` via webhooks (idempotent by event id). Entitlements are computed from the mirrored state, never by calling Stripe on the request path.
- Stripe Tax for EU VAT, Stripe Checkout and Customer Portal (no card forms of our own → minimal PCI scope).
- A webhook only says which customer changed; the state is then read from Stripe, so late or reordered events cannot bring back an old plan. A daily job (`billing.reconcile`) repairs lost webhooks and adjusts the seats of Team. `past_due` keeps the plan while Stripe retries; it ends when Stripe cancels or marks the subscription unpaid.
- Deleting an account ends its subscriptions at Stripe when the 14-day grace period is over, without a refund (job `billing.cancel`; the daily job catches what it missed).
- Web app: `/settings/billing` shows the plan, starts the checkout, opens the portal and shows the usage meters. The prices on it are constants (`frontend/app/src/lib/prices.ts`) and must match the Stripe prices. The page does not exist with plan `selfhost`.
- A subscription starts at the payment; days left of the reverse trial are not added.
- Configuration: `Billing__Provider=stripe|none`, `Billing__Stripe__SecretKey`, `Billing__Stripe__WebhookSecret`, price ids per plan/interval ([coolify.md §16](../deployment/coolify.md#16-stripe)).

## Self-host stance

- The full product is self-hostable with `Billing__Provider=none` (the default); plan `selfhost` defaults to **unlimited** for all limits. Operators can override any limit via `Plans__SelfHost__*` env vars (e.g. cap LLM runs because *they* pay the LLM bill).
- No license-key checks or phone-home in the code. LLM import requires the operator's own API key (or an OpenAI-compatible local endpoint).
- License: **proprietary, all rights reserved** ([`LICENSE`](../../LICENSE)). Self-hosting by others is planned as a **paid license** and is not offered yet; until then nobody but the owner may run the software.
- The marketing site and brand assets are not part of the self-host distribution.

## Pricing rationale

- **Pro at €12/month** is deliberately "pricey" vs. consumer calendars but cheap vs. Teamup's higher tiers and per-seat tools; the buyer is one organizer serving a whole group. Annual = 2 months free.
- **Team per seat (creators only)** scales with value for companies while staying affordable for associations with many passive members.
- Free costs us ≈ storage + feed bandwidth + ≤ 8 LLM runs/month; feed responses are cached (ETag), so the marginal Free user is < €0.10/month. **Trial users** cost about the same as Free users: the trial keeps the Free LLM quotas (≤ 8 runs/month, principle 1), and a global daily Free LLM budget is planned ([llm-import.md §8](../architecture/llm-import.md#8-limits-per-plan)), so account farming gains no LLM runs.
- Non-profit discount (50 % on Team) is recommended for registered associations — strong word-of-mouth in the club segment.
