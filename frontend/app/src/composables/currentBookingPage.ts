import { inject, provide, type ComputedRef, type InjectionKey } from 'vue'
import { useI18n } from 'vue-i18n'
import { useQueryClient } from '@tanstack/vue-query'
import type { BookingPageResponse, SaveBookingPageRequest } from '@scalenderplus/api-client'
import { useToast } from '@scalenderplus/ui'
import { api } from '@/api'
import { call } from '@/lib/apiError'
import { isApiError } from '@/lib/errorMessages'
import { bookingKeys } from './booking'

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

/** Saves the current page as a whole; the settings and the form tab each change their part. */
export function useSavePage() {
  const { t } = useI18n()
  const toast = useToast()
  const queryClient = useQueryClient()
  const { page, etag } = useCurrentBookingPage()

  /** The page alone: `exact`, because its appointments did not change. */
  const reload = (id = page.value.id) =>
    Promise.all([
      queryClient.invalidateQueries({ queryKey: bookingKeys.page(id), exact: true }),
      queryClient.invalidateQueries({ queryKey: bookingKeys.pages, exact: true }),
    ])

  async function savePage(body: SaveBookingPageRequest) {
    const { id } = page.value
    try {
      await call(
        api.PUT('/api/v1/booking-pages/{id}', {
          params: { path: { id }, header: { 'If-Match': etag.value } },
          body,
        }),
      )
    } catch (error) {
      if (isApiError(error, 'precondition_failed')) await reload(id)
      throw error
    }
    await reload(id)
    toast.success(t('bookingPages.saved'))
  }
  return { savePage, reload }
}
