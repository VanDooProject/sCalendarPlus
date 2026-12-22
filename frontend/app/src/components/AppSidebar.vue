<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import { useRoute } from 'vue-router'
import { computed, ref } from 'vue'
import {
  CalendarClock,
  CalendarDays,
  ClipboardCheck,
  Plus,
  Settings,
  ShieldCheck,
  Users,
} from '@lucide/vue'
import { useGroups } from '@/composables/groups'
import { useApprovalCount } from '@/composables/webImports'
import { useLoadState } from '@/composables/loadState'
import { useSession } from '@/composables/session'
import BrandMark from './BrandMark.vue'
import CalendarLayerList from './calendar/CalendarLayerList.vue'
import CategoryFilter from './calendar/CategoryFilter.vue'
import CreateCalendarDialog from './calendar/CreateCalendarDialog.vue'

defineEmits<{ navigate: [] }>()

const { t } = useI18n()
const createOpen = ref(false)
const route = useRoute()

/** Imported entries that wait for me; without any (most people) the page is not in the navigation. */
const approvalCount = useApprovalCount()
const waiting = computed(() => approvalCount.data.value ?? 0)

const sections = computed(() => [
  { to: { name: 'calendar' }, prefix: '/calendar', label: 'nav.calendar', icon: CalendarDays },
  ...(waiting.value > 0 || isCurrent('/approvals')
    ? [
        {
          to: { name: 'approvals' },
          prefix: '/approvals',
          label: 'nav.approvals',
          icon: ClipboardCheck,
          count: waiting.value,
        },
      ]
    : []),
  { to: { name: 'booking' }, prefix: '/booking', label: 'nav.booking', icon: CalendarClock },
  { to: { name: 'groups' }, prefix: '/groups', label: 'nav.groups', icon: Users },
  { to: { name: 'settings-profile' }, prefix: '/settings', label: 'nav.settings', icon: Settings },
])
const admin = {
  to: { name: 'admin-users' },
  prefix: '/admin',
  label: 'admin.title',
  icon: ShieldCheck,
} as const
const { user } = useSession()
const nav = computed(() => (user.value?.isAdmin ? [...sections.value, admin] : sections.value))

/** A section is current on its own pages and below (`/settings/security` → Settings). */
const isCurrent = (prefix: string) => route.path === prefix || route.path.startsWith(`${prefix}/`)

/** The user's groups (links to their pages). */
const groups = useGroups()
const groupsState = useLoadState(groups)
const isCurrentGroup = (id: string) => route.path.startsWith(`/groups/${id}`)
</script>

<template>
  <div class="flex h-full flex-col">
    <div class="flex h-16 shrink-0 items-center px-5">
      <RouterLink
        :to="{ name: 'calendar' }"
        class="rounded-lg focus-visible:outline-2 focus-visible:outline-offset-4 focus-visible:outline-focus"
        @click="$emit('navigate')"
      >
        <BrandMark />
      </RouterLink>
    </div>

    <nav :aria-label="t('nav.main')" class="px-3">
      <ul class="flex flex-col gap-0.5">
        <li v-for="item in nav" :key="item.prefix">
          <RouterLink
            :to="item.to"
            :data-testid="`nav${item.prefix.replace('/', '-')}`"
            :aria-current="isCurrent(item.prefix) ? 'page' : undefined"
            class="flex h-10 items-center gap-3 rounded-lg px-3 text-sm font-medium transition-colors focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-focus"
            :class="
              isCurrent(item.prefix)
                ? 'bg-primary-soft text-on-primary-soft'
                : 'text-on-surface-muted hover:bg-surface-hover hover:text-on-surface'
            "
            active-class=""
            exact-active-class=""
            @click="$emit('navigate')"
          >
            <component :is="item.icon" class="size-5 shrink-0" aria-hidden="true" />
            {{ t(item.label) }}
            <span
              v-if="'count' in item && item.count"
              class="ml-auto rounded-full bg-primary px-2 py-0.5 text-xs font-semibold text-on-primary"
              data-testid="approvals-count"
              ><span aria-hidden="true">{{ item.count }}</span
              ><span class="sr-only">{{
                t('nav.approvalsWaiting', { n: item.count }, item.count)
              }}</span></span
            >
          </RouterLink>
        </li>
      </ul>
    </nav>

    <div class="mt-8 flex min-h-0 flex-1 flex-col gap-8 overflow-y-auto px-3 pb-6">
      <section aria-labelledby="sidebar-calendars">
        <div class="flex items-center justify-between pr-1 pb-2 pl-3">
          <h2
            id="sidebar-calendars"
            class="text-xs font-semibold tracking-wider text-on-surface-muted uppercase"
          >
            {{ t('sidebar.calendars') }}
          </h2>
          <button
            type="button"
            class="inline-flex size-7 items-center justify-center rounded-md text-on-surface-muted hover:bg-surface-hover hover:text-on-surface focus-visible:outline-2 focus-visible:outline-focus"
            :aria-label="t('sidebar.newCalendar')"
            :title="t('sidebar.newCalendar')"
            data-testid="sidebar-new-calendar"
            @click="createOpen = true"
          >
            <Plus class="size-4" aria-hidden="true" />
          </button>
        </div>
        <CalendarLayerList @navigate="$emit('navigate')" />
        <CreateCalendarDialog v-model:open="createOpen" />
      </section>

      <CategoryFilter />

      <section aria-labelledby="sidebar-groups">
        <h2
          id="sidebar-groups"
          class="px-3 pb-2 text-xs font-semibold tracking-wider text-on-surface-muted uppercase"
        >
          {{ t('sidebar.groups') }}
        </h2>
        <ul v-if="groupsState.loading.value" class="flex flex-col gap-2 px-3" aria-hidden="true">
          <li v-for="i in 2" :key="i" class="h-5 animate-pulse rounded bg-surface-hover" />
        </ul>
        <p v-else-if="groupsState.failed.value" class="px-3 text-sm text-on-surface-muted">
          {{ t('sidebar.groupsError') }}
          <button
            type="button"
            class="font-medium text-primary underline-offset-2 hover:underline aria-busy:opacity-60"
            :aria-busy="groups.isFetching.value"
            @click="groups.refetch()"
          >
            {{ t('common.retry') }}
          </button>
        </p>
        <p v-else-if="groups.data.value?.length === 0" class="px-3 text-sm text-on-surface-muted">
          {{ t('sidebar.noGroups') }}
        </p>
        <ul v-else class="flex flex-col gap-0.5" data-testid="sidebar-groups">
          <li v-for="group in groups.data.value" :key="group.id">
            <RouterLink
              :to="{ name: 'group-members', params: { groupId: group.id } }"
              :aria-current="isCurrentGroup(group.id) ? 'page' : undefined"
              class="flex h-9 items-center gap-3 rounded-lg px-3 text-sm transition-colors focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-focus"
              :class="
                isCurrentGroup(group.id)
                  ? 'bg-surface-hover font-medium text-on-surface'
                  : 'text-on-surface hover:bg-surface-hover'
              "
              active-class=""
              exact-active-class=""
              @click="$emit('navigate')"
            >
              <span
                class="flex size-5 shrink-0 items-center justify-center rounded-md bg-primary-soft text-[0.6875rem] font-semibold text-on-primary-soft"
                aria-hidden="true"
                >{{ group.name.trim().charAt(0).toUpperCase() }}</span
              >
              <span class="truncate">{{ group.name }}</span>
            </RouterLink>
          </li>
        </ul>
      </section>
    </div>
  </div>
</template>
