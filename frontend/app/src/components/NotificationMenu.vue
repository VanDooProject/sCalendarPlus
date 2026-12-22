<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useMutation, useQuery, useQueryClient } from '@tanstack/vue-query'
import { Bell, CheckCheck, Settings } from '@lucide/vue'
import { UiButton, UiMenu, UiMenuItem, UiMenuSeparator } from '@scalenderplus/ui'
import type { NotificationResponse } from '@scalenderplus/api-client'
import { api } from '@/api'
import { useClock } from '@/composables/timeFormat'
import { call } from '@/lib/apiError'

/** The bell in the header: the newest notifications and how many are unread. */
const { t, locale } = useI18n()
const clock = useClock()
const queryClient = useQueryClient()

const key = ['notifications'] as const
const list = useQuery({
  queryKey: key,
  queryFn: async () =>
    (await call(api.GET('/api/v1/notifications', { params: { query: { limit: 20 } } }))).data,
  refetchInterval: 60_000,
})
const items = computed(() => list.data.value?.items ?? [])
const unread = computed(() => list.data.value?.unread ?? 0)

const markRead = useMutation({
  mutationFn: async (body: { ids: string[] } | { upTo: string }) => {
    await call(api.POST('/api/v1/notifications/read', { body }))
  },
  onSuccess: () => queryClient.invalidateQueries({ queryKey: key }),
})

function open(item: NotificationResponse) {
  if (!item.read) markRead.mutate({ ids: [item.id] })
}

function readAll(event: Event) {
  event.preventDefault() // keeps the menu open
  const newest = items.value[0]
  if (newest) markRead.mutate({ upTo: newest.id })
}

const when = computed(
  () =>
    new Intl.DateTimeFormat(locale.value, {
      dateStyle: 'medium',
      timeStyle: 'short',
      ...clock.value,
    }),
)
/** Only paths of this app: the API never sends anything else. */
const target = (item: NotificationResponse) =>
  item.link?.startsWith('/') ? item.link : { name: 'calendar' }
</script>

<template>
  <UiMenu testid="notifications-menu" @update:open="(shown) => shown && list.refetch()">
    <template #trigger>
      <UiButton
        variant="ghost"
        size="icon"
        class="relative"
        :aria-label="
          unread ? t('notifications.openUnread', { n: unread }) : t('notifications.open')
        "
        data-testid="notifications-trigger"
      >
        <Bell class="size-5" aria-hidden="true" />
        <span
          v-if="unread"
          class="absolute top-0.5 right-0.5 flex h-4 min-w-4 items-center justify-center rounded-full bg-primary px-1 text-[0.625rem] leading-none font-semibold text-on-primary"
          aria-hidden="true"
          data-testid="notifications-unread"
          >{{ unread > 99 ? '99+' : unread }}</span
        >
      </UiButton>
    </template>
    <div class="max-h-[min(28rem,70dvh)] w-80 max-w-[calc(100vw-1.5rem)] overflow-y-auto">
      <p class="px-2.5 py-2 text-sm font-semibold">{{ t('notifications.title') }}</p>
      <p
        v-if="!items.length"
        class="px-2.5 pb-3 text-sm text-on-surface-muted"
        data-testid="notifications-empty"
      >
        {{ list.isError.value ? t('notifications.failed') : t('notifications.empty') }}
      </p>
      <UiMenuItem
        v-for="item in items"
        :key="item.id"
        as-child
        class="h-auto! items-start! py-2"
        @select="open(item)"
      >
        <RouterLink :to="target(item)" :data-testid="`notification-${item.id}`">
          <span
            class="mt-1.5 size-2 shrink-0 rounded-full"
            :class="item.read ? 'bg-transparent' : 'bg-primary'"
            aria-hidden="true"
          />
          <span class="min-w-0 flex-1">
            <span class="block break-words" :class="item.read ? '' : 'font-semibold'">
              {{ item.title }}
              <span v-if="!item.read" class="sr-only">{{ t('notifications.unreadMark') }}</span>
            </span>
            <span class="block break-words whitespace-pre-line text-on-surface-muted">{{
              item.text
            }}</span>
            <span class="block text-xs text-on-surface-muted">{{
              when.format(new Date(item.createdAt))
            }}</span>
          </span>
        </RouterLink>
      </UiMenuItem>
    </div>
    <UiMenuSeparator />
    <UiMenuItem v-if="unread" data-testid="notifications-read-all" @select="readAll">
      <CheckCheck aria-hidden="true" />{{ t('notifications.readAll') }}
    </UiMenuItem>
    <UiMenuItem as-child>
      <RouterLink :to="{ name: 'settings-notifications' }">
        <Settings aria-hidden="true" />{{ t('notifications.settings') }}
      </RouterLink>
    </UiMenuItem>
  </UiMenu>
</template>
