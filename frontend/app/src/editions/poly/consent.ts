import type { SignUpConsent } from '../types'

/**
 * Consent to special-category data (docs/product/editions.md §7.1). Draft wording: the DPIA owner has
 * to approve it before launch; then drop `draft` from the version.
 */
export const signUpConsent: SignUpConsent = {
  version: '2026-12-draft',
  text: {
    en: {
      label:
        'I expressly consent to {app} processing data that reveals my sex life, sexual orientation or relationships.',
      description:
        'What you enter in your calendars and constellations can reveal this. It is used only to run your calendar and to show it to the people you share it with. You can withdraw your consent at any time by deleting your account in the security settings.',
    },
    de: {
      label:
        'Ich willige ausdrücklich ein, dass {app} Daten verarbeitet, aus denen mein Sexualleben, meine sexuelle Orientierung oder meine Beziehungen hervorgehen.',
      description:
        'Das kann sich aus dem ergeben, was du in deine Kalender und Konstellationen einträgst. Die Daten dienen nur dazu, deinen Kalender zu betreiben und ihn den Personen zu zeigen, mit denen du ihn teilst. Du kannst die Einwilligung jederzeit widerrufen, indem du dein Konto in den Sicherheitseinstellungen löschst.',
    },
  },
}
