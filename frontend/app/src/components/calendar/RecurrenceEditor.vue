<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { Repeat } from '@lucide/vue'
import { UiField, UiInput, UiSelect } from '@scalendarplus/ui'
import {
  alignTo,
  applyPreset,
  defaultUntil,
  isWorkday,
  monthlyModes,
  presetOf,
  recurrenceErrors,
  toRRule,
  weekdayCodes,
  weekdayOf,
  type Frequency,
  type MonthlyMode,
  type RecurrenceValues,
  type RepeatPreset,
  type WeekdayCode,
} from '@/lib/recurrence'
import { describeRule, formatDate, weekdayName } from '@/lib/recurrenceText'

/**
 * How an event repeats: presets that follow the start date, a builder for custom rules and when the
 * series ends. Rules it cannot build stay available as "Current rule". Every change replaces the
 * model (the form compares it with the values it started from).
 */
const props = defineProps<{
  startDate: string
  timeZone: string
  /** First day of the week (0 = Sunday). */
  firstDay: number
  showErrors: boolean
}>()
const model = defineModel<RecurrenceValues>({ required: true })

const { t, locale } = useI18n()

/** The values for the current start date. */
const rule = computed(() => alignTo(model.value, props.startDate))
const set = (changes: Partial<RecurrenceValues>) => {
  model.value = { ...rule.value, ...changes }
}

type Option = RepeatPreset | 'raw' | 'custom'
const describe = (r: RecurrenceValues) =>
  describeRule(t, toRRule(r, props.startDate), { locale: locale.value, timeZone: props.timeZone })
const presetLabel = (preset: RepeatPreset) =>
  describe({ ...applyPreset(rule.value, preset), end: 'never' })

const options = computed<{ value: Option; label: string }[]>(() => [
  { value: 'none', label: t('event.repeat.none') },
  ...(model.value.raw
    ? [
        {
          value: 'raw' as const,
          label: t('event.repeat.keep', { rule: describe({ ...rule.value, freq: 'raw' }) }),
        },
      ]
    : []),
  { value: 'daily', label: presetLabel('daily') },
  { value: 'weekly', label: presetLabel('weekly') },
  ...(isWorkday(rule.value.anchor)
    ? [{ value: 'weekdays' as const, label: presetLabel('weekdays') }]
    : []),
  { value: 'monthly', label: presetLabel('monthly') },
  {
    value: 'yearly',
    label: t('event.repeat.yearlyOn', {
      date: rule.value.anchor
        ? formatDate(rule.value.anchor, locale.value, { day: 'numeric', month: 'long' })
        : '',
    }),
  },
  { value: 'custom', label: t('event.repeat.custom') },
])

/** "Custom…" was picked, even when the rule equals a preset. */
const custom = ref(false)
const selected = computed<Option>({
  get: () => (custom.value && repeats.value ? 'custom' : presetOf(rule.value)),
  set: (value) => {
    custom.value = value === 'custom'
    if (value === 'raw') set({ freq: 'raw' })
    else if (value !== 'custom') model.value = applyPreset(rule.value, value)
    else if (!repeats.value) model.value = applyPreset(rule.value, 'weekly')
  },
})
const repeats = computed(() => rule.value.freq !== 'none' && rule.value.freq !== 'raw')

const units = computed(() =>
  (['daily', 'weekly', 'monthly', 'yearly'] as const).map((value) => ({
    value,
    label: t(`event.repeat.units.${value}`),
  })),
)
const unit = computed<Frequency>({
  get: () => rule.value.freq as Frequency,
  set: (freq) => set({ freq }),
})

/** Weekdays in the user's order; the start's one is always part of the rule. */
const weekdays = computed(() => {
  const first = (props.firstDay + 6) % 7
  return [...weekdayCodes.slice(first), ...weekdayCodes.slice(0, first)].map((code) => ({
    code,
    short: weekdayName(code, locale.value, 'short'),
    long: weekdayName(code, locale.value),
    checked: rule.value.weekdays.includes(code),
    fixed: code === weekdayOf(rule.value.anchor),
  }))
})
function toggle(code: WeekdayCode) {
  const chosen = rule.value.weekdays
  set({
    weekdays: weekdayCodes.filter((d) => (d === code ? !chosen.includes(d) : chosen.includes(d))),
    weekStart: weekdayCodes[(props.firstDay + 6) % 7],
  })
}

const months = computed(() => {
  const { anchor } = rule.value
  const day = Number(anchor.slice(8, 10))
  const names = {
    day,
    nth: t(`event.rule.nth.${['first', 'second', 'third', 'fourth'][Math.ceil(day / 7) - 1]}`),
    weekday: weekdayName(weekdayOf(anchor) ?? 'MO', locale.value),
  }
  return monthlyModes(anchor).map((value) => ({
    value,
    label: t(`event.repeat.monthlyModes.${value}`, names),
  }))
})
const monthly = computed<MonthlyMode>({
  get: () => rule.value.monthly,
  set: (value) => set({ monthly: value }),
})

