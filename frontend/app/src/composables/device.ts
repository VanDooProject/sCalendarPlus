import { useI18n } from 'vue-i18n'
import { describeUserAgent } from '@/lib/userAgent'

/** Names a browser for its user, e.g. "Chrome on Windows". */
export function useDeviceName() {
  const { t } = useI18n()
  return (userAgent: string | null | undefined): string => {
    const { browser, os } = describeUserAgent(userAgent)
    return browser && os
      ? t('settings.sessions.device', { browser, os })
      : (browser ?? os ?? t('settings.sessions.unknownDevice'))
  }
}
