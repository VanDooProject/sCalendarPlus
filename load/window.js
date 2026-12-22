import { check } from 'k6'
import { createUsers, get, pick } from './lib.js'

/** The web app showing a month (6 weeks) or a week, with series as their occurrences. */
const rate = Number(__ENV.RATE || 50)

export const options = {
  setupTimeout: '5m',
  summaryTrendStats: ['avg', 'med', 'p(95)', 'p(99)', 'max'],
  scenarios: {
    window: {
      executor: 'constant-arrival-rate',
      rate,
      timeUnit: '1s',
      duration: __ENV.DURATION || '60s',
      preAllocatedVUs: 50,
      maxVUs: 200,
    },
  },
  thresholds: {
    checks: ['rate>0.999'],
    dropped_iterations: ['count==0'],
    'http_req_duration{name:month}': ['p(95)<250'],
    'http_req_duration{name:week}': ['p(95)<250'],
  },
}

export const setup = () => createUsers(Number(__ENV.USERS || 100))

export default function (users) {
  const month = Math.random() < 0.5
  const start = Date.now() + Math.floor(Math.random() * 180 - 60) * 86400000
  const iso = (time) => encodeURIComponent(new Date(time).toISOString())
  const response = get(
    `/api/v1/events?from=${iso(start)}&to=${iso(start + (month ? 42 : 7) * 86400000)}` +
      '&timeZone=Europe%2FBerlin&expand=occurrences',
    pick(users).cookie,
    month ? 'month' : 'week',
  )
  check(response, {
    'window has events': (r) => r.status === 200 && r.json('items').length > 0,
  })
}
