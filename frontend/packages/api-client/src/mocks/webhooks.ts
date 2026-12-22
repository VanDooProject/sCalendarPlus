import type { createOpenApiHttp } from 'openapi-msw'
import type { components, paths } from '../schema'
import { mockProblem } from './auth'

type Webhook = components['schemas']['WebhookResponse']
type Delivery = components['schemas']['WebhookDeliveryResponse']

export const mockWebhookId = '0192f2c4-0000-7000-8000-000000000801'

const webhook = (): Webhook => ({
  id: mockWebhookId,
  name: 'Club website',
  url: 'https://club.example.org/hooks/calendar',
  calendarIds: ['0192f2c4-0000-7000-8000-000000000301'],
  events: ['event.created', 'event.updated', 'event.deleted'],
  enabled: true,
  disabledByFailures: false,
  overLimit: false,
  failureCount: 1,
  nextAttemptAt: '2026-11-02T10:02:00Z',
  createdAt: '2026-10-01T08:00:00Z',
})

const deliveries = (): Delivery[] => [
  {
    id: '0192f2c4-0000-7000-8000-000000000812',
    type: 'event.updated',
    calendarId: '0192f2c4-0000-7000-8000-000000000301',
    eventId: '0192f2c4-0000-7000-8000-000000000401',
    status: 'pending',
    attempts: 1,
    responseCode: 503,
    error: 'http_error',
    occurredAt: '2026-11-02T10:01:00Z',
    lastAttemptAt: '2026-11-02T10:01:01Z',
  },
  {
    id: '0192f2c4-0000-7000-8000-000000000811',
    type: 'event.created',
    calendarId: '0192f2c4-0000-7000-8000-000000000301',
    eventId: '0192f2c4-0000-7000-8000-000000000401',
    status: 'succeeded',
    attempts: 1,
    responseCode: 200,
    error: null,
    occurredAt: '2026-11-02T10:00:00Z',
    lastAttemptAt: '2026-11-02T10:00:01Z',
  },
]

/** The mock user's webhooks (reset per test with {@link resetMockWebhooks}). */
export const mockWebhooks = {
  items: [webhook()],
  deliveries: deliveries(),
  max: null as number | null,
}

export function resetMockWebhooks(): void {
  Object.assign(mockWebhooks, { items: [webhook()], deliveries: deliveries(), max: null })
}

/** Stateful handlers for `/webhooks`; a test ping succeeds at once. */
export function webhookHandlers(http: ReturnType<typeof createOpenApiHttp<paths>>) {
  const instance = '/api/v1/webhooks'
  const find = (id: unknown) => mockWebhooks.items.find((w) => w.id === id)
  const missing = () => mockProblem('not_found', 404, instance)
  return [
    http.get('/api/v1/webhooks', ({ response }) =>
      response(200).json({ items: mockWebhooks.items, max: mockWebhooks.max }),
    ),
    http.post('/api/v1/webhooks', async ({ request, response }) => {
      const body = await request.json()
      if (mockWebhooks.max !== null && mockWebhooks.items.length >= mockWebhooks.max) {
        return response('default').json(mockProblem('plan_limit_reached', 402, instance), {
          status: 402,
        })
      }
      const created: Webhook = {
        ...webhook(),
        id: crypto.randomUUID(),
        name: body.name || new URL(body.url).host,
        url: body.url,
        calendarIds: body.calendarIds,
        events: body.events,
        failureCount: 0,
        nextAttemptAt: null,
        createdAt: new Date().toISOString(),
      }
      mockWebhooks.items = [...mockWebhooks.items, created]
      return response(201).json({ webhook: created, secret: `whsec_${'0123abcd'.repeat(8)}` })
    }),
    http.patch('/api/v1/webhooks/{id}', async ({ params, request, response }) => {
      const current = find(params.id)
      if (!current) return response('default').json(missing(), { status: 404 })
      const body = (await request.json()) as components['schemas']['UpdateWebhookRequest']
      const updated: Webhook = {
        ...current,
        name: body.name ?? current.name,
        url: body.url ?? current.url,
        calendarIds: body.calendarIds ?? current.calendarIds,
        events: body.events ?? current.events,
        enabled: body.enabled ?? current.enabled,
        ...(body.enabled
          ? { disabledByFailures: false, failureCount: 0, nextAttemptAt: null }
          : {}),
      }
      mockWebhooks.items = mockWebhooks.items.map((w) => (w.id === updated.id ? updated : w))
      return response(200).json(updated)
    }),
    http.delete('/api/v1/webhooks/{id}', ({ params, response }) => {
      if (!find(params.id)) return response('default').json(missing(), { status: 404 })
      mockWebhooks.items = mockWebhooks.items.filter((w) => w.id !== params.id)
      return response(204).empty()
    }),
    http.get('/api/v1/webhooks/{id}/deliveries', ({ params, response }) =>
      find(params.id)
        ? response(200).json({ items: params.id === mockWebhookId ? mockWebhooks.deliveries : [] })
        : response('default').json(missing(), { status: 404 }),
    ),
    http.post('/api/v1/webhooks/{id}/test', ({ params, response }) => {
      if (!find(params.id)) return response('default').json(missing(), { status: 404 })
      const now = new Date().toISOString()
      const ping: Delivery = {
        id: crypto.randomUUID(),
        type: 'ping',
        calendarId: null,
        eventId: null,
        status: 'succeeded',
        attempts: 1,
        responseCode: 200,
        error: null,
        occurredAt: now,
        lastAttemptAt: now,
      }
      mockWebhooks.deliveries = [ping, ...mockWebhooks.deliveries]
      return response(202).json({ ...ping, status: 'pending', attempts: 0, responseCode: null })
    }),
  ]
}
