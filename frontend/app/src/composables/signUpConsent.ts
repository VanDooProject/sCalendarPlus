import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { edition } from '@edition'
import { useConfig } from '@/config'

/** The edition's explicit consent for new accounts in the current language; null when it asks for none. */
export function useSignUpConsent() {
  const { locale } = useI18n()
  const { brand } = useConfig()
  return computed(() => {
    const consent = edition.signUpConsent
    if (!consent) return null
    const { label, description } = consent.text[locale.value === 'de' ? 'de' : 'en']
    const named = (text: string) => text.replaceAll('{app}', brand.name)
    return { version: consent.version, label: named(label), description: named(description) }
  })
}
