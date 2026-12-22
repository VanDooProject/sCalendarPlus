<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { supportedLocales, type Locale } from '@/i18n'
import { languageName, mainText, type Texts } from '@/lib/bookingTexts'

/** Which language the texts below are written in, with what is still missing in a begun translation. */
const props = defineProps<{ language: Locale; texts: readonly Texts[]; testid: string }>()
const active = defineModel<Locale>({ required: true })
const { t } = useI18n()

const entries = computed(() =>
  supportedLocales.map((locale) => {
    const written = props.texts.filter((texts) => mainText(texts, props.language))
    const missing = written.filter((texts) => !texts[locale].trim()).length
    const note =
      locale === props.language
        ? t('bookingPages.languages.main')
        : missing > 0 && missing < written.length
          ? t('bookingPages.languages.missing', { count: missing })
          : null
    return { locale, name: languageName(locale), note }
  }),
)
</script>

<template>
  <div class="flex flex-col gap-2">
    <div
      role="group"
      :aria-label="t('bookingPages.languages.label')"
      class="flex w-fit max-w-full flex-wrap gap-1 rounded-lg bg-surface-muted p-1"
    >
      <button
        v-for="{ locale, name, note } in entries"
        :key="locale"
        type="button"
        :aria-pressed="active === locale"
        :data-testid="`${testid}-${locale}`"
        class="flex h-8 items-center gap-1.5 rounded-md px-3 text-sm font-medium text-on-surface-muted transition-colors hover:text-on-surface focus-visible:outline-2 focus-visible:outline-focus aria-pressed:bg-surface-raised aria-pressed:text-on-surface aria-pressed:shadow-xs"
        @click="active = locale"
      >
        <span :lang="locale">{{ name }}</span>
        <span v-if="note" class="text-xs font-normal text-on-surface-muted">{{ note }}</span>
      </button>
    </div>
    <p v-if="active !== language" class="text-sm text-on-surface-muted">
      {{ t('bookingPages.languages.hint', { language: languageName(language) }) }}
    </p>
  </div>
</template>
