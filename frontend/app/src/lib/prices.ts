/**
 * Prices as shown in the app, in euros without VAT (docs/product/plans.md "Tiers"). The checkout
 * charges the Stripe prices configured on the api: change both together.
 */
export const proPrice = { month: 12, year: 120 } as const

/** Team, per seat; at least {@link teamMinSeats} are charged. */
export const teamSeatPrice = { month: 8, year: 80 } as const
export const teamMinSeats = 3
/** People who only read and are free, per seat; further ones count as one seat per this many. */
export const readersPerSeat = 10

/** Own branding per month on top of Pro, and of Team (for the whole organization). */
export const brandingPrice = { pro: 10, team: 25 } as const

export type BillingInterval = keyof typeof proPrice

export function formatPrice(amount: number, locale: string): string {
  return new Intl.NumberFormat(locale, {
    style: 'currency',
    currency: 'EUR',
    maximumFractionDigits: 0,
  }).format(amount)
}
