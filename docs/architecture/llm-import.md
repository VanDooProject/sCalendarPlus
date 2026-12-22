# Import from web pages (LLM-assisted) with approval

A calendar manager points sCalendarPlus at an event page (venue program, league fixtures, school dates). Its events are read at regular intervals, and new, changed and vanished entries wait until an approver accepts them. **The language model is the last resort, not the first step.**

Code: `Core/WebImport`, `Application/WebImport`, `Infrastructure/WebImport`, `Api/WebImport`; UI in `components/imports` and `views/approvals`. Calendar files (`.ics`) are not handled here: such an address fails with `is_calendar_file` and belongs to the link subscriptions.

## 1. A run

Job `import.run`, planned by `ImportSchedule`; a changed or paused source invalidates its planned job through `schedule_id`.

1. **Preconditions:** `Import__Enabled`, calendar not frozen, the source's creator still has `Lc ≥ manage` (else the source pauses with `creator_lost_access`). Checked again when the result is stored, under the `AccessFence`: access revoked while the page was read stops the run.
2. **Fetch** (§3), conditional (`ETag`/`Last-Modified`). `304` → `unchanged`, free.
3. **Structured data:** schema.org events in JSON-LD → used directly, no language model, confidence 1.
4. **Text:** AngleSharp drops scripts, navigation, forms and hidden elements and keeps text with absolute links, cut at `Llm__MaxInputCharacters`. Same SHA-256 as the last successful run → `unchanged`, free.
5. **Quota:** monthly language model runs of the plan (`quota_exceeded`).
6. **Extraction** (§2), then **normalisation** (§4).
7. **Compare** with what was imported before (§5) → proposals to create, update or cancel.
8. **Approval** (§6): proposals wait, or are published at once if the import allows it.
9. The run is logged with counts, path, model and tokens; managers see the last one in the calendar settings.

Failed runs are retried after 2, 4, 8 and 16 hours (never later than the interval); the fifth failure in a row pauses the source (`too_many_failures`).

## 2. Extraction

`ILlmExtractor` returns events in a fixed JSON schema (title, start, end, all-day, zone, location, description, URL, status, external id, confidence).

| `Llm__Provider` | Use |
|---|---|
| `None` (default) | Only pages with JSON-LD can be imported; others fail with `llm_not_configured`. |
| `Anthropic` | Official .NET SDK, structured output. Default model `claude-sonnet-5-6` (`Llm__Model`). |
| `OpenAiCompatible` | Any endpoint with the OpenAI chat completions API (Ollama, vLLM, LiteLLM, …). |

The prompt (`ExtractionPrompt`, versioned, version stored per run) states today's date and the page's zone. The manager's wishes ("only home games", ≤ 500 characters) go in a separate block. **The page's text is sent to the configured provider**; operators must list it in their privacy policy.

## 3. Fetching safely

- `PublicHttpHandler`: `http`/`https` on ports 80/443; names are resolved by us, and private, loopback, link-local, CGNAT, multicast and metadata addresses (IPv4 and IPv6) are refused. The connection goes to the checked address (no DNS rebinding). At most 3 redirects, each checked again.
- 10 s to connect, 30 s in total, 3 MB.
- robots.txt is respected (cached 24 h) for the agent `Import__UserAgent`; no override. `Import__BlockedDomains` blocks domains with their subdomains.
- The manager confirms that they may import the page (stored with a timestamp).
- Pages that need JavaScript are not supported (`no_content`).

## 4. Normalisation

Dates are parsed with NodaTime in the entry's zone, else the source's. Dropped: entries without a date, past ones, and those more than 18 months ahead. Without an end an entry takes 2 hours. Text is plain (no HTML), trimmed and capped (title 200, description 2000 characters); links must be http(s). At most the plan's number of entries per run; pages with more are marked `incomplete`.

## 5. Matching

- **Key** per source: external id, else the entry's own link, else title + date + location. An entry whose link or id changed keeps its event if title and day match.
- **Changed on the page:** only fields that changed there, and that nobody edited in the calendar, are proposed. **Local edits win.**
- **Gone from the page:** after 2 complete runs without it a *cancellation* is proposed (status cancelled, nothing is deleted). Incomplete runs never count.
- **Possible duplicate:** similar title (≥ 0.6) on the same day as another event of the calendar → shown to the approver, never published without approval.
- **Rejected** proposals do not come back unless the page changes them. Deleted events are not imported again.

## 6. Approval

Each import has an approval mode and a list of approvers.

| Mode | Effect |
|---|---|
| `always` (default, forced on Free) | Nothing reaches the calendar before someone accepts it. |
| `when_unsure` (Pro, Team, self-host) | Entries with confidence ≥ 0.85 are published at once. Possible duplicates, cancellations and all entries of an unusual run (more than 3 times, or less than a third, of the usual count) still wait. |

**Who approves:** the calendar's managers always can. Besides them, up to 25 approvers per import: users, or groups with a minimum role. They must see the calendar (`Lc ≥ read`); who loses that access can no longer approve. One approval is enough. Approvers need no edit rights: accepting publishes on behalf of the import's creator.

**Waiting entries** are listed under *Approvals* (`/approvals`, with a count in the navigation): old and new values of updates, hints about duplicates and unsure entries, a link to the page, correct before accepting, accept or reject several at once. The first decision counts; a second one gets an error for that entry. Entries whose date has passed leave the list.

**Notification:** when a run adds or changes waiting entries, approvers with *notify* get one message per run (at most 10 entries listed, at most 50 recipients) with a link to the list, by mail and, if linked, in Telegram (type `import_approval`). Without approvers the managers get it. Access is checked when the message is queued. Without mail and Telegram, approvals work through the list and its count.

Accepting, rejecting and changes of imports are audited (`web_import.*`). The titles in decisions are cleared with the contents of the audit log (`Retention__AuditContentDays`).

## 7. Prompt injection and abuse

The model has no tools and no authority: it can only return entries in the schema, for one calendar, without any permission settings. The page is delimited and declared as untrusted, output is validated and shown as plain text, and by default a person approves every entry. With `when_unsure` a malicious page can publish entries into that calendar; that is the trade-off of this mode.

## 8. Limits per plan

See [plans.md](../product/plans.md): imports, shortest interval, language model runs per month, entries per run, publishing without approval. During the reverse trial the Free values apply. Over the monthly limit runs fail with `quota_exceeded` and go on in the next month.

## 9. Not implemented

- Cron schedules (only an interval in hours) and a dry run before saving.
- A global daily budget for Free, cost in money, alerts, and a pause between requests to the same domain across imports, and `Retry-After` (the landing's bot page describes what is implemented: change both together).
- Microdata, following "next page" links, pages that need JavaScript.
- A mail to managers when an import pauses, and automatic clean-up of old runs and decided entries.
- An evaluation of extraction quality against real pages and models. Tests use scripted model answers.
