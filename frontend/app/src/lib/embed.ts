/** Whether this document is an embed page (`/embed/…`), the only ones other websites may frame. */
export const isEmbedPath = (path: string = location.pathname) => path.startsWith('/embed/')

/** Query options of embed pages: `?theme=light|dark&lang=en|de&view=month|agenda`. Null on every other page. */
export function embedOption(name: 'theme' | 'lang' | 'view'): string | null {
  if (typeof location === 'undefined' || !isEmbedPath()) return null
  return new URLSearchParams(location.search).get(name)
}

export type EmbedMessage = { type: 'scal:height'; height: number } | { type: 'scal:booked' }

/**
 * Tells `embed.js` on the embedding website. Any origin may embed, so messages never contain
 * anything about the guest or the appointment.
 */
export function postToHost(message: EmbedMessage): void {
  if (window.parent !== window) window.parent.postMessage(message, '*')
}
