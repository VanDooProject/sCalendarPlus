import type { EmbeddedCalendarResponse, EmbeddedEventResponse } from '@scalendarplus/api-client'
import type { RouteLocationNormalized } from 'vue-router'
import type { IssuedShareLink } from '@/composables/feeds'
import { contrastText } from './calendarView'

/** The views of the widget (`?view=`); a week grid is too wide for most website columns. */
export const widgetViews = ['month', 'agenda'] as const
export type WidgetView = (typeof widgetViews)[number]

export function parseWidgetView(value: string | null): WidgetView | null {
  return widgetViews.find((v) => v === value) ?? null
}

/** An event of the widget for FullCalendar; busy ones carry no title and are not clickable. */
export function toWidgetEvent(event: EmbeddedEventResponse, calendar: EmbeddedCalendarResponse) {
  const busy = event.title === null
  const color = event.color ?? calendar.color
  return {
    id: event.id,
    title: event.title ?? '',
    start: (event.allDay ? event.start.date : event.start.utc) ?? '',
    end: (event.allDay ? event.end.date : event.end.utc) ?? '',
    allDay: event.allDay,
    color,
    contrastColor: contrastText(color),
    className: busy ? 'scal-busy' : '',
    interactive: !busy,
    extendedProps: { source: event, busy },
  }
}

/** Registration can still be made: a place, or one on the waiting list. */
export const canRegister = (event: EmbeddedEventResponse) =>
  event.registration?.state === 'open' || event.registration?.state === 'waitlist'

/** The booking page of an event inside the frame; the calendar's secret stays the fragment, for the way back. */
export const registrationRoute = (
  event: EmbeddedEventResponse,
  route: RouteLocationNormalized,
) => ({
  name: 'embed-book',
  params: { slug: event.registration!.slug },
  query: { ...route.query, date: event.id },
  hash: route.hash,
})

/** Back to the calendar from {@link registrationRoute}; null on booking pages embedded on their own. */
export function calendarRoute(route: RouteLocationNormalized) {
  if (route.name !== 'embed-book' || !/^#[\w-]+$/.test(route.hash)) return null
  const query = { ...route.query }
  delete query.date
  return { name: 'embed-calendar', query, hash: route.hash }
}

/** The widget's address: the secret is the fragment, which browsers never send to a server. */
export const widgetUrl = (link: IssuedShareLink) =>
  `${new URL(link.url).origin}/embed/calendar#${link.token}`

const escapeAttribute = (value: string) =>
  value.replaceAll('&', '&amp;').replaceAll('"', '&quot;').replaceAll('<', '&lt;')

const scriptUrl = (link: IssuedShareLink) => `${new URL(link.url).origin}/embed.js`

export const widgetSnippet = (link: IssuedShareLink, title: string) =>
  `<scal-calendar calendar="${link.token}" title="${escapeAttribute(title)}"></scal-calendar>\n<script async src="${scriptUrl(link)}"></script>`

/**
 * The two values a Wix custom element asks for (`embed.js` derives the same tag). The secret is in
 * the fragment of the script's address, which browsers never send to a server.
 */
export const widgetWixElement = (link: IssuedShareLink) => ({
  serverUrl: `${scriptUrl(link)}#calendar=${link.token}`,
  tagName: `scal-calendar-${link.token.slice(0, 8).toLowerCase()}`,
})

export const widgetIframe = (link: IssuedShareLink, title: string) =>
  `<iframe src="${widgetUrl(link)}" title="${escapeAttribute(title)}" style="width:100%;height:800px;border:0"></iframe>`
