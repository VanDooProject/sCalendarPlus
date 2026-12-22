import type { PublicBookingPageResponse } from '@scalendarplus/api-client'
import { supportedLocales, type Locale } from '@/i18n'

/**
 * Texts a host writes, by language. The api stores them as a main text in the page's language plus
 * translations; a missing translation shows the main text.
 */
export type Texts = Record<Locale, string>

export const isLocale = (value: string): value is Locale =>
  (supportedLocales as readonly string[]).includes(value)

export const makeTexts = (text: (locale: Locale) => string): Texts =>
  Object.fromEntries(supportedLocales.map((l) => [l, text(l)])) as Texts

export const emptyTexts = () => makeTexts(() => '')

/** What a guest with `locale` reads; empty only when no language has a text. */
export const textIn = (texts: Texts, locale: Locale, language: Locale) =>
  [texts[locale], texts[language], ...Object.values(texts)].map((s) => s.trim()).find(Boolean) ?? ''

/** The text in the page's language. */
export const mainText = (texts: Texts, language: Locale) => textIn(texts, language, language)

/** The page's language changed: a text only written in the old one moves along. */
export const moveText = (texts: Texts, from: Locale, to: Locale): Texts =>
  texts[to].trim() ? texts : { ...texts, [to]: texts[from], [from]: '' }

/** The other languages that have a text, as sent to the api. */
export function translationsOf<T>(
  language: Locale,
  entry: (locale: Locale) => T | null,
): Record<string, T> | null {
  const entries = supportedLocales
    .filter((l) => l !== language)
    .map((l) => [l, entry(l)] as const)
    .filter((e): e is readonly [Locale, T & NonNullable<T>] => e[1] !== null)
  return entries.length > 0 ? Object.fromEntries(entries) : null
}

/** The page with all texts in the guest's language. */
export function localizePage(
  page: PublicBookingPageResponse,
  locale: string,
): PublicBookingPageResponse {
  const own = page.translations[locale]
  return {
    ...page,
    title: own?.title ?? page.title,
    description: own?.description ?? page.description,
    location: own?.location ?? page.location,
    fields: page.fields.map((f) => ({
      ...f,
      label: f.translations?.[locale]?.label ?? f.label,
      help: f.translations?.[locale]?.help ?? f.help,
      patternMessage: f.translations?.[locale]?.patternMessage ?? f.patternMessage,
      options: f.options?.map((o) => ({ ...o, label: o.translations?.[locale] ?? o.label })),
    })),
  }
}

/** A language in its own name, as in the language menu. */
export const languageName = (locale: Locale) =>
  new Intl.DisplayNames([locale], { type: 'language' }).of(locale) ?? locale
