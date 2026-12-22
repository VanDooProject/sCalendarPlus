# Load Tests

Two [k6](https://k6.io) scenarios in `load/`, run by hand before a release. They are not part of CI: shared runners are too noisy for timing.

| Script | What it does | Fails when |
|---|---|---|
| `feeds.js` | 100 aggregate feeds, 200 requests/s, about 90 % of them conditional and unchanged (`304`); one event changes every 5 seconds | an answer is neither `200` nor `304`, a request can't be started in time, p95 > 100 ms (`304`) or > 500 ms (`200`) |
| `window.js` | the web app's event window with occurrences, 50 requests/s, half of them 6 weeks and half one week | an answer is an error or empty, a request can't be started in time, p95 > 250 ms |

The setup creates the data through the api: groups of ten users, a group calendar with 300 events each, a personal calendar with 100 events per user, every 20th event a weekly series.

## Run

The overlay `load/docker-compose.yml` limits the api to 2 CPUs, publishes it on `127.0.0.1:8091` and lifts the rate limits. **Never** use it for a public instance, and run it only against an empty database.

```sh
docker compose -p scal-load -f deploy/docker-compose.yml -f load/docker-compose.yml --profile with-db up -d --build api
k6 run --no-usage-report load/feeds.js
k6 run --no-usage-report load/window.js
docker compose -p scal-load -f deploy/docker-compose.yml -f load/docker-compose.yml --profile with-db down -v
```

Variables (`-e NAME=value`): `BASE_URL`, `RATE` (requests per second), `DURATION`, `USERS`.

k6 and PostgreSQL need CPUs of their own. With fewer than 4 cores the results say more about the machine than about the api.

## Results

2026-12-22, api with 2 CPUs, PostgreSQL and k6 on the same 4-core machine, 60 s (window: 30 s):

| Scenario | Rate | p95 | p99 | Notes |
|---|---|---|---|---|
| Feeds, `304` | 200/s in total | 15 ms | 19 ms | 88 % of 12,001 requests |
| Feeds, `200` | | 16 ms | 26 ms | |
| Window, 6 weeks | 50/s in total | 15 ms | 20 ms | |
| Window, 1 week | | 14 ms | 20 ms | |

An unchanged feed costs almost as much as a full one here, because small feeds render quickly and most `200` answers come from the cache.
