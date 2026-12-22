import type { createOpenApiHttp } from 'openapi-msw'
import type { components, paths } from '../schema'

type BillingResponse = components['schemas']['BillingResponse']

/** The mock user has never subscribed and could. Tests override it per case with `server.use`. */
export const mockBilling: BillingResponse = {
  subscription: null,
  checkoutAvailable: true,
  portalAvailable: false,
  grant: null,
  branding: {
    active: false,
    forSale: true,
    checkoutAvailable: false,
    status: null,
    currentPeriodEnd: null,
    cancelAt: null,
    granted: false,
    grantEndsAt: null,
  },
}

/**
 * The hosted pages are the app itself: the checkout "succeeds" at once, the portal returns. The
 * subscription does not change, like before the provider's report has arrived.
 */
export function billingHandlers(http: ReturnType<typeof createOpenApiHttp<paths>>) {
  const page = (query: string) => ({ url: `${location.origin}/settings/billing${query}` })
  return [
    http.get('/api/v1/billing/subscription', ({ response }) => response(200).json(mockBilling)),
    http.post('/api/v1/billing/checkout-session', ({ response }) =>
      response(200).json(page('?checkout=success')),
    ),
    http.post('/api/v1/billing/branding/checkout-session', ({ response }) =>
      response(200).json(page('?checkout=branding')),
    ),
    http.post('/api/v1/billing/portal-session', ({ response }) => response(200).json(page(''))),
  ]
}
