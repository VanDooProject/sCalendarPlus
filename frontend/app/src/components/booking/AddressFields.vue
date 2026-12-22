<script setup lang="ts">
import { computed, reactive } from 'vue'
import { UiButton, UiField, UiInput, UiNativeSelect } from '@scalenderplus/ui'
import { useGuestI18n } from '@/composables/guestI18n'
import { emptyAddress, type AddressValue } from '@/lib/bookingAnswers'
import { countryOptions } from '@/lib/countries'

/** Address of a guest; with `billing` also recipient, company and VAT id. */
const props = defineProps<{
  id: string
  legend: string
  hint?: string
  billing: boolean
  required: boolean
  /** Messages by part (`postalCode` …); `''` for the whole address. */
  errors: Record<string, string>
  /** Offers to copy another filled address of the form. */
  copyFrom?: AddressValue
  copyLabel?: string
}>()
const model = defineModel<AddressValue>({ required: true })
const { t, locale } = useGuestI18n()

/** Each part as its own model: a change emits a new address instead of changing the parent's. */
const parts = reactive(
  Object.fromEntries(
    (Object.keys(emptyAddress(null)) as (keyof AddressValue)[]).map((part) => [
      part,
      computed({
        get: () => model.value[part],
        set: (value: string) => (model.value = { ...model.value, [part]: value }),
      }),
    ]),
  ),
) as unknown as AddressValue

const countries = computed(() => countryOptions(locale.value))
const autofill = computed(() => (props.billing ? 'billing ' : ''))

function copy() {
  if (!props.copyFrom) return
  const { street, line2, postalCode, city, region, country } = props.copyFrom
  model.value = { ...model.value, street, line2, postalCode, city, region, country }
}
</script>

<template>
  <fieldset class="flex min-w-0 flex-col gap-4" :aria-describedby="hint ? `${id}-hint` : undefined">
    <legend class="mb-1 text-sm font-semibold">
      {{ legend }}
      <span v-if="!required" class="font-normal text-on-surface-muted">
        ({{ t('booking.optional') }})
      </span>
    </legend>
    <p v-if="hint" :id="`${id}-hint`" class="-mt-2 text-sm text-on-surface-muted">{{ hint }}</p>
    <p v-if="errors['']" class="text-sm text-on-danger-soft" data-testid="field-error">
      {{ errors[''] }}
    </p>
    <UiButton v-if="copyFrom" variant="secondary" size="sm" class="self-start" @click="copy">
      {{ copyLabel }}
    </UiButton>
    <div class="grid gap-4 sm:grid-cols-6">
      <template v-if="billing">
        <UiField class="sm:col-span-3" :label="t('booking.address.name')" :errors="errors.name">
          <UiInput
            v-model="parts.name"
            :autocomplete="`${autofill}name`"
            maxlength="200"
            :data-testid="`${id}-name`"
          />
        </UiField>
        <UiField
          class="sm:col-span-3"
          :label="`${t('booking.address.company')} (${t('booking.optional')})`"
          :errors="errors.company"
        >
          <UiInput
            v-model="parts.company"
            :autocomplete="`${autofill}organization`"
            maxlength="200"
            :data-testid="`${id}-company`"
          />
        </UiField>
      </template>
      <UiField
        class="sm:col-span-6"
        :label="t('booking.address.street')"
        :errors="errors.street"
        :required="required"
      >
        <UiInput
          v-model="parts.street"
          :autocomplete="`${autofill}address-line1`"
          maxlength="200"
          :data-testid="`${id}-street`"
        />
      </UiField>
      <UiField
        class="sm:col-span-6"
        :label="`${t('booking.address.line2')} (${t('booking.optional')})`"
        :errors="errors.line2"
      >
        <UiInput
          v-model="parts.line2"
          :autocomplete="`${autofill}address-line2`"
          maxlength="200"
          :data-testid="`${id}-line2`"
        />
      </UiField>
      <UiField
        class="sm:col-span-2"
        :label="t('booking.address.postalCode')"
        :errors="errors.postalCode"
      >
        <UiInput
          v-model="parts.postalCode"
          :autocomplete="`${autofill}postal-code`"
          maxlength="20"
          :data-testid="`${id}-postalCode`"
        />
      </UiField>
      <UiField
        class="sm:col-span-4"
        :label="t('booking.address.city')"
        :errors="errors.city"
        :required="required"
      >
        <UiInput
          v-model="parts.city"
          :autocomplete="`${autofill}address-level2`"
          maxlength="100"
          :data-testid="`${id}-city`"
        />
      </UiField>
      <UiField
        class="sm:col-span-3"
        :label="t('booking.address.country')"
        :errors="errors.country"
        :required="required"
      >
        <UiNativeSelect
          v-model="parts.country"
          :options="countries"
          :placeholder="t('booking.choose')"
          :autocomplete="`${autofill}country`"
          :data-testid="`${id}-country`"
        />
      </UiField>
      <UiField
        class="sm:col-span-3"
        :label="`${t('booking.address.region')} (${t('booking.optional')})`"
        :errors="errors.region"
      >
        <UiInput
          v-model="parts.region"
          :autocomplete="`${autofill}address-level1`"
          maxlength="100"
          :data-testid="`${id}-region`"
        />
      </UiField>
      <UiField
        v-if="billing"
        class="sm:col-span-6"
        :label="`${t('booking.address.vatId')} (${t('booking.optional')})`"
        :hint="t('booking.address.vatIdHint')"
        :errors="errors.vatId"
      >
        <UiInput
          v-model="parts.vatId"
          autocomplete="off"
          maxlength="30"
          :data-testid="`${id}-vatId`"
        />
      </UiField>
    </div>
  </fieldset>
</template>
