import { check, sleep } from 'k6'
import { Rate, Trend } from 'k6/metrics'
import { call, createUsers, get, pick } from './lib.js'

/**
 * Calendar apps polling feeds: 200 requests/s, 90 % of them for a feed that has not changed (304).
 * Meanwhile somebody changes an event every 5 seconds.
 */
const rate = Number(__ENV.RATE || 200)
const duration = __ENV.DURATION || '60s'

const notModified = new Rate('feed_not_modified')
const unchangedTime = new Trend('feed_304_ms', true)
const fullTime = new Trend('feed_200_ms', true)

export const options = {
  setupTimeout: '5m',
  summaryTrendStats: ['avg', 'med', 'p(95)', 'p(99)', 'max'],
  scenarios: {
    polling: {
      executor: 'constant-arrival-rate',
      exec: 'poll',
      rate,
      timeUnit: '1s',
      duration,
      preAllocatedVUs: 50,
      maxVUs: 200,
    },
    changes: { executor: 'constant-vus', exec: 'change', vus: 1, duration },
  },
  thresholds: {
    'checks{scenario:polling}': ['rate>0.999'],
    dropped_iterations: ['count==0'],
    feed_304_ms: ['p(95)<100'],
    feed_200_ms: ['p(95)<500'],
  },
}

export function setup() {
  return createUsers(Number(__ENV.USERS || 100)).map((user) => {
    const first = get(user.feed, null, 'feed (first)')
    return { ...user, etag: first.headers.Etag }
  })
}

/** ETags this virtual user has seen since the start. */
const etags = {}

export function poll(users) {
  const user = pick(users)
  // Every 11th request comes from an app that loads the whole feed anew.
  const etag = Math.random() < 0.09 ? null : etags[user.feed] || user.etag
  const response = get(user.feed, null, 'feed', etag ? { 'If-None-Match': etag } : {})
  check(response, { 'feed is 200 or 304': (r) => r.status === 200 || r.status === 304 })
  notModified.add(response.status === 304)
  ;(response.status === 304 ? unchangedTime : fullTime).add(response.timings.duration)
  if (response.headers.Etag) etags[user.feed] = response.headers.Etag
}

export function change(users) {
  const user = pick(users)
  const at = new Date(Date.now() + 86400000).toISOString().slice(0, 19)
  call(
    'POST',
    '/api/v1/events',
    {
      calendarId: user.calendarId,
      title: `Changed ${Date.now()}`,
      start: { dateTime: at, timeZone: 'Europe/Berlin' },
      end: { dateTime: at },
    },
    user.cookie,
  )
  sleep(5)
}
