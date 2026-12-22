# Operations Runbook

For whoever operates production. Setup is in [coolify.md](coolify.md) (production: §12). Commands run as root on the Coolify server unless stated otherwise; they need only Docker and a checkout of this repository.

```sh
git clone https://github.com/VanDooProject/sCalenderPlus.git /opt/scalenderplus && cd /opt/scalenderplus
export DB=<database-uuid>      # Coolify → database → the host in "Postgres URL (internal)" = container name
```

## 1. Where things are

| What | Where |
|---|---|
| Is it up? | `https://<app>/health/ready` (database reachable, schema current), Actions → `uptime` |
| Logs | Coolify → resource → *Logs* (`api`, `worker`, `web`, `migrate`), JSON lines; errors carry the `traceId` that the user sees in an error response |
| Deployed version | Coolify → resource → *Environment Variables* → `IMAGE_TAG` |
| Backups on the server | `/data/coolify/backups/databases/<team>/<database>/pg-dump-scal-<unix time>-<id>.dmp` |
| Backups off-site | the S3 bucket, same path without the leading `/` |
| Database shell | `docker exec -it $DB psql -U scal scal` |

## 2. Incidents

| Symptom | Check | Do |
|---|---|---|
| `/health/ready` is 503, `/health/live` is 200 | `docker exec $DB pg_isready`; disk space (`df -h`); logs of `api` | Start the database. If the disk is full: delete old local backups and images (`docker image prune`), then start it. |
| 502 or a timeout from the proxy | Are `web` and `api` healthy in Coolify? | *Restart* the resource. If it broke with a deployment: roll back. |
| A deployment failed in `migrate` | Log of `migrate` | The previous containers keep running. Fix forward with a new release; never edit the migration history by hand. |
| Errors since a release | Logs by `traceId` | Roll back: set `IMAGE_TAG` to the previous version → *Redeploy*. Migrations are expand/contract, so the previous version works with the new schema. |
| Emails or other background work is late | Log of `worker`; `SELECT type, count(*) AS queued, count(dead_at) AS given_up, min(run_at) FROM jobs GROUP BY 1;` | *Restart* `worker`. Interrupted jobs run again when their lease (5 min) ends; `last_error` tells why jobs were given up. |
| Data was lost or damaged | When did it start? | §3. First press *Backup now*, so today's state is kept too. |

## 3. Restore

Everything written after the backup is lost: at most 6 hours with the schedule of [coolify.md §12](coolify.md#12-production-on-coolify). `deploy/backup/restore.sh` restores next to the live database, checks the result, and then swaps the two by renaming. The replaced database stays until you drop it.

1. Get the dump. The newest one on the server:

    ```sh
    ls -lt /data/coolify/backups/databases/*/*/pg-dump-scal-*.dmp | head
    ```

    From the bucket, if the server is gone (use a read-only key; `aws s3 ls --recursive` with the same options lists the files):

    ```sh
    docker run --rm -v "$PWD:/w" -w /w -e AWS_ACCESS_KEY_ID -e AWS_SECRET_ACCESS_KEY amazon/aws-cli \
      --endpoint-url https://<s3-endpoint> s3 cp "s3://<bucket>/<path>.dmp" backup.dmp
    ```

2. If the server is new: create the database and the application as in [coolify.md §12](coolify.md#12-production-on-coolify), but don't deploy the application yet.
3. Coolify → application → *Stop*, so nothing writes any more.
4. Restore. The script shows the last migration, row counts and the newest audit entry of the backup, then asks for the database name:

    ```sh
    deploy/backup/restore.sh backup.dmp "$DB"
    ```

5. Coolify → application → *Deploy*. `migrate` brings an older backup up to the current schema.
6. Check `https://<app>/health/ready`, sign in, open a calendar.
7. Queued emails come back with the backup, so some may be sent a second time. Accounts deleted after the backup come back too: delete them again (deletions are in the replaced database: `SELECT at, resource_id FROM audit_events WHERE resource_type = 'user' AND action LIKE '%delete%' ORDER BY at DESC;`, after `ALTER DATABASE … WITH ALLOW_CONNECTIONS true`).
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
    IMAGE_TAG=<version in production> deploy/backup/drill.sh backup.dmp
    ```

    It must end with `RESTORE DRILL PASSED`. Use a dump **downloaded from the bucket** (§3 step 1): that also proves the off-site copy and its credentials.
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

CI runs both scripts on every change of the images (`e2e (fullstack)` in `ci.yml`), so they work with the current schema. That doesn't replace the drill: only the drill tests your bucket, credentials and data size.

## 5. Secrets

| Secret | Rotate |
|---|---|
| Database password | `docker exec -it $DB psql -U scal scal -c '\password scal'`; then change it in Coolify on the database and in `DATABASE_URL` of the application → *Redeploy*. Requests fail between the two steps. |
| SMTP password | Create the new one at the provider, set `SMTP_PASSWORD`, *Redeploy*, delete the old one. |
| S3 key of the backups | Coolify → *S3 Storages*: new key, *Validate connection*, *Backup now*; then delete the old key. |
| `PRODUCTION_COOLIFY_TOKEN` | Coolify → *Keys & Tokens*: new token, replace the GitHub secret, delete the old token. |
| Cookie and link signing keys (`data_protection_keys`) | They rotate every 90 days by themselves. If they leaked (also with a stolen backup, which contains them): stop the application, `DELETE FROM data_protection_keys;`, *Deploy*. Everyone is signed out, and confirmation and reset links that were already sent stop working. |

A leaked backup is a personal data breach: it holds every calendar, email address, password hash and the signing keys. Rotate the signing keys, and assess the duty to notify the authority within 72 hours (GDPR Art. 33).
