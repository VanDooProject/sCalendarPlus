# Operations Runbook

For whoever operates production. Setup is in [coolify.md](coolify.md) (production: §15). Commands run as root on the Coolify server unless stated otherwise; they need only Docker and a checkout of this repository.

```sh
git clone https://github.com/VanDooProject/sCalendarPlus.git /opt/scalenderplus && cd /opt/scalenderplus
export DB=<database-uuid>      # Coolify → database → the host in "Postgres URL (internal)" = container name
```

## 1. Where things are

| What | Where |
|---|---|
| Is it up? | `https://<app>/health/ready` (database reachable, schema current), Actions → `uptime` |
| Logs | Coolify → resource → *Logs* (`api`, `worker`, `web`, `migrate`), JSON lines; errors carry the `traceId` that the user sees in an error response |
| Deployed version | Coolify → resource → *Environment Variables* → `IMAGE_TAG` |
| Backups | the S3 bucket: `scalenderplus/{recent,weekly,monthly}/<UTC time>.dmp.age`, encrypted |
| `$BACKUP` | the backup container: `backup-<resource uuid>` |
| Private backup key | password manager, not on the server |
| Database shell | `docker exec -it $DB psql -U scal scal` |

## 2. Incidents

| Symptom | Check | Do |
|---|---|---|
| `/health/ready` is 503, `/health/live` is 200 | `docker exec $DB pg_isready`; disk space (`df -h`); logs of `api` | Start the database. If the disk is full: delete old images (`docker image prune`), then start it. |
| 502 or a timeout from the proxy | Are `web` and `api` healthy in Coolify? | *Restart* the resource. If it broke with a deployment: roll back. |
| A deployment failed in `migrate` | Log of `migrate` | The previous containers keep running. Fix forward with a new release; never edit the migration history by hand. |
| Errors since a release | Logs by `traceId` | Roll back: set `IMAGE_TAG` to the previous version → *Redeploy*. Migrations are expand/contract, so the previous version works with the new schema. |
| Emails or other background work is late | Log of `worker`; `SELECT type, count(*) AS queued, count(dead_at) AS given_up, min(run_at) FROM jobs GROUP BY 1;` | *Restart* `worker`. Interrupted jobs run again when their lease (5 min) ends; `last_error` tells why jobs were given up. |
| Data was lost or damaged | When did it start? | §3. First run `docker exec $BACKUP backup now`, so today's state is kept too. |
| A shared calendar is reported, or an account sends spam | Admin console, *Reports* | [abuse-takedown.md](abuse-takedown.md) |

## 3. Restore

