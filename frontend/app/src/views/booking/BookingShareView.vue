<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ExternalLink } from '@lucide/vue'
import { UiAlert, UiField, UiNativeSelect } from '@scalenderplus/ui'
import CopyBlock from '@/components/booking/CopyBlock.vue'
import SettingsCard from '@/components/SettingsCard.vue'
import { useCurrentBookingPage } from '@/composables/currentBookingPage'
import { embedSnippet, iframeSnippet, wixElement } from '@/lib/bookingPage'

/** The public link and how to put the page into the owner's website. */
const { t } = useI18n()
const { page } = useCurrentBookingPage()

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
    label: t(`bookingPages.share.builders.${value}`),
  })),
)
const wix = computed(() => wixElement(page.value))
</script>

<template>
  <div class="flex flex-col gap-6">
    <UiAlert v-if="!page.active" variant="warning">{{ t('bookingPages.share.inactive') }}</UiAlert>
    <SettingsCard
      :title="t('bookingPages.share.link')"
      :description="t('bookingPages.share.linkHint')"
    >
      <CopyBlock
        :label="t('bookingPages.share.link')"
        :text="page.url"
        test-id="booking-share-link"
      />
    </SettingsCard>

    <SettingsCard
      :title="t('bookingPages.share.website')"
      :description="t('bookingPages.share.websiteHint')"
    >
      <div class="flex flex-col gap-5">
        <UiField :label="t('bookingPages.share.builder')" class="sm:max-w-xs">
          <UiNativeSelect
            :model-value="builder"
            :options="options"
            data-testid="booking-share-builder"
            @update:model-value="builder = $event as Builder"
          />
        </UiField>
        <p v-if="builder !== 'other'" class="text-sm">
          {{ t(`bookingPages.share.${builder}.plan`) }}
        </p>
        <ol
          class="flex list-outside list-decimal flex-col gap-2 pl-5 text-sm"
          data-testid="booking-share-steps"
        >
          <li v-for="step in builders[builder].steps" :key="step">
            {{ t(`bookingPages.share.${builder}.steps.${step}`) }}
          </li>
        </ol>
        <template v-if="builder === 'wix'">
          <CopyBlock
            show-label
            :label="t('bookingPages.share.serverUrl')"
            :text="wix.serverUrl"
            test-id="booking-share-wix-url"
          />
          <CopyBlock
            show-label
            :label="t('bookingPages.share.tagName')"
            :text="wix.tagName"
            test-id="booking-share-wix-tag"
          />
        </template>
        <CopyBlock
          v-else
          show-label
          :label="t('bookingPages.share.script')"
          :text="embedSnippet(page)"
          test-id="booking-share-script"
        />
        <a
          v-if="builders[builder].help"
          :href="builders[builder].help"
          target="_blank"
          rel="noopener noreferrer"
          class="inline-flex items-center gap-1.5 self-start rounded text-sm font-medium text-primary underline-offset-2 hover:underline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-focus"
        >
          {{
            t('bookingPages.share.help', { builder: t(`bookingPages.share.builders.${builder}`) })
          }}
          <ExternalLink class="size-4" aria-hidden="true" />
        </a>
      </div>
    </SettingsCard>

    <SettingsCard
      v-if="builder !== 'squarespace'"
      :title="t('bookingPages.share.iframe')"
      :description="t('bookingPages.share.iframeHint')"
    >
      <CopyBlock
        :label="t('bookingPages.share.iframe')"
        :text="iframeSnippet(page)"
        test-id="booking-share-iframe"
      />
    </SettingsCard>
  </div>
</template>
