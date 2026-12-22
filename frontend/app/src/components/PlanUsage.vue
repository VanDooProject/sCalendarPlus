<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import UsageMeter from '@/components/UsageMeter.vue'
import type { Entitlements } from '@/composables/entitlements'

/** Meters of everything a plan limits: mine, or an organization's. */
const props = defineProps<{ entitlements: Entitlements; groupsLabel: string }>()
defineSlots<{ over?(props: { kind: 'owned_calendars' | 'owned_groups' }): unknown }>()

const { t, n } = useI18n()

const meters = computed(() => {
  const { usage, limits } = props.entitlements
  return [
    {
      key: 'owned_calendars',
      label: t('paywall.label.owned_calendars'),
      used: usage.ownedCalendars,
      max: limits.ownedCalendars,
    },
    {
      key: 'owned_groups',
      label: props.groupsLabel,
      used: usage.ownedGroups,
      max: limits.ownedGroups,
    },
    {
      key: 'events_with_overrides',
      label: t('paywall.label.events_with_overrides'),
      used: usage.eventsWithOverrides,
      max: limits.eventsWithOverrides,
    },
    {
      key: 'editors',
      label: t('paywall.label.editors'),
      used: usage.editors,
      max: limits.editors,
    },
  ] as const
})
const creators = computed(() => props.entitlements.usage.eventsWithOverridesByCreator)
const groups = computed(() => props.entitlements.usage.membersPerGroup)
</script>

<template>
  <div class="flex flex-col gap-6" data-testid="billing-usage">
    <UsageMeter
      v-for="meter in meters"
      :key="meter.key"
      :label="meter.label"
      :used="meter.used"
      :max="meter.max"
      :numbers-testid="`usage-${meter.key}`"
    >
      <ul
        v-if="meter.key === 'events_with_overrides' && creators.length > 0"
        :aria-label="t('settings.billing.byCreator')"
        class="flex flex-col gap-1 text-on-surface-muted"
        data-testid="usage-creators"
      >
        <li
          v-for="creator in creators"
          :key="creator.userId ?? 'none'"
          class="flex justify-between gap-3"
        >
          <span class="min-w-0 truncate">{{
            creator.displayName ?? t('settings.billing.formerMember')
          }}</span>
          <span class="tabular-nums">{{ n(creator.count) }}</span>
        </li>
      </ul>
      <p
        v-else-if="meter.key === 'editors' && entitlements.usage.readers > 0"
        class="text-on-surface-muted"
        data-testid="usage-readers"
      >
        {{ t('settings.billing.readers', entitlements.usage.readers) }}
      </p>
      <div
        v-else-if="
          (meter.key === 'owned_calendars' || meter.key === 'owned_groups') &&
          meter.max !== null &&
          meter.used > meter.max
        "
        class="flex flex-col items-start gap-2"
        :data-testid="`over-${meter.key}`"
      >
        <p class="text-on-surface-muted">{{ t('settings.billing.overLimit') }}</p>
        <slot name="over" :kind="meter.key" />
      </div>
    </UsageMeter>
    <UsageMeter
      v-for="group in groups"
      :key="group.groupId"
      :label="t('settings.billing.membersOf', { name: group.name })"
      :used="group.members"
      :max="entitlements.limits.membersPerGroup"
      numbers-testid="usage-members"
    />
  </div>
</template>
