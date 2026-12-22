import { inject, provide, type InjectionKey, type Ref } from 'vue'
import { useI18n } from 'vue-i18n'
import type { Locale } from '@/i18n'

const key: InjectionKey<Readonly<Ref<Locale>>> = Symbol('guest locale')

/** Lets the form below speak another language than the app: the preview of the form builder. */
export const provideGuestLocale = (locale: Readonly<Ref<Locale>>) => provide(key, locale)

/** Texts of the guest's form: in the app's language, or the one a preview asks for. */
export function useGuestI18n() {
  const i18n = useI18n()
  const locale = inject(key, null) ?? i18n.locale
  const t = (path: string, params: Record<string, unknown> = {}) =>
    i18n.t(path, params, { locale: locale.value })
  return { t, locale }
}