const ends = computed(() =>
  (['never', 'until', 'count'] as const).map((value) => ({
    value,
    label: t(`event.repeat.ends.${value}`),
  })),
)
const end = computed<RecurrenceValues['end']>({
  get: () => rule.value.end,
  set: (value) =>
    set({
      end: value,
      ...(value === 'until' && !rule.value.until ? { until: defaultUntil(rule.value) } : {}),
    }),
})

const text = (key: 'interval' | 'until' | 'count') =>
  computed<string>({ get: () => rule.value[key], set: (value) => set({ [key]: value }) })
const interval = text('interval')
const until = text('until')
const count = text('count')

const errors = computed(() =>
  props.showErrors ? recurrenceErrors(rule.value, props.startDate) : {},
)
const errorText = (key: 'interval' | 'until' | 'count') =>
  errors.value[key] ? t(`event.repeat.errors.${key}`) : undefined
const valid = computed(
  () => Object.keys(recurrenceErrors(rule.value, props.startDate)).length === 0,
)
</script>

<template>
  <div class="flex flex-col gap-4" data-testid="event-recurrence">
    <UiField
      :label="t('event.repeat.label')"
      :hint="rule.freq === 'raw' ? t('event.repeat.rawHint') : undefined"
    >
      <UiSelect v-model="selected" :options="options" testid="event-repeat" />
    </UiField>

    <div
      v-if="selected === 'custom'"
      class="flex flex-col gap-4 rounded-lg border border-border p-4"
      data-testid="event-repeat-custom"
    >
      <div class="grid grid-cols-2 gap-4">
        <UiField :label="t('event.repeat.interval')" :errors="errorText('interval')">
          <UiInput
            v-model="interval"
            inputmode="numeric"
            maxlength="4"
            autocomplete="off"
            data-testid="event-repeat-interval"
          />
        </UiField>
        <UiField :label="t('event.repeat.unit')">
          <UiSelect v-model="unit" :options="units" testid="event-repeat-unit" />
        </UiField>
      </div>
      <fieldset v-if="rule.freq === 'weekly'" aria-describedby="event-repeat-weekdays-hint">
        <legend class="mb-1.5 text-sm font-medium">{{ t('event.repeat.weekdays') }}</legend>
        <div class="flex flex-wrap gap-1.5">
          <label
            v-for="d in weekdays"
            :key="d.code"
            class="flex h-9 min-w-11 cursor-pointer items-center justify-center rounded-lg border border-border-strong px-2 text-sm font-medium select-none has-[:checked]:border-primary has-[:checked]:bg-primary has-[:checked]:text-on-primary has-[:disabled]:cursor-default has-[:focus-visible]:outline-2 has-[:focus-visible]:outline-offset-2 has-[:focus-visible]:outline-focus"
          >
            <input
              type="checkbox"
              class="sr-only"
              :checked="d.checked"
              :disabled="d.fixed"
              :aria-label="d.long"
              :data-testid="`event-repeat-${d.code}`"
              @change="toggle(d.code)"
            />
            <span aria-hidden="true">{{ d.short }}</span>
          </label>
        </div>
        <p id="event-repeat-weekdays-hint" class="mt-1.5 text-sm text-on-surface-muted">
          {{ t('event.repeat.weekdaysHint') }}
        </p>
      </fieldset>
      <UiField v-else-if="rule.freq === 'monthly'" :label="t('event.repeat.monthly')">
        <UiSelect v-model="monthly" :options="months" testid="event-repeat-monthly" />
      </UiField>
    </div>

    <div v-if="repeats" class="grid grid-cols-1 gap-4 sm:grid-cols-2">
      <UiField :label="t('event.repeat.end')">
        <UiSelect v-model="end" :options="ends" testid="event-repeat-end" />
      </UiField>
      <UiField
        v-if="rule.end === 'until'"
        :label="t('event.repeat.until')"
        :errors="errorText('until')"
      >
        <UiInput v-model="until" type="date" data-testid="event-repeat-until" />
      </UiField>
      <UiField
        v-else-if="rule.end === 'count'"
        :label="t('event.repeat.count')"
        :errors="errorText('count')"
      >
        <UiInput
          v-model="count"
          inputmode="numeric"
          maxlength="4"
          autocomplete="off"
          data-testid="event-repeat-count"
        />
      </UiField>
    </div>

    <p
      v-if="selected === 'custom' && valid"
      class="flex items-center gap-1.5 text-sm text-on-surface-muted"
      data-testid="event-rule"
    >
      <Repeat class="size-3.5 shrink-0" aria-hidden="true" />{{ describe(rule) }}
    </p>
  </div>
</template>
