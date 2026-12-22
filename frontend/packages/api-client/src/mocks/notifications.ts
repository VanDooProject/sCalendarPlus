import type { createOpenApiHttp } from 'openapi-msw'
import type { components, paths } from '../schema'
import { mockProblem } from './auth'

type Settings = components['schemas']['NotificationSettingsResponse']

export interface MockNotificationsState extends Settings {
  /** The `ETag` of the settings is derived from it. */
  version: number
  /** While a link waits, the chat counts as linked after this many reads (nobody opens Telegram here). */
  linksAfterReads: number | null
}

function initialState(): MockNotificationsState {
  return {
    telegram: { available: true, linked: false, chatName: null, linkedAt: null },
    types: [
      { type: 'group_invite', telegram: 'on' },
      { type: 'import_approval', telegram: 'on' },
    ],
    version: 1,
    linksAfterReads: null,
  }
}

/** Mutable notification settings of the mocks; {@link resetMockNotifications} picks a starting point. */
export const mockNotifications: MockNotificationsState = initialState()

export function resetMockNotifications(overrides: Partial<MockNotificationsState> = {}): void {
  Object.assign(mockNotifications, initialState(), overrides)
}

const etag = () => `"notifications-${mockNotifications.version}"`
const body = (): Settings => ({
  telegram: mockNotifications.telegram,
  types: mockNotifications.types,
})

/** Stateful handlers for `/me/notifications` and `/me/telegram/*`. */
export function notificationHandlers(http: ReturnType<typeof createOpenApiHttp<paths>>) {
  return [
    http.get('/api/v1/me/notifications', ({ response }) => {
      if (mockNotifications.linksAfterReads !== null && mockNotifications.linksAfterReads-- <= 0) {
        mockNotifications.linksAfterReads = null
        mockNotifications.telegram = {
          available: true,
          linked: true,
          chatName: '@mia_tg',
          linkedAt: '2026-10-05T08:00:00Z',
        }
      }
      return response(200).json(body(), { headers: { ETag: etag() } })
    }),

    http.patch('/api/v1/me/notifications', async ({ request, response }) => {
      const ifMatch = request.headers.get('If-Match')
      if (ifMatch !== '*' && ifMatch !== etag()) {
        return response('default').json(
          mockProblem('precondition_failed', 412, '/api/v1/me/notifications'),
          { status: 412 },
        )
      }
      const { types } = await request.json()
      mockNotifications.types = mockNotifications.types.map(
        (current) => types?.find((t) => t.type === current.type) ?? current,
      )
      mockNotifications.version++
      return response(200).json(body(), { headers: { ETag: etag() } })
    }),

    http.post('/api/v1/me/telegram/link', ({ response }) => {
      mockNotifications.linksAfterReads = 1
      return response(200).json({
        url: 'https://t.me/scal_mock_bot?start=mock-code',
        groupUrl: 'https://t.me/scal_mock_bot?startgroup=mock-code',
        command: '/start mock-code',
        botUsername: 'scal_mock_bot',
        expiresAt: new Date(Date.now() + 15 * 60_000).toISOString(),
      })
    }),

    http.delete('/api/v1/me/telegram/link', ({ response }) => {
      mockNotifications.linksAfterReads = null
      mockNotifications.telegram = {
        ...mockNotifications.telegram,
        linked: false,
        chatName: null,
        linkedAt: null,
      }
      return response(204).empty()
    }),

    http.post('/api/v1/me/telegram/test', ({ response }) => response(202).empty()),
  ]
}
