import type en from '@/locales/en.json'

/**
 * Build-time editions (`VITE_EDITION`, see vite.config.ts). Each folder next to this file exports an
 * `edition` and is selected with the `@edition` alias, so only the chosen edition is bundled: never
 * import an edition folder directly from app code (the CI leak check fails the standard build if any
 * string of the poly folder ends up in it, see scripts/check-edition-leak.mjs).
 */
export type EditionId = 'standard' | 'poly'

type DeepPartial<T> = { [K in keyof T]?: T[K] extends string ? string : DeepPartial<T[K]> }

/** Messages that replace base locale messages (same keys and placeholders, only the changed ones). */
export type LocaleOverlay = DeepPartial<typeof en>

export interface SignUpConsent {
  /**
   * Identifies the wording and is stored with the account: change it with every change of the text,
   * together with `SignUp__ConsentVersion` of the api (which rejects any other version).
   */
  version: string
  /** `{app}` stands for the product name. */
  text: Record<'en' | 'de', { label: string; description: string }>
}

export interface EditionDefinition {
  id: EditionId
  /** A string unique to this edition that stays in its bundle (the leak check looks for it). */
  marker: string
  /**
   * Defaults of the runtime branding (`brand` in /config.json overrides them per deployment), from
   * the edition's `brand.json`: the build also writes the name into index.html's `<title>`. An
   * edition may ship a `favicon.svg` next to it (else `src/assets/favicon.svg`; vite.config.ts).
   */
  brand: {
    name: string
    /** OKLCH hue (0–360) of the brand palette. */
    hue: number
  }
  messages: { en: LocaleOverlay; de: LocaleOverlay }
  /** Explicit consent (GDPR Art. 9) asked for at sign-up with its own checkbox; absent: none needed. */
  signUpConsent?: SignUpConsent
  /** Switches for features only some editions offer. */
  features: {
    /** Button and shortcut that switch to a neutral screen and sign out (composables/quickHide.ts). */
    quickHide?: boolean
    /** Card at the top of the settings: sign out other devices, replace feed addresses (AccessCheckCard.vue). */
    accessCheck?: boolean
  }
}
