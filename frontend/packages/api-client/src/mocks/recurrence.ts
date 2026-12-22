const day = 24 * 60 * 60 * 1000
const codes = ['SU', 'MO', 'TU', 'WE', 'TH', 'FR', 'SA']
const iso = (ms: number) => new Date(ms).toISOString().slice(0, 10)

/** Rules without an end are expanded this far (days after the start). */
const horizon = 2 * 366

/**
 * The dates of an RRULE from the series' first one (which always counts), for the rules the app
 * builds: `FREQ`, `INTERVAL`, `COUNT`, `BYMONTH`, `BYMONTHDAY` and `BYDAY` with ordinals. `UNTIL` is
 * left to the caller (it depends on the zone).
 */
export function mockRuleDates(rrule: string, startDate: string): string[] {
  const p = Object.fromEntries(rrule.split(';').map((x) => x.split('=') as [string, string]))
  const interval = Number(p.INTERVAL ?? 1)
  const count = Number(p.COUNT ?? Infinity)
  const start = Date.parse(startDate)
  const s = new Date(start)
  const weekStart = codes.indexOf(p.WKST ?? 'MO')
  const week = (ms: number) => ms - ((new Date(ms).getUTCDay() - weekStart + 7) % 7) * day
  const byDay = p.BYDAY?.split(',')
  const byMonthDay = p.BYMONTHDAY?.split(',').map(Number)
  const byMonth = p.BYMONTH?.split(',').map(Number)

  const matches = (ms: number): boolean => {
    const d = new Date(ms)
    const months =
      (d.getUTCFullYear() - s.getUTCFullYear()) * 12 + d.getUTCMonth() - s.getUTCMonth()
    const period =
      p.FREQ === 'DAILY'
        ? (ms - start) / day
        : p.FREQ === 'WEEKLY'
          ? (week(ms) - week(start)) / (7 * day)
          : p.FREQ === 'MONTHLY'
            ? months
            : d.getUTCFullYear() - s.getUTCFullYear()
    if (period % interval !== 0) return false
    const last = new Date(Date.UTC(d.getUTCFullYear(), d.getUTCMonth() + 1, 0)).getUTCDate()
    const date = d.getUTCDate()
    const code = codes[d.getUTCDay()]!
    if (byMonth && !byMonth.includes(d.getUTCMonth() + 1)) return false
    if (byMonthDay && !byMonthDay.includes(date) && !byMonthDay.includes(date - last - 1)) {
      return false
    }
    if (byDay) {
      return [
        code,
        `${Math.ceil(date / 7)}${code}`,
        `${-Math.ceil((last - date + 1) / 7)}${code}`,
      ].some((c) => byDay.includes(c))
    }
    if (byMonthDay || p.FREQ === 'DAILY') return true
    if (p.FREQ === 'WEEKLY') return d.getUTCDay() === s.getUTCDay()
    return date === s.getUTCDate() && (p.FREQ === 'MONTHLY' || d.getUTCMonth() === s.getUTCMonth())
  }

  const dates = [startDate]
  for (let i = 1; i <= horizon && dates.length < count; i++) {
    if (matches(start + i * day)) dates.push(iso(start + i * day))
  }
  return dates
}

/** A rule with other `COUNT`/`UNTIL` parts. */
export function mockRuleWithEnd(rrule: string, end: string): string {
  return [...rrule.split(';').filter((x) => !/^(COUNT|UNTIL)=/.test(x)), end].join(';')
}
