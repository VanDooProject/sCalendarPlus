<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ExternalLink } from '@lucide/vue'
import { UiField, UiNativeSelect } from '@scalenderplus/ui'
import CopyBlock from '@/components/CopyBlock.vue'

/** Steps and code to put a booking page or a calendar into the owner's website, per website builder. */
defineProps<{
  code: string
  wix: { serverUrl: string; tagName: string }
  iframe: string
  /** For websites that can only link; leave it out where the link is shown already. */
  link?: string
  /** Prefix of the test ids. */
  testId: string
}>()

const { t } = useI18n()

const builders = {
  squarespace: {
    steps: 3,
    help: 'https://support.squarespace.com/hc/en-us/articles/206543167-Code-blocks',
  },
  wix: {
    steps: 3,
    help: 'https://support.wix.com/en/article/wix-editor-adding-a-custom-element-to-your-site',
  },
  other: { steps: 1, help: undefined },
} as const
type Builder = keyof typeof builders

const builder = ref<Builder>('squarespace')
const options = computed(() =>
  (Object.keys(builders) as Builder[]).map((value) => ({
    value,
    label: t(`websiteCode.builders.${value}`),
  })),
)
</script>

<template>
  <div class="flex flex-col gap-5">
    <UiField :label="t('websiteCode.builder')" class="sm:max-w-xs">
      <UiNativeSelect
        :model-value="builder"
        :options="options"
        :data-testid="`${testId}-builder`"
        @update:model-value="builder = $event as Builder"
      />
    </UiField>
    <p v-if="builder !== 'other'" class="text-sm">{{ t(`websiteCode.${builder}.plan`) }}</p>
    <ol
      class="flex list-outside list-decimal flex-col gap-2 pl-5 text-sm"
      :data-testid="`${testId}-steps`"
    >
      <li v-for="step in builders[builder].steps" :key="step">
        {{ t(`websiteCode.${builder}.steps.${step}`) }}
      </li>
    </ol>
    <template v-if="builder === 'wix'">
      <CopyBlock
        :label="t('websiteCode.serverUrl')"
        :text="wix.serverUrl"
        :test-id="`${testId}-wix-url`"
        show-label
      />
      <CopyBlock
        :label="t('websiteCode.tagName')"
        :text="wix.tagName"
        :test-id="`${testId}-wix-tag`"
        show-label
      />
    </template>
    <CopyBlock
      v-else
      :label="t('websiteCode.script')"
      :text="code"
      :test-id="`${testId}-script`"
      show-label
    />
    <CopyBlock
      v-if="link && builder === 'squarespace'"
      :label="t('websiteCode.link')"
      :text="link"
      :test-id="`${testId}-link`"
      show-label
    />
    <CopyBlock
      v-if="builder !== 'squarespace'"
      :label="t('websiteCode.iframe')"
      :hint="t('websiteCode.iframeHint')"
      :text="iframe"
      :test-id="`${testId}-iframe`"
      show-label
    />
    <a
      v-if="builders[builder].help"
      :href="builders[builder].help"
      target="_blank"
      rel="noopener noreferrer"
      class="inline-flex items-center gap-1.5 self-start rounded text-sm font-medium text-primary underline-offset-2 hover:underline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-focus"
    >
      {{ t('websiteCode.help', { builder: t(`websiteCode.builders.${builder}`) }) }}
      <ExternalLink class="size-4" aria-hidden="true" />
    </a>
  </div>
</template>