Everything written after the backup is lost: at most 6 hours with the schedule of [coolify.md §15](coolify.md#15-production-on-coolify). `deploy/backup/restore.sh` restores next to the live database, checks the result, and then swaps the two by renaming. The replaced database stays until you drop it.

1. Get the backup (`backup list` shows all; `backup fetch <path>` takes a given one instead of the newest):

    ```sh
    docker exec "$BACKUP" backup fetch > backup.dmp.age
    ```

    If the server is gone, on any machine with the bucket's settings in a file `backup.env` (`BACKUP_S3_…` as in coolify.md §15):

    ```sh
    docker run --rm --env-file backup.env ghcr.io/vandooproject/scalenderplus-backup:latest fetch > backup.dmp.age
    ```

2. If the server is new: create the database and the application as in [coolify.md §15](coolify.md#15-production-on-coolify), but don't deploy the application yet. Set the same `DATA_PROTECTION_CERTIFICATE` as before (§5).
3. Coolify → application → *Stop*, so nothing writes any more.
4. Restore. The script shows the last migration, row counts and the newest audit entry of the backup, then asks for the database name. The private key is needed only for this step, so delete the file from the server afterwards:

    ```sh
    export BACKUP_KEY_FILE=scalenderplus-backup.key
    deploy/backup/restore.sh backup.dmp.age "$DB"
    ```

5. Coolify → application → *Deploy*. `migrate` brings an older backup up to the current schema.
6. Check `https://<app>/health/ready`, sign in, open a calendar.
7. Queued emails come back with the backup, so some may be sent a second time.
   Data that was deleted for good after the backup is deleted again: the script copies the list of deletions from the replaced database, and `migrate` works it off. Two exceptions:
   - The live database is lost and you restore an older backup than the newest: pass the newest one too, `ERASURES_FROM=newest.dmp.age deploy/backup/restore.sh …`. Deletions after the newest backup are not known to anyone; repeat them when people ask again.
   - The script says that the backup is older than the table `erasures`: after the deploy, run the command it printed, then `docker exec <api container> dotnet SCalendarPlus.Api.dll reapply-erasures`.

   If `migrate` warns `Not deleted, because they own calendars, groups or organizations in this backup that were not deleted`, a calendar, group or organization changed hands between the backup and the deletion. The audit entries `calendar.transferred` and `group.*`, `organization.*` in the replaced database (`scal_before_<time>`) show who has it now. Give it to that person (`calendars.owner_user_id` or `owner_group_id`, `group_members`), then run `reapply-erasures` as above.
8. When everything works, drop the replaced database with the command that the script printed.

To undo the swap: stop the application, then in `docker exec -it $DB psql -U scal template1`:

```sql
ALTER DATABASE scal RENAME TO scal_bad;
ALTER DATABASE scal_before_<time> RENAME TO scal;
ALTER DATABASE scal WITH ALLOW_CONNECTIONS true;
```

## 4. Restore drill

Before the public beta, then every three months, and after changing the PostgreSQL major version or the backup settings.

1. Throwaway restore: restores a dump into a temporary PostgreSQL, migrates it with the production release and starts the api on it. No environment is touched and the containers have no way out to the internet.

    ```sh
    IMAGE_TAG=<version in production> BACKUP_KEY_FILE=scalenderplus-backup.key deploy/backup/drill.sh backup.dmp.age
    ```

    If the key ring is encrypted, also set `DATA_PROTECTION_CERTIFICATE` to the value from your password manager. It must end with `RESTORE DRILL PASSED`. Use a backup **from the bucket** (§3 step 1) and the private key from your password manager: that also proves the off-site copy, its credentials and the key.
2. Restore into staging: §3 with staging's database, then from any machine:

    ```sh
    pnpm -C e2e install && pnpm -C e2e exec playwright install chromium
    E2E_FULLSTACK_BASE_URL=https://<staging> pnpm -C e2e exec playwright test --project=fullstack smoke
    ```

    Staging now holds personal data of real users. Keep `EMAIL_ENABLED=false` there, or queued emails go out from staging. Afterwards drop both databases' production data: swap back to the replaced database (§3, "To undo the swap") and `DROP DATABASE scal_bad`.
3. Write down the date, the dump's age and how long it took:

| Date | Dump taken | Duration | Result |
|---|---|---|---|
| – | – | – | no drill on production data yet |

CI runs both scripts on every change of the images (`e2e (fullstack)` in `ci.yml`), so they work with the current schema. That doesn't replace the drill: only the drill tests your bucket, credentials, key and data size.

## 5. Secrets

| Secret | Rotate |
|---|---|
| Database password | `docker exec -it $DB psql -U scal scal -c '\password scal'`; then change it in Coolify on the database and in `DATABASE_URL` of the application → *Redeploy*. Requests fail between the two steps. |
| SMTP password | Create the new one at the provider, set `SMTP_PASSWORD`, *Redeploy*, delete the old one. |
| S3 key of the backups | Create a new key at the provider, set `BACKUP_S3_ACCESS_KEY` and `BACKUP_S3_SECRET_KEY`, *Redeploy*, `docker exec $BACKUP backup now`, delete the old key. |
| Backup key pair | `backup keygen`, replace `BACKUP_AGE_RECIPIENTS`, *Redeploy*. Existing backups still need the old private key: keep it until they have expired. |
| `PRODUCTION_COOLIFY_TOKEN` | Coolify → *Keys & Tokens*: new token, replace the GitHub secret, delete the old token. |
| Cookie and link signing keys (`data_protection_keys`) | They rotate every 90 days by themselves and are encrypted with `DATA_PROTECTION_CERTIFICATE` if it is set ([coolify.md §4](coolify.md#key-ring-certificate)). **A restore needs the certificate that was in use when the backup was made.** If it is lost, or if the keys leaked (with a stolen database copy: if no certificate was set or it leaked too): stop the application, `DELETE FROM data_protection_keys;`, *Deploy*. Everyone is signed out, and confirmation and reset links that were already sent stop working, and linked CalDAV accounts have to be connected again. If the keys leaked, their owners should also change those passwords. |

A leaked backup that someone can decrypt (or a leaked plain dump) is a personal data breach: it holds every calendar, email address, password hash and the signing keys. Rotate the signing keys, and assess the duty to notify the authority within 72 hours (GDPR Art. 33).
