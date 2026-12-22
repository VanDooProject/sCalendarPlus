<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useQueryClient } from '@tanstack/vue-query'
import {
  UiButton,
  UiCheckbox,
  UiDialog,
  UiField,
  UiInput,
  UiNativeSelect,
  useToast,
} from '@scalenderplus/ui'
import { api } from '@/api'
import FormAlert from '@/components/FormAlert.vue'
import BrandPreview from '@/components/branding/BrandPreview.vue'
import { loadBrand, refreshBrands, uploadLogo, type Brand } from '@/composables/brands'
import { useForm, useValidators } from '@/composables/form'
import { call } from '@/lib/apiError'
import { isHexColor } from '@/lib/brandColor'
import { errorMessage, isApiError } from '@/lib/errorMessages'

/** Creates a brand, or changes `brand`. */
const props = defineProps<{ brand: Brand | null; organizationId: string | null }>()
const open = defineModel<boolean>('open', { default: false })

const { t } = useI18n()
const toast = useToast()
const queryClient = useQueryClient()
const rules = useValidators()

const maxLogoBytes = 256 * 1024
const empty = {
  name: '',
  color: '',
  theme: 'system',
  transparentBackground: false,
  imprintUrl: '',
  replyTo: '',
  logo: '',
}
/** The stored brand and its version; also set once a new brand was created but its logo refused. */
const stored = ref<{ brand: Brand; etag: string } | null>(null)
const file = ref<File | null>(null)
const fileUrl = ref<string | null>(null)
const removed = ref(false)
const picker = ref<HTMLInputElement>()
const formRef = ref<HTMLFormElement>()
const form = useForm(empty, {
  formRef,
  validate: (v) => ({
    name: rules.required(v.name),
    color:
      v.color.trim() === '' || isHexColor(v.color.trim())
        ? undefined
        : t('branding.form.colorError'),
    imprintUrl:
      v.imprintUrl.trim() === '' || /^https?:\/\/\S+$/i.test(v.imprintUrl.trim())
        ? undefined
        : t('bookingPages.errors.url'),
    replyTo: v.replyTo.trim() === '' ? undefined : rules.email(v.replyTo),
  }),
  errorMessage: (error) =>
    isApiError(error, 'conflict') ? t('branding.limitReached') : errorMessage(t, error),
})

const themes = computed(() =>
  (['system', 'light', 'dark'] as const).map((value) => ({
    value,
    label: t(`branding.form.themes.${value}`),
  })),
)
const logoUrl = computed(
  () => fileUrl.value ?? (removed.value ? null : (stored.value?.brand.logoUrl ?? null)),
)

function setFile(value: File | null) {
  if (fileUrl.value) URL.revokeObjectURL(fileUrl.value)
  file.value = value
  fileUrl.value = value && URL.createObjectURL(value)
}
onBeforeUnmount(() => setFile(null))

watch(open, async (isOpen) => {
  if (!isOpen) return
  setFile(null)
  removed.value = false
  stored.value = null
  form.reset(empty)
  if (!props.brand) return
  try {
    stored.value = await loadBrand(props.brand.id)
    const { name, color, theme, transparentBackground, imprintUrl, replyTo } = stored.value.brand
    form.reset({
      ...empty,
      name,
      theme,
      transparentBackground,
      color: color ?? '',
      imprintUrl: imprintUrl ?? '',
      replyTo: replyTo ?? '',
    })
  } catch (error) {
    form.handleError(error)
  }
})

function pick(event: Event) {
  const input = event.target as HTMLInputElement
  const chosen = input.files?.[0]
  input.value = '' // the same file can be picked again
  if (!chosen) return
  if (!['image/png', 'image/webp'].includes(chosen.type) || chosen.size > maxLogoBytes) {
    logoError.value = t('branding.form.logoError')
    return
  }
  logoError.value = null
  removed.value = false
  setFile(chosen)
}
const logoError = ref<string | null>(null)
function removeLogo() {
  logoError.value = null
  removed.value = true
  setFile(null)
}

async function save() {
  const saved = await form.submit(async (v) => {
    const body = {
      name: v.name.trim(),
      color: v.color.trim() || null,
      theme: v.theme,
      transparentBackground: v.transparentBackground,
      imprintUrl: v.imprintUrl.trim() || null,
      replyTo: v.replyTo.trim() || null,
    }
    if (stored.value) {
      const { id } = stored.value.brand
      await call(
        api.PUT('/api/v1/brands/{id}', {
          params: { path: { id }, header: { 'If-Match': stored.value.etag } },
          body,
        }),
      )
      stored.value = await loadBrand(id)
    } else {
      const { data } = await call(
        api.POST('/api/v1/brands', { body: { ...body, organizationId: props.organizationId } }),
      )
      stored.value = { brand: data, etag: '*' }
    }
    const { id } = stored.value.brand
    if (file.value) await uploadLogo(id, file.value)
    else if (removed.value && stored.value.brand.logoUrl) {
      await call(api.DELETE('/api/v1/brands/{id}/logo', { params: { path: { id } } }))
    }
  })
  if (saved) {
    open.value = false
    toast.success(t('branding.saved'))
  }
  await refreshBrands(queryClient)
}
</script>

