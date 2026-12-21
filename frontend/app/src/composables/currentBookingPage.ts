import { inject, provide, type ComputedRef, type InjectionKey } from 'vue'
import type { BookingPageResponse } from '@scalenderplus/api-client'

/** The booking page of `/booking/:pageId/…`, loaded by the parent view. */
export interface CurrentBookingPage {
  page: ComputedRef<BookingPageResponse>
  etag: ComputedRef<string>
}

const key: InjectionKey<CurrentBookingPage> = Symbol('booking page')

export const provideBookingPage = (page: CurrentBookingPage) => provide(key, page)

export function useCurrentBookingPage(): CurrentBookingPage {
  const page = inject(key)
  if (!page) throw new Error('No booking page provided')
  return page
}
