# DPIA and Sub-processors (poly deployment)

> **Draft.** Prepared from what the software does. It is not legal advice and not a finished assessment: the DPIA owner ([roadmap open question 15](../roadmap.md#open-questions)) has to complete the fields in [brackets], judge the risks and sign it before the poly deployment takes real accounts.

Applies to the poly deployment only ([editions.md §7.1](editions.md#71-gdpr-art-9)), as far as features are built. Planned features are listed in §7 and need an update of this document before they go live.

## 1. Responsibilities

| Role | Who |
|---|---|
| Controller | [legal entity of the poly operator] |
| DPIA owner | [name] |
| Data protection officer | [name, or why none is required] |
| Processor (hosting and development) | [company], under a data processing agreement [date] |
| Lead supervisory authority | [authority] |

**Why a DPIA is needed (Art. 35):** the service is aimed at a community whose membership alone suggests information about sex life, sexual orientation and relationships, and it processes such data for all its users. [Confirm against the list of the competent authority.]

## 2. Processing

| Purpose | Data | Legal basis (proposal) | Kept |
|---|---|---|---|
| Account and sign-in | Email, display name, password hash, second factor, passkeys, signed-in browsers, language, time zone, consent version and time | Contract, Art. 6(1)(b); for the special category Art. 9(2)(a) | Until 14 days after the user asks for deletion |
| Shared calendars | Titles, cover titles, descriptions, locations, times, who may see what, constellation memberships | same | Until deleted by the user or with the account; see §5 for shared calendars |
| Invitations | Email address of the invited person, constellation, role | Legitimate interest of the inviting person, Art. 6(1)(f) [review: the invitation itself can reveal special-category data] | 30 days after it expires or is withdrawn |
| Calendar feeds | Secret link per user, time of access | Contract | Until the link is replaced or the account is deleted |
| External calendars a user subscribes to | Their address (often a secret link) and the entries behind it, fetched by the server | Contract | Until the user removes the subscription or the calendar |
| Calendar accounts a user connects (CalDAV) | Server, user name, encrypted password, the entries of the connected calendars; with two-way sync, entries are also written to that server | Contract | Until the user disconnects the account or deletes their own |
| Apps a user connects | Names and last use of app passwords and API tokens; the secrets only hashed | Contract | Until revoked and the account is deleted [review: revoked ones stay until then] |
| Security and accountability | Audit entries with the browser, sign-in failures; no IP addresses | Legitimate interest, Art. 6(1)(f) | Browser and contents 90 days, the entry itself [period]; pseudonymised when the account is deleted. Periods are settings ([data-model.md §11](../architecture/data-model.md#11-retention)) |
| Notifications, reminders and digests | Title and text of the notice in the app; the same by email, push or Telegram, where switched on for the deployment and by the user; reminders per entry | Contract | Notices 90 days; settings until the account is deleted |
| Personal data export | A zip with the user's data and calendars, built on request | Legal obligation, Art. 6(1)(c) | 7 days after it was built |
| Administration of the instance | Admins see email address, name, plan, counts of calendars and constellations, suspensions; not the entries | Legitimate interest, Art. 6(1)(f) | with the account |
| Reports of shared links and booking pages (abuse) | Reason, optional email address of the reporter | Legitimate interest, Art. 6(1)(f) | Text and address until the report is resolved |
| Payment (only with billing) | Plan, status, payment provider's customer id; card data stays with the provider | Contract; tax law for invoices | [statutory period] |

**Affected people:** account holders, invited people without an account, and **third parties named in entries** (partners, metamours, children) who never agreed to anything.

**Consent:** a separate, unticked checkbox at sign-up, stored with its version and time. The wording is a draft in `frontend/app/src/editions/poly/consent.ts`. The user withdraws it by deleting the account.

**Not done:** no analytics, no advertising, no third-party fonts or scripts, no automated decisions, no profiling. Private events are never sent to a language model.

## 3. Sub-processors

Keep this list as short as it is. Every addition needs a data processing agreement, an update here and in the privacy policy.

| Service | Purpose | Sees | Needed | Provider and region |
|---|---|---|---|---|
| Hosting | Runs the application and database | Everything stored (§4) | yes | [provider, EU region, agreement date] |
| Backup storage | Encrypted database backups at a second provider | Encrypted copies | yes | [provider, EU region, agreement date] |
| Email delivery (SMTP) | Confirmation, password reset, invitations, account notices, notifications, reminders, digests | Address and text of the email; no names of people, constellations or calendars and no titles with `BRAND_DISCREET_MESSAGES` | only with email on | [provider, EU region, agreement date] |
| Payment provider | Subscriptions | Email, payment data, plan | only with billing on | [provider; note transfers outside the EU] |

Not sub-processors, but recipients chosen by the user: calendar apps that subscribe to a feed or connect with an app password (Google, Apple, Microsoft and others), servers of calendar accounts connected with two-way sync, and whatever uses an API token. They receive a copy of what the user may see. The privacy policy has to say so.

## 4. Measures in place

| Area | Measure |
|---|---|
| Separation | Own deployment, database, backups, domain and operator; nothing shared with the standard edition except the server, if chosen |
| Access between users | Permission per event, enforced by the server for the app, api and feeds; people without access get no hint that something exists |
| Less detail for others | Free/busy level, and cover titles instead of the real title |
| Transport and storage | TLS; passwords hashed; passwords of connected calendar accounts encrypted with a key of the application, which is itself encrypted when a key ring certificate is set; disk encryption [confirm with the hosting provider]; backups encrypted at rest |
| Accounts | Two-factor authentication, passkeys, list of signed-in browsers that can be signed out one by one, lockout after failed sign-ins, rate limits, no disclosure whether an address has an account |
| Traceability | Audit entries for changes to access and for what admins do; the admin console shows no entries of users |
| Rights | Deletion by the user in the app (14 days to cancel); access and portability by a data export the user requests in the app |
| Deletion in backups | By rotation, at most 6 months |

**Limit that must be stated openly:** the operator and the hosting provider can technically read entries. End-to-end encryption as an opt-in per calendar (privacy levels 1 to 3) is planned, not built; whoever does not turn it on stays readable ([privacy-levels.md](../architecture/privacy-levels.md)).

## 5. Risks

Likelihood and severity are proposals for the owner to correct.

| # | Risk | Likelihood | Severity | What reduces it | Remaining risk |
|---|---|---|---|---|---|
| R1 | An outsider reads the database or a backup and people are outed | low | very high | Separation, encryption at rest, few sub-processors | [medium; lower only for calendars with end-to-end encryption, once built] |
| R2 | A user shares an entry with the wrong person | medium | high | Per-event permissions, access explanation in the event, cover titles | [ ] |
| R3 | Someone nearby sees the app, an email or a notification | medium | high | Emails without names (`BRAND_DISCREET_MESSAGES`), neutral name of the installed app (`PUBLIC_APP_NAME`), quick-hide | [ ] |
| R4 | A former partner keeps access | medium | high | Removing members, signing out other browsers, replacing feed links, revoking app passwords and API tokens; content already seen or synced cannot be recalled | [ ] |
| R5 | A calendar app's provider or a connected calendar server receives special-category data | high | medium | User's own choice, explained in the privacy policy; free/busy detail for others | [ ] |
| R6 | Third parties are named without knowing it | high | medium | Terms ask for restraint [add wording]; contact address for requests by third parties [add] | [ ] |
| R7 | The operator or an authority accesses entries | low | very high | Few people with access [name them], EU hosting | [medium; lower only for calendars with end-to-end encryption, once built] |
| R8 | Consent is not free or not informed | low | medium | Separate checkbox, plain text, no extra purposes | [ ] |
| R9 | Entries in shared calendars outlive the author's account | medium | medium | The author's name is removed; the user is told before deleting | [ ] |

If a high risk remains after the owner's review, the authority must be consulted before launch (Art. 36).

## 6. Before launch

- [ ] Fields in [brackets] completed, agreements signed with every sub-processor in §3
- [ ] Consent wording approved, `draft` removed from its version, `SIGNUP_CONSENT_VERSION` set to it
- [ ] Privacy policy, imprint and terms of the poly operator published (`PUBLIC_BRAND_*_URL`)
- [ ] Views of future users or their representatives heard, or the reason for not doing so recorded (Art. 35(9))
- [ ] Process for access requests that the export does not cover, and for breach notification within 72 hours named: [who, how]
- [ ] `BRAND_DISCREET_MESSAGES=true` and `PUBLIC_APP_NAME` set
- [ ] Key ring certificate set (`DATA_PROTECTION_CERTIFICATE`) and a copy kept outside the server
- [ ] Restore drill done on the poly deployment
- [ ] Decision recorded: [launch / launch with conditions / consult the authority], [name, date]

## 7. Update this document when these are switched on

| Feature | What changes |
|---|---|
| Push notifications in the browser (built, off without a key pair) | Browser vendors' push services become recipients: they see that and when a message arrives, not its content (encrypted for the browser). Lock screens show the text, so `BRAND_DISCREET_MESSAGES=true` |
| Telegram notifications (built, off without a bot token) | Telegram becomes a recipient outside the EU. Proposal: keep it off in the poly deployment |
| Sign-in with Google or Microsoft (built, off without client ids) | The provider learns that the person uses this service. Proposal: keep it off |
| Google and Microsoft sync | Transfers of entries to these providers |
| Event directory and adult add-on | New purposes, moderation, age verification; needs its own assessment |
| Privacy levels 1 to 3 (opt-in) | Lower R1 and R7 for the calendars that use them |
