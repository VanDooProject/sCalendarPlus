import http from 'k6/http'
import { fail } from 'k6'

const base = __ENV.BASE_URL || 'http://127.0.0.1:8091'
const password = 'load test password 1'

/** Group size, and events per group calendar and per personal calendar. */
const groupSize = 10
const groupEvents = 300
const personalEvents = 100

/** The api only trusts X-Forwarded-Proto from its proxies; without https it refuses the session cookie. */
const headers = (cookie) => ({
  'Content-Type': 'application/json',
  'X-Requested-With': 'scal',
  'X-Forwarded-Proto': 'https',
  ...(cookie ? { Cookie: cookie } : {}),
})

export function call(method, path, body, cookie, expected = [200, 201, 202], extra = {}) {
  const response = http.request(method, base + path, body ? JSON.stringify(body) : null, {
    headers: { ...headers(cookie), ...extra },
    tags: { name: extra.name || path },
  })
  if (!expected.includes(response.status)) {
    fail(`${method} ${path}: ${response.status} ${response.body}`)
  }
  return response
}

export const get = (path, cookie, name, extra = {}) =>
  http.get(base + path, { headers: { ...headers(cookie), ...extra }, tags: { name } })

/** The Monday of this week, so that the data always lies around today. */
function monday() {
  const now = new Date()
  const day = Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), now.getUTCDate())
  return day - ((now.getUTCDay() + 6) % 7) * 86400000
}

const stamp = (time) => new Date(time).toISOString().replace(/[-:]|\.\d+/g, '')

/** `count` events in the 12 months around today; every 20th is a weekly series. */
function calendarFile(prefix, count) {
  const start = monday() - 90 * 86400000
  const step = (365 * 86400000) / count
  const lines = ['BEGIN:VCALENDAR', 'VERSION:2.0', 'PRODID:-//load test//EN']
  for (let i = 0; i < count; i++) {
    const at = start + Math.floor((i * step) / 900000) * 900000
    lines.push(
      'BEGIN:VEVENT',
      `UID:${prefix}-${i}@load.example.test`,
      `DTSTAMP:${stamp(start)}`,
      `DTSTART:${stamp(at)}`,
      `DTEND:${stamp(at + 5400000)}`,
      `SUMMARY:Event ${i} of ${prefix}`,
      'LOCATION:Sports hall 2',
      'DESCRIPTION:Please bring your own water bottle and be there ten minutes early.',
    )
    if (i % 20 === 0) lines.push('RRULE:FREQ=WEEKLY;COUNT=20')
    lines.push('END:VEVENT')
  }
  lines.push('END:VCALENDAR', '')
  return lines.join('\r\n')
}

function fillCalendar(name, groupId, count, cookie) {
  const id = call(
    'POST',
    '/api/v1/calendars',
    { name, defaultTimeZone: 'Europe/Berlin', groupId },
    cookie,
  ).json('id')
  const response = http.post(
    `${base}/api/v1/calendars/${id}/ics-upload?dryRun=false`,
    calendarFile(name, count),
    { headers: { ...headers(cookie), 'Content-Type': 'text/calendar' }, tags: { name: 'upload' } },
  )
  if (response.status !== 200) fail(`import: ${response.status} ${response.body}`)
  return id
}

/**
 * Creates `count` users through the api: groups of ten that share a group calendar, plus a personal
 * calendar for each. Returns their session cookie, feed path and personal calendar.
 */
export function createUsers(count) {
  const run = Date.now().toString(36)
  const users = []
  let token
  for (let i = 0; i < count; i++) {
    const email = `load-${run}-${i}@example.test`
    call('POST', '/api/v1/auth/register', { email, password, displayName: `User ${i}` })
    const login = call('POST', '/api/v1/auth/login', { email, password })
    const cookie = Object.values(login.cookies)
      .map(([c]) => `${c.name}=${c.value}`)
      .join('; ')
    if (i % groupSize === 0) {
      const name = `group-${run}-${i}`
      const group = call('POST', '/api/v1/groups', { name }, cookie).json('id')
      fillCalendar(name, group, groupEvents, cookie)
      const url = call(
        'POST',
        `/api/v1/groups/${group}/invites`,
        { role: 'member', maxUses: groupSize },
        cookie,
      ).json('url')
      token = decodeURIComponent(url.split('token=')[1])
    } else {
      call('POST', '/api/v1/invites/accept', { token }, cookie)
    }
    const calendarId = fillCalendar(`user-${run}-${i}`, undefined, personalEvents, cookie)
    const feed = call('POST', '/api/v1/feed-tokens', { scope: 'aggregate' }, cookie).json('url')
    users.push({ cookie, calendarId, feed: feed.replace(/^https?:\/\/[^/]+/, '') })
  }
  return users
}

export const pick = (list) => list[Math.floor(Math.random() * list.length)]
