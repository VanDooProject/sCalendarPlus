import { computed, nextTick, ref, watch, type Ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '@/lib/apiError'
import type { PageError } from '@/lib/bookingPage'
import { calendarErrorMessage } from '@/lib/calendarLevels'
import { offerUpgrade } from './paywall'

/**
 * A form that edits a copy of stored settings: what is unsaved, checks before saving, messages at the
 * controls (ours and the api's) and discarding.
 */
export function useDraftForm<T extends object>(options: {
  initial: () => T
  validate: (draft: T) => Record<string, PageError>
  /** Sends the draft; thrown problems are shown in the form. */
  save: (draft: T) => Promise<void>
  /** Control of a member of the api's problem; null: no control shows it, so the form does. */
  control?: (member: string, draft: T) => string | null
  apiMessage?: (member: string, texts: string[]) => string
  /** Before the first wrong control is focused, e.g. to unfold it. */
  onErrors?: (paths: string[]) => void
}) {
  const { t } = useI18n()
  const copy = (value: T) => JSON.parse(JSON.stringify(value)) as T
  const draft = ref(copy(options.initial())) as Ref<T>
  const base = ref(JSON.stringify(options.initial()))
  const dirty = computed(() => JSON.stringify(draft.value) !== base.value)
  const form = ref<HTMLFormElement>()
  const pending = ref(false)
  const formError = ref<string | null>(null)
  const errors = ref<Record<string, PageError | string>>({})

  function reset(value = options.initial()) {
    draft.value = copy(value)
    base.value = JSON.stringify(value)
    errors.value = {}
    formError.value = null
  }
  // Follow the stored settings (after saving, or a reload) while nothing is unsaved.
  watch(options.initial, (value) => {
    if (!dirty.value || pending.value) reset(value)
  })

  const text = (error: PageError) => t(`bookingPages.errors.${error.key}`, error.params ?? {})
  const message = (path: string) => {
    const error = errors.value[path]
    return error ? (typeof error === 'string' ? error : text(error)) : null
  }
  watch(
    draft,
    () => {
      // Shown messages follow the edits; new ones wait for the next save.
      if (pending.value) return
      const found = options.validate(draft.value)
      errors.value = Object.fromEntries(
        Object.entries(errors.value).filter(([path, e]) => typeof e !== 'string' && found[path]),
      )
    },
    { deep: true },
  )

  async function showErrors(found: Record<string, PageError | string>) {
    errors.value = found
    formError.value = t('errors.checkFields')
    options.onErrors?.(Object.keys(found))
    await nextTick()
    const first =
      form.value?.querySelector<HTMLElement>('[aria-invalid="true"]') ??
      form.value?.querySelector<HTMLElement>('[data-testid="field-error"]')
    first?.focus()
    first?.scrollIntoView({ block: 'center' })
  }

  async function submit() {
    formError.value = null
    const found = options.validate(draft.value)
    if (Object.keys(found).length > 0) return showErrors(found)
    pending.value = true
    try {
      await options.save(draft.value)
    } catch (error) {
      const members = error instanceof ApiError ? Object.entries(error.fieldErrors) : []
      if (members.length === 0) {
        formError.value = calendarErrorMessage(t, error)
        offerUpgrade(error)
        return
      }
      const known: Record<string, string> = {}
      const rest: string[] = []
      for (const [member, texts] of members) {
        const path = options.control ? options.control(member, draft.value) : member
        const shown = options.apiMessage?.(member, texts) ?? texts.join(' ')
        if (path) known[path] = shown
        else rest.push(shown)
      }
      await showErrors(known)
      if (rest.length > 0) formError.value = rest.join(' ')
    } finally {
      pending.value = false
    }
  }

  return { draft, dirty, form, pending, formError, message, text, reset, submit }
}
