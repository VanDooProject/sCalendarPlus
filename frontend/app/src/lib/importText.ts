import type { ApprovalContentResponse, ImportApproverResponse } from '@scalendarplus/api-client'

type Translate = (key: string, named?: Record<string, unknown>) => string

/** Intervals offered for an import, in hours. */
export const importIntervals = [1, 6, 12, 24, 168, 672] as const

/** Codes of failed runs with a text of their own (`imports.runErrors`). */
const runErrors = new Set([
  'address_not_allowed',
  'blocked_by_robots',
  'unreachable',
  'http_error',
  'too_large',
  'unsupported_content',
  'is_calendar_file',
  'no_content',
  'llm_not_configured',
  'llm_failed',
  'quota_exceeded',
])

export function runErrorText(t: Translate, code: string | null | undefined): string {
  return t(`imports.runErrors.${code && runErrors.has(code) ? code : 'internal'}`)
}

/** Any number of hours in words (an api client may have set another than the offered ones). */
export function intervalText(t: Translate, hours: number): string {
  if (hours === 1) return t('imports.interval.hourly')
  if (hours === 24) return t('imports.interval.daily')
  if (hours === 168) return t('imports.interval.weekly')
  return hours % 24 === 0
    ? t('imports.interval.days', { n: hours / 24 })
    : t('imports.interval.hours', { n: hours })
}

export function approverName(t: Translate, { principal, name }: ImportApproverResponse): string {
  const shown = name || t('imports.approvers.gone')
  if (principal.type !== 'group') return shown
  const role = principal.minRole ?? 'viewer'
  return role === 'viewer'
    ? t('calendarSettings.sharing.groupAll', { group: shown })
    : t('calendarSettings.sharing.groupMinRole', { group: shown, role: t(`groups.roles.${role}`) })
}

/** "Sat, 14 Nov 2026, 15:00 – 17:00" as on the page (the entry's own zone); all-day as dates. */
export function whenText(content: ApprovalContentResponse, locale: string): string {
  const date = { weekday: 'short', day: 'numeric', month: 'short', year: 'numeric' } as const
  // Wall-clock times are formatted as if they were UTC: no conversion to the reader's zone.
  const { start, end } = content
  if (content.allDay && start.date && end.date) {
    const format = new Intl.DateTimeFormat(locale, { ...date, timeZone: 'UTC' })
    const first = new Date(`${start.date}T00:00:00Z`)
    const last = new Date(Date.parse(`${end.date}T00:00:00Z`) - 86_400_000)
    return last > first ? format.formatRange(first, last) : format.format(first)
  }
  if (!start.dateTime || !end.dateTime) return ''
  return new Intl.DateTimeFormat(locale, {
    ...date,
    hour: 'numeric',
    minute: '2-digit',
    timeZone: 'UTC',
  }).formatRange(new Date(`${start.dateTime}Z`), new Date(`${end.dateTime}Z`))
}
