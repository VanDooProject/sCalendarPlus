import { computed, toValue, type MaybeRefOrGetter } from 'vue'
import { infiniteQueryOptions, useInfiniteQuery, useQuery } from '@tanstack/vue-query'
import type { BookingPageResponse } from '@scalendarplus/api-client'
import { api } from '@/api'
import { ApiError, call } from '@/lib/apiError'

export const bookingKeys = {
  pages: ['booking-pages'] as const,
  page: (id: string) => ['booking-pages', id] as const,
  remoteCalendars: (id?: string) => ['booking-remote-calendars', id ?? null] as const,
  bookings: (id: string) => ['booking-pages', id, 'bookings'] as const,
  dates: (id: string) => ['booking-pages', id, 'dates'] as const,
  ofEvent: (id: string, recurrenceId?: string | null) =>
    ['event-registrations', id, recurrenceId ?? null] as const,
  publicPage: (slug: string) => ['public-booking-page', slug] as const,
  slots: (slug: string) => ['public-booking-page', slug, 'slots'] as const,
  publicDates: (slug: string) => ['public-booking-page', slug, 'dates'] as const,
  appointment: (token: string) => ['appointment', token] as const,
}

const retry = (count: number, error: unknown) => !(error instanceof ApiError) && count < 2

/** Booking pages of the calendars I manage. */
export function useBookingPages() {
  return useQuery({
    queryKey: bookingKeys.pages,
    queryFn: async () => (await call(api.GET('/api/v1/booking-pages'))).data.items,
  })
}

/** Remote calendars that can hold appointments: mine, and the one the page uses. */
export function useRemoteCalendars(pageId?: string) {
  return useQuery({
    queryKey: bookingKeys.remoteCalendars(pageId),
    queryFn: async () =>
      (
        await call(
          api.GET('/api/v1/booking-pages/remote-calendars', { params: { query: { pageId } } }),
        )
      ).data.items,
    retry,
  })
}

export interface BookingPageWithEtag {
  page: BookingPageResponse
  etag: string
}

export function useBookingPage(id: MaybeRefOrGetter<string>) {
  return useQuery(
    computed(() => ({
      queryKey: bookingKeys.page(toValue(id)),
      queryFn: async (): Promise<BookingPageWithEtag> => {
        const { data, response } = await call(
          api.GET('/api/v1/booking-pages/{id}', { params: { path: { id: toValue(id) } } }),
        )
        return { page: data, etag: response.headers.get('ETag') ?? '*' }
      },
      enabled: toValue(id) !== '',
      retry,
    })),
  )
}

/** Events linked to a page for registrations, and their dates with numbers. */
export function useBookingDates(pageId: MaybeRefOrGetter<string>, enabled = () => true) {
  return useQuery(
    computed(() => ({
      queryKey: bookingKeys.dates(toValue(pageId)),
      queryFn: async () =>
        (
          await call(
            api.GET('/api/v1/booking-pages/{id}/dates', {
              params: { path: { id: toValue(pageId) } },
            }),
          )
        ).data,
      enabled: enabled(),
      retry,
    })),
  )
}

/** Appointments of a page, or registrations for one of its dates, newest first, in pages of 50. */
export function useBookings(
  pageId: MaybeRefOrGetter<string>,
  date: MaybeRefOrGetter<string | undefined> = undefined,
) {
  return useInfiniteQuery(
    computed(() =>
      infiniteQueryOptions({
        queryKey: [...bookingKeys.bookings(toValue(pageId)), toValue(date) ?? null] as const,
        queryFn: async ({ pageParam }: { pageParam: string | undefined }) =>
          (
            await call(
              api.GET('/api/v1/booking-pages/{id}/bookings', {
                params: {
                  path: { id: toValue(pageId) },
                  query: { limit: 50, cursor: pageParam, date: toValue(date) },
                },
              }),
            )
          ).data,
        initialPageParam: undefined as string | undefined,
        getNextPageParam: (last) => last.nextCursor ?? undefined,
        retry,
      }),
    ),
  )
}