<template>
  <UiDialog
    v-model:open="open"
    :title="brand ? t('branding.edit') : t('branding.new')"
    :description="t('branding.form.description')"
    :close-label="t('common.close')"
    testid="brand-dialog"
  >
    <form
      id="brand-form"
      ref="formRef"
      novalidate
      class="flex flex-col gap-5"
      data-testid="brand-form"
      @submit.prevent="save"
    >
      <FormAlert :message="form.formError.value" />
      <UiField
        :label="t('branding.form.name')"
        :hint="t('branding.form.nameHint')"
        :errors="form.errors('name')"
        required
      >
        <UiInput
          v-model="form.values.name"
          maxlength="60"
          autocomplete="off"
          data-testid="brand-name"
        />
      </UiField>

      <div class="flex flex-col gap-1.5">
        <p id="brand-logo-label" class="text-sm font-medium">{{ t('branding.form.logo') }}</p>
        <input
          ref="picker"
          type="file"
          accept="image/png,image/webp"
          class="sr-only"
          tabindex="-1"
          aria-hidden="true"
          data-testid="brand-logo-file"
          @change="pick"
        />
        <div class="flex flex-wrap items-center gap-2">
          <UiButton
            variant="secondary"
            size="sm"
            aria-describedby="brand-logo-label brand-logo-hint"
            data-testid="brand-logo-pick"
            @click="picker?.click()"
          >
            {{ logoUrl ? t('branding.form.logoChange') : t('branding.form.logoPick') }}
          </UiButton>
          <UiButton
            v-if="logoUrl"
            variant="ghost"
            size="sm"
            data-testid="brand-logo-remove"
            @click="removeLogo"
          >
            {{ t('branding.form.logoRemove') }}
          </UiButton>
        </div>
        <p id="brand-logo-hint" class="text-sm text-on-surface-muted">
          {{ t('branding.form.logoHint') }}
        </p>
        <p
          v-if="logoError || form.errors('logo').length"
          class="text-sm text-on-danger-soft"
          role="alert"
          data-testid="brand-logo-error"
        >
          {{ logoError ?? form.errors('logo').join(' ') }}
        </p>
      </div>

      <UiField
        :label="t('branding.form.color')"
        :hint="t('branding.form.colorHint')"
        :errors="form.errors('color')"
      >
        <UiInput
          v-model="form.values.color"
          maxlength="7"
          placeholder="#1a73e8"
          autocomplete="off"
          autocapitalize="none"
          spellcheck="false"
          data-testid="brand-color"
        >
          <template #leading>
            <input
              type="color"
              class="size-6 cursor-pointer rounded border-0 bg-transparent p-0"
              :value="isHexColor(form.values.color) ? form.values.color : '#808080'"
              :aria-label="t('branding.form.colorPick')"
              @input="form.values.color = ($event.target as HTMLInputElement).value"
            />
          </template>
        </UiInput>
      </UiField>
      <UiField :label="t('branding.form.theme')" :errors="form.errors('theme')">
        <UiNativeSelect v-model="form.values.theme" :options="themes" data-testid="brand-theme" />
      </UiField>
      <BrandPreview
        :name="form.values.name"
        :logo-url="logoUrl"
        :color="form.values.color"
        :theme="form.values.theme"
      />
      <UiCheckbox
        v-model="form.values.transparentBackground"
        :label="t('branding.form.transparent')"
        :description="t('branding.form.transparentHint')"
        data-testid="brand-transparent"
      />
      <UiField
        :label="t('branding.form.imprint')"
        :hint="t('branding.form.imprintHint')"
        :errors="form.errors('imprintUrl')"
      >
        <UiInput
          v-model="form.values.imprintUrl"
          type="url"
          maxlength="500"
          placeholder="https://"
          autocomplete="off"
          data-testid="brand-imprint"
        />
      </UiField>
      <UiField
        :label="t('branding.form.replyTo')"
        :hint="t('branding.form.replyToHint')"
        :errors="form.errors('replyTo')"
      >
        <UiInput
          v-model="form.values.replyTo"
          type="email"
          maxlength="254"
          autocomplete="off"
          data-testid="brand-replyTo"
        />
      </UiField>
    </form>
    <template #footer>
      <UiButton variant="ghost" @click="open = false">{{ t('common.cancel') }}</UiButton>
      <UiButton
        type="submit"
        form="brand-form"
        :disabled="brand !== null && stored === null"
        :loading="form.pending.value"
        data-testid="brand-save"
      >
        {{ t('common.save') }}
      </UiButton>
    </template>
  </UiDialog>
</template>
