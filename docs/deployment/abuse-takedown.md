# Abuse Takedown

What to do when somebody reports a publicly shared calendar. Reports come in through `/report-abuse` and appear in the admin console under Reports. Set `ABUSE_NOTIFY_EMAIL` to get an email when a link is reported (one per link until its reports are resolved). Without it, or with email switched off on the instance, look there regularly.

## 1. Make somebody an admin

Admins are set on the server, in a terminal of the `api` container:

```sh
dotnet SCalenderPlus.Api.dll admin grant olga@example.com
```

The account needs two-factor authentication before `/admin` opens. `admin revoke` takes the role away at once.

## 2. Judge the report

The report shows the calendar's name, the link's label, the reason and what the reporter wrote. The console shows no calendar contents. To see what the link shows, ask the reporter for the address if they left an email address; the server only stores a hash of it.

If you can't tell, leave the report open rather than dismissing it. Reports about possible crimes against life or safety go to the police first.

## 3. Act

| Finding | Action |
|---|---|
| Nothing wrong | Dismiss |
| One bad calendar | Take down: the link stops at once and for good |
| The account exists for abuse | Take down, then open the creator's account and suspend it. This stops all its links and feeds and ends its sessions within a minute |
| Many new accounts do the same | Turn off "Sign-up" or "Share links" under Features until it is over |

Calendar apps and Google keep what they already loaded until their next refresh.

Write the reason into the note so that somebody else can follow it later. It stays in the audit log.

## 4. Tell the people involved

The app sends no emails about this. By hand:

1. **Reporter**, if they left an address: say what you decided. Do this **before** resolving the report, because resolving deletes the address.
2. **Creator** of the link: say what was taken down, why, and how to object. Their email address is in the account details. Hosting services in the EU owe them this statement (Digital Services Act, Art. 17).

## 5. Undo

- A suspension: Accounts, Details, Lift suspension. Feeds and remaining links work again.
- A takedown can't be undone. The creator makes a new link.
