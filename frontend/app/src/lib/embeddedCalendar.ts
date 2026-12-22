import type { EmbeddedCalendarResponse, EmbeddedEventResponse } from '@scalenderplus/api-client'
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
