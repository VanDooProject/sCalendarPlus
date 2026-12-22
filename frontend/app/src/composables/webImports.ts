import { computed, toValue, type MaybeRefOrGetter } from 'vue'
import { useQuery, type QueryClient } from '@tanstack/vue-query'
import type { ApprovalResponse } from '@scalendarplus/api-client'
import { api } from '@/api'
import { call } from '@/lib/apiError'

export const importKeys = {
  ofCalendar: (id: string) => ['web-imports', id] as const,
  approvals: ['approvals'] as const,
  approvalList: (sourceId: string | null) => ['approvals', 'list', sourceId] as const,
  approvalCount: ['approvals', 'count'] as const,
}

/** The web pages imported into a calendar (`manage`); refreshed while a run is due or running. */
export function useWebImports(calendarId: MaybeRefOrGetter<string>) {
  return useQuery(
    computed(() => ({
      queryKey: importKeys.ofCalendar(toValue(calendarId)),
      queryFn: async () =>
        (
          await call(
            api.GET('/api/v1/calendars/{id}/web-imports', {
              params: { path: { id: toValue(calendarId) } },
            }),
          )
        ).data.items,
      staleTime: 0,
      refetchInterval: (query: { state: { data?: { nextRunAt: string | null }[] } }) =>
        query.state.data?.some((i) => i.nextRunAt && Date.parse(i.nextRunAt) <= Date.now())
          ? 3_000
          : false,
    })),
  )
}

/** How many imported entries wait for my approval (the badge in the navigation). */
export function useApprovalCount() {
  return useQuery({
    queryKey: importKeys.approvalCount,
    queryFn: async () => (await call(api.GET('/api/v1/approvals/count'))).data.count,
    staleTime: 60_000,
    refetchInterval: 5 * 60_000,
  })
}

/** The entries that wait for my approval, by date (every page). */
export function useApprovals(sourceId: MaybeRefOrGetter<string | null>) {
  return useQuery(
    computed(() => ({
      queryKey: importKeys.approvalList(toValue(sourceId)),
      queryFn: async (): Promise<ApprovalResponse[]> => {
        const items: ApprovalResponse[] = []
        let cursor: string | undefined
        do {
          const { data } = await call(
            api.GET('/api/v1/approvals', {
              params: {
                query: { sourceId: toValue(sourceId) ?? undefined, limit: 200, cursor },
              },
            }),
          )
          items.push(...data.items)
          cursor = data.nextCursor ?? undefined
        } while (cursor)
        return items.sort((a, b) => startOf(a).localeCompare(startOf(b)))
      },
      staleTime: 0,
    })),
  )
}

const startOf = ({ proposed: { start } }: ApprovalResponse) => start.dateTime ?? start.date ?? ''

/** After a decision or a change of an import: lists, badge and the calendar's events. */
export async function refreshImports(queryClient: QueryClient) {
  await Promise.all([
    queryClient.invalidateQueries({ queryKey: ['web-imports'] }),
    queryClient.invalidateQueries({ queryKey: importKeys.approvals }),
    queryClient.invalidateQueries({ queryKey: ['events'] }),
  ])
}
