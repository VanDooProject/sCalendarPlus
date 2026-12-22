import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useMutation, useQuery, useQueryClient } from '@tanstack/vue-query'
import { useToast } from '@scalenderplus/ui'
import type { SessionResponse } from '@scalenderplus/api-client'
import { api } from '@/api'
import { call } from '@/lib/apiError'

const sessionsKey = ['me', 'sessions'] as const

/** The browsers signed in to the account, and signing them out. */
export function useSignedInDevices() {
  const { t } = useI18n()
  const toast = useToast()
  const queryClient = useQueryClient()
  const sessions = useQuery({
    queryKey: sessionsKey,
    queryFn: async () => (await call(api.GET('/api/v1/auth/sessions'))).data.items,
  })
  const others = computed(() => sessions.data.value?.filter((s) => !s.current) ?? [])
  const refresh = () => queryClient.invalidateQueries({ queryKey: sessionsKey })

  const revoke = useMutation({
    mutationFn: (session: SessionResponse) =>
      call(api.DELETE('/api/v1/auth/sessions/{id}', { params: { path: { id: session.id } } })),
    onSuccess: () => toast.success(t('settings.sessions.revoked')),
    onSettled: refresh,
  })
  const revokeOthers = useMutation({
    mutationFn: () => call(api.POST('/api/v1/auth/sessions/revoke-others')),
    onSuccess: () => toast.success(t('settings.sessions.othersRevoked')),
    onSettled: refresh,
  })
  return { sessions, others, revoke, revokeOthers }
}
