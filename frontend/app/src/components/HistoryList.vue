<script setup lang="ts">
import { computed } from 'vue'
import { RouterLink } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { UiButton } from '@scalendarplus/ui'
import FormAlert from '@/components/FormAlert.vue'
import { useHistory, type HistoryResource } from '@/composables/history'
import { errorMessage } from '@/lib/errorMessages'
import { actionLabel, actorLabel, historyLines } from '@/lib/history'

/**
 * Who changed what (docs/product/plans.md "Event history"), newest first, as far back as the plan of
 * the owner goes. Only shown to people who manage the resource; the api checks it again.
 */
const props = defineProps<{ type: HistoryResource; id: string }>()

const { t, locale } = useI18n()
const { query, entries, names, plan } = useHistory(props.type, () => props.id)

const when = computed(
  () => new Intl.DateTimeFormat(locale.value, { dateStyle: 'medium', timeStyle: 'short' }),
)
const rows = computed(() =>
  entries.value.map((entry) => ({
    id: entry.id,
    at: entry.at,
    when: when.value.format(new Date(entry.at)),
    actor: actorLabel(t, entry.actor),
    action: actionLabel(t, entry.action),
    // In the history of an event or group every entry is about the same thing.
    title: props.type === 'calendar' && entry.resourceType === 'event' ? entry.title : null,
    lines: historyLines({ t, locale: locale.value, names: names.value }, entry),
  })),
)
</script>

<template>
  <div class="flex flex-col gap-4 text-sm" :data-testid="`history-${type}`">
    <p v-if="query.isPending.value" class="text-on-surface-muted" role="status">
      {{ t('common.loading') }}
    </p>
    <template v-else>
      <FormAlert :message="query.error.value ? errorMessage(t, query.error.value) : null" />
      <UiButton
        v-if="query.isError.value && !rows.length"
        variant="secondary"
        class="self-start"
        @click="query.refetch()"
      >
        {{ t('common.retry') }}
      </UiButton>
      <p v-if="query.isSuccess.value && !rows.length" class="text-on-surface-muted">
        {{ t('history.empty') }}
      </p>
      <ol v-if="rows.length" class="flex flex-col divide-y divide-border">
        <li
          v-for="row in rows"
          :key="row.id"
          class="flex flex-col gap-1 py-3 first:pt-0"
          data-testid="history-entry"
        >
          <p class="break-words">
            <span class="font-medium">{{ row.action }}</span>
            <template v-if="row.title">: {{ row.title }}</template>
          </p>
          <p class="text-xs text-on-surface-muted">
            {{ row.actor }} · <time :datetime="row.at">{{ row.when }}</time>
          </p>
          <dl v-if="row.lines.length" class="mt-1 flex flex-col gap-1">
            <div v-for="line in row.lines" :key="line.label" class="flex flex-wrap gap-x-2">
              <dt class="text-on-surface-muted">{{ line.label }}</dt>
              <dd v-if="'value' in line" class="min-w-0 break-words">{{ line.value }}</dd>
              <dd v-else class="min-w-0 break-words">
                <span class="sr-only">{{ t('history.before') }}</span>
                {{ line.before }}
                <span aria-hidden="true">→</span>
                <span class="sr-only">{{ t('history.after') }}</span>
                {{ line.after }}
              </dd>
            </div>
          </dl>
        </li>
      </ol>
      <UiButton
        v-if="query.hasNextPage.value"
        variant="secondary"
        class="self-start"
        :loading="query.isFetchingNextPage.value"
        data-testid="history-more"
        @click="query.fetchNextPage()"
      >
        {{ t('history.more') }}
      </UiButton>
      <p
        v-else-if="plan?.historyDays"
        class="text-xs text-on-surface-muted"
        data-testid="history-limit"
      >
        {{ t('history.limit', { days: plan.historyDays }) }}
        <RouterLink
          v-if="plan.canUpgrade && plan.plan === 'free'"
          to="/settings/billing"
          class="font-medium text-primary underline-offset-2 hover:underline"
          data-testid="history-upgrade"
        >
          {{ t('history.upgrade') }}
        </RouterLink>
      </p>
    </template>
  </div>
</template>
