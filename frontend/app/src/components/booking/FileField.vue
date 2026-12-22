<script setup lang="ts">
import { computed, inject, nextTick, ref } from 'vue'
import { LoaderCircle, Paperclip, X } from '@lucide/vue'
import type { BookingFieldEntry } from '@scalenderplus/api-client'
import { UiButton, UiField } from '@scalenderplus/ui'
import { useGuestI18n } from '@/composables/guestI18n'
import { defaultFileLimits, fileSize, fileUploads } from '@/lib/bookingFiles'
import type { UploadedFile } from '@/lib/bookingAnswers'
import { isApiError } from '@/lib/errorMessages'

/** Uploads files as soon as they are picked; the answer holds what the uploads returned. */
const props = defineProps<{
  field: BookingFieldEntry
  label: string
  errors: readonly string[]
  testid: string
}>()
const files = defineModel<UploadedFile[]>({ required: true })
const { t, locale } = useGuestI18n()

const uploads = inject(fileUploads, null)
const limits = computed(() => uploads?.limits() ?? defaultFileLimits)
const size = (bytes: number) => fileSize(bytes, locale.value)
const hint = computed(() =>
  [
    props.field.help,
    t('booking.files.hint', { count: limits.value.maxCount, size: size(limits.value.maxBytes) }),
  ]
    .filter(Boolean)
    .join(' '),
)
const full = computed(() => files.value.length >= limits.value.maxCount)

const input = ref<HTMLInputElement>()
/** What went wrong with the last pick. */
const problems = ref<string[]>([])

async function set(value: UploadedFile[]) {
  files.value = value
  await nextTick()
}

async function pick() {
  const picked = [...(input.value?.files ?? [])]
  // Picking the same file again counts as a change.
  if (input.value) input.value.value = ''
  problems.value = []
  for (const file of picked) {
    const name = file.name
    if (full.value) {
      problems.value.push(t('booking.files.tooMany', { count: limits.value.maxCount }))
      return
    }
    if (file.size > limits.value.maxBytes) {
      problems.value.push(t('booking.files.tooLarge', { name, size: size(limits.value.maxBytes) }))
      continue
    }
    // Saves the upload; the api decides by content, also where the browser knows no type.
    if (file.type && !limits.value.types.includes(file.type)) {
      problems.value.push(t('booking.files.wrongType', { name }))
      continue
    }
    const pending: UploadedFile = { token: '', name, size: file.size }
    await set([...files.value, pending])
    const index = files.value.length - 1
    try {
      const uploaded = (await uploads?.upload(props.field.key, file)) ?? { ...pending, token: '-' }
      await set(files.value.map((f, i) => (i === index ? uploaded : f)))
    } catch (error) {
      await set(files.value.filter((_, i) => i !== index))
      problems.value.push(
        isApiError(error, 'validation_failed')
          ? t('booking.files.wrongType', { name })
          : isApiError(error, 'rate_limited')
            ? t('booking.files.busy')
            : t('booking.files.failed', { name }),
      )
    }
  }
}

async function remove(index: number) {
  problems.value = []
  await set(files.value.filter((_, i) => i !== index))
  input.value?.focus()
}
const uploading = computed(() => files.value.some((f) => !f.token))
</script>

<template>
  <UiField
    v-slot="{ id, describedBy, invalid }"
    :label="label"
    :hint="hint"
    :errors="[...problems, ...errors]"
    :required="field.required"
  >
    <ul v-if="files.length" class="flex flex-col gap-1.5" :data-testid="`${testid}-files`">
      <li
        v-for="(file, index) in files"
        :key="index"
        class="flex min-h-11 items-center gap-2 rounded-lg border border-border bg-surface-raised pl-3 text-sm"
      >
        <component
          :is="file.token ? Paperclip : LoaderCircle"
          class="size-4 shrink-0 text-on-surface-muted"
          :class="{ 'animate-spin motion-reduce:animate-none': !file.token }"
          aria-hidden="true"
        />
        <span class="min-w-0 flex-1 truncate">{{ file.name }}</span>
        <span class="shrink-0 text-on-surface-muted">
          {{ file.token ? size(file.size) : t('booking.files.uploading') }}
        </span>
        <UiButton
          variant="ghost"
          size="icon"
          :disabled="uploading"
          :aria-label="t('booking.files.remove', { name: file.name })"
          :data-testid="`${testid}-remove-${index}`"
          @click="remove(index)"
        >
          <X class="size-4" aria-hidden="true" />
        </UiButton>
      </li>
    </ul>
    <div class="flex">
      <input
        :id="id"
        ref="input"
        type="file"
        class="peer sr-only"
        multiple
        :accept="limits.types.join(',')"
        :disabled="uploading || full"
        :aria-describedby="describedBy"
        :aria-invalid="invalid || undefined"
        :data-testid="testid"
        @change="pick"
      />
      <label
        :for="id"
        class="inline-flex min-h-11 cursor-pointer items-center gap-2 rounded-lg border border-border-strong bg-surface-raised px-4 text-sm font-medium text-on-surface peer-focus-visible:outline-2 peer-focus-visible:outline-offset-2 peer-focus-visible:outline-focus peer-disabled:cursor-not-allowed peer-disabled:opacity-60 hover:bg-surface-hover"
      >
        <Paperclip class="size-4" aria-hidden="true" />{{ t('booking.files.choose') }}
      </label>
    </div>
    <span class="sr-only" role="status">{{ uploading ? t('booking.files.uploading') : '' }}</span>
  </UiField>
</template>
