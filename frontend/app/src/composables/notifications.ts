import type { Ref } from 'vue'
import { useQuery } from '@tanstack/vue-query'
import type { NotificationSettingsResponse } from '@scalenderplus/api-client'
import { api } from '@/api'
import { call } from '@/lib/apiError'

export const notificationSettingsKey = ['me', 'notifications'] as const

/** The settings with the `ETag` of `GET /me/notifications` (the `If-Match` of changes). */
export interface NotificationSettings {
  settings: NotificationSettingsResponse
  etag: string | null
}

/** `GET /me/notifications`; asks every `pollMs` while that is a number (waiting for Telegram). */
export function useNotificationSettings(pollMs: Ref<number | false>) {
  return useQuery({
    queryKey: notificationSettingsKey,
    queryFn: async (): Promise<NotificationSettings> => {
      const { data, response } = await call(api.GET('/api/v1/me/notifications'))
      return { settings: data, etag: response.headers.get('ETag') }
    },
    refetchInterval: pollMs,
  })
}
