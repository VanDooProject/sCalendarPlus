import { computed, toValue, type MaybeRefOrGetter } from 'vue'
import { useMutation, useQuery, type QueryClient } from '@tanstack/vue-query'
import type { components } from '@scalendarplus/api-client'
import { api } from '@/api'
import { ApiError, call } from '@/lib/apiError'
import { leaveTo } from '@/lib/leave'
import { bookingKeys } from './booking'

export type Brand = components['schemas']['BrandResponse']
export type BrandList = components['schemas']['BrandListResponse']

export const brandKeys = {
  all: ['brands'] as const,
  /** Mine (`null`) or an organization's. */
  list: (organizationId: string | null) => ['brands', 'of', organizationId] as const,
  calendar: (calendarId: string) => ['brands', 'calendar', calendarId] as const,
}

const retry = (count: number, error: unknown) => !(error instanceof ApiError) && count < 2

export function useBrands(organizationId: MaybeRefOrGetter<string | null>) {
  return useQuery(
    computed(() => {
      const id = toValue(organizationId)
      return {
        queryKey: brandKeys.list(id),
        queryFn: async () =>
          (
            await call(
              api.GET('/api/v1/brands', {
                params: { query: id === null ? {} : { organizationId: id } },
              }),
            )
          ).data,
        retry,
        staleTime: 0,
      }
    }),
  )
}

/** The brands a booking page of the calendar can use. */
export function useCalendarBrands(calendarId: MaybeRefOrGetter<string>) {
  return useQuery(
    computed(() => ({
      queryKey: brandKeys.calendar(toValue(calendarId)),
      queryFn: async () =>
        (
          await call(
            api.GET('/api/v1/calendars/{id}/brands', {
              params: { path: { id: toValue(calendarId) } },
            }),
          )
        ).data,
      enabled: toValue(calendarId) !== '',
      retry,
      staleTime: 0,
    })),
  )
}

export async function loadBrand(id: string) {
  const { data, response } = await call(
    api.GET('/api/v1/brands/{id}', { params: { path: { id } } }),
  )
  return { brand: data, etag: response.headers.get('ETag') ?? '*' }
}

export async function uploadLogo(id: string, file: File) {
  return (
    await call(
      api.PUT('/api/v1/brands/{id}/logo', {
        params: { path: { id } },
        // The image itself is the body; the generated type only knows text.
        body: file as unknown as string,
        bodySerializer: (body) => body as unknown as BodyInit,
        headers: { 'Content-Type': file.type },
      }),
    )
  ).data
}

/** After a change of a brand; booking pages lose a deleted one. */
export async function refreshBrands(queryClient: QueryClient) {
  await Promise.all([
    queryClient.invalidateQueries({ queryKey: brandKeys.all }),
    queryClient.invalidateQueries({ queryKey: bookingKeys.pages }),
  ])
}

/** Opens the provider's checkout for own branding: mine (`null`) or an organization's. */
export function useBrandingCheckout(organizationId: MaybeRefOrGetter<string | null>) {
  return useMutation({
    mutationFn: async () => {
      const id = toValue(organizationId)
      const request =
        id === null
          ? api.POST('/api/v1/billing/branding/checkout-session')
          : api.POST('/api/v1/orgs/{id}/branding/checkout-session', { params: { path: { id } } })
      return (await call(request)).data
    },
    onSuccess: ({ url }) => leaveTo(url),
  })
}
