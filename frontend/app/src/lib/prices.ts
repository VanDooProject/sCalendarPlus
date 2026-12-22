/**
 * Prices as shown in the app, in euros without VAT (docs/product/plans.md "Tiers"). The checkout
 * charges the Stripe prices configured on the api: change both together.
 */
export const proPrice = { month: 12, year: 120 } as const

export type BillingInterval = keyof typeof proPrice

export function formatPrice(amount: number, locale: string): string {
  return new Intl.NumberFormat(locale, {
    style: 'currency',
    currency: 'EUR',
    maximumFractionDigits: 0,
  }).format(amount)
}
