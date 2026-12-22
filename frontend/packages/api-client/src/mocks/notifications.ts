import type { createOpenApiHttp } from 'openapi-msw'
import type { components, paths } from '../schema'
import { mockProblem } from './auth'

type Settings = components['schemas']['NotificationSettingsResponse']

type Item = components['schemas']['NotificationResponse']

export interface MockNotificationsState extends Settings {
  /** The list behind the bell, newest first. */
  items: Item[]
  /** The `ETag` of the settings is derived from it. */
  version: number
  /** While a link waits, the chat counts as linked after this many reads (nobody opens Telegram here). */
  linksAfterReads: number | null
}

function initialState(): MockNotificationsState {
  return {
    telegram: { available: true, linked: false, chatName: null, linkedAt: null },
    push: { publicKey: 'BMock' },
    types: [
      { type: 'group_invite', telegram: 'on', email: null, push: true },
      { type: 'import_approval', telegram: 'on', email: true, push: true },
      { type: 'event_reminder', telegram: 'on', email: true, push: true },
      { type: 'event_invite', telegram: 'on', email: true, push: true },
      { type: 'event_change', telegram: 'on', email: true, push: true },
      { type: 'digest', telegram: 'on', email: true, push: null },
    ],
    digest: 'off',
    items: [
      {
        id: '01920000-0000-7000-8000-0000000000f2',
        type: 'event_reminder',
        title: 'Reminder: Training',
        text: 'Mon, 2 Nov 2026, 18:00 – 20:00\nPitch 2',
        link: '/calendar?view=day&date=2026-11-02',
        createdAt: '2026-11-02T16:00:00Z',
        read: false,
      },
      {
        id: '01920000-0000-7000-8000-0000000000f1',
        type: 'group_invite',
        title: 'Invitation to the group “Tennis”',
        text: 'Olga invites you to join as a member.',
        link: '/invite?token=mock-invite',
        createdAt: '2026-10-30T09:00:00Z',
        read: true,
      },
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
  push: mockNotifications.push,
  types: mockNotifications.types,
  digest: mockNotifications.digest,
})

/** Stateful handlers for `/me/notifications`, `/me/push-subscriptions` and `/me/telegram/*`. */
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
      const { types, digest } = await request.json()
      mockNotifications.digest = digest ?? mockNotifications.digest
      mockNotifications.types = mockNotifications.types.map((current) => {
        const change = types?.find((t) => t.type === current.type)
        return {
          ...current,
          telegram: change?.telegram ?? current.telegram,
          email: change?.email ?? current.email,
          push: change?.push ?? current.push,
        }
      })
      mockNotifications.version++
      return response(200).json(body(), { headers: { ETag: etag() } })
    }),

    http.get('/api/v1/notifications', ({ response }) =>
      response(200).json({
        items: mockNotifications.items,
        nextCursor: null,
        unread: mockNotifications.items.filter((i) => !i.read).length,
      }),
    ),

    http.post('/api/v1/notifications/read', async ({ request, response }) => {
      const { ids, upTo } = await request.json()
      mockNotifications.items = mockNotifications.items.map((i) => ({
        ...i,
        read: i.read || (ids?.includes(i.id) ?? false) || (upTo != null && i.id <= upTo),
      }))
      return response(204).empty()
    }),

    http.put('/api/v1/me/push-subscriptions', ({ response }) =>
      response(200).json({ id: '01920000-0000-7000-8000-0000000000e1' }),
    ),

    http.delete('/api/v1/me/push-subscriptions/{id}', ({ response }) => response(204).empty()),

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
