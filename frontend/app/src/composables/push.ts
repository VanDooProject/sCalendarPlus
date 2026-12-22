import { useMutation, useQuery, useQueryClient } from '@tanstack/vue-query'
import { api } from '@/api'
import { ApiError, call } from '@/lib/apiError'

/**
 * Notifications of this browser (Web Push): the subscription lives in the browser, the server keeps
 * a copy per account (`/me/push-subscriptions`). The service worker shows them (public/push-sw.js).
 */
export interface PushState {
  /** `unsupported`: no Push API or no service worker, e.g. on an iPhone before the app is installed. */
  status: 'unsupported' | 'blocked' | 'off' | 'on'
  /** The server's copy, when `on`. */
  id?: string
}

const pushStateKey = ['push'] as const

async function currentRegistration(): Promise<ServiceWorkerRegistration | undefined> {
  if (!('serviceWorker' in navigator && 'PushManager' in window && 'Notification' in window)) {
    return undefined
  }
  return navigator.serviceWorker.getRegistration()
}

async function currentSubscription(): Promise<PushSubscription | null> {
  return (await (await currentRegistration())?.pushManager.getSubscription()) ?? null
}

async function save(subscription: PushSubscription): Promise<string> {
  const { endpoint, keys } = subscription.toJSON()
  const { data } = await call(
    api.PUT('/api/v1/me/push-subscriptions', {
      body: { endpoint: endpoint ?? '', p256dh: keys?.p256dh ?? '', auth: keys?.auth ?? '' },
    }),
  )
  return data.id
}

const base64Url = (bytes: ArrayBuffer) =>
  btoa(String.fromCharCode(...new Uint8Array(bytes)))
    .replace(/\+/g, '-')
    .replace(/\//g, '_')
    .replace(/=+$/, '')

async function readState(): Promise<PushState> {
  const registration = await currentRegistration()
  if (!registration) return { status: 'unsupported' }
  if (Notification.permission === 'denied') return { status: 'blocked' }
  const subscription = await registration.pushManager.getSubscription()
  return subscription ? { status: 'on', id: await save(subscription) } : { status: 'off' }
}

async function enable(publicKey: string): Promise<PushState> {
  const registration = await currentRegistration()
  if (!registration) return { status: 'unsupported' }
  const permission = await Notification.requestPermission()
  if (permission !== 'granted') return { status: permission === 'denied' ? 'blocked' : 'off' }

  let subscription = await registration.pushManager.getSubscription()
  const key = subscription?.options.applicationServerKey
  if (subscription && (!key || base64Url(key) !== publicKey)) {
    // Made with the server's previous key: useless, and in the way of a new one.
    await subscription.unsubscribe()
    subscription = null
  }
  subscription ??= await registration.pushManager.subscribe({
    userVisibleOnly: true,
    applicationServerKey: publicKey,
  })
  try {
    return { status: 'on', id: await save(subscription) }
  } catch (error) {
    await subscription.unsubscribe()
    throw error
  }
}

async function disable(id: string | undefined): Promise<PushState> {
  await (await currentSubscription())?.unsubscribe()
  if (id) {
    try {
      await call(api.DELETE('/api/v1/me/push-subscriptions/{id}', { params: { path: { id } } }))
    } catch (error) {
      // Gone already, e.g. dropped after a failed message.
      if (!(error instanceof ApiError && error.status === 404)) throw error
    }
  }
  return { status: 'off' }
}

/** This browser's state, and turning it on and off (`mutate(publicKey)` / `mutate(null)`). */
export function usePush() {
  const queryClient = useQueryClient()
  const state = useQuery({ queryKey: pushStateKey, queryFn: readState })
  const change = useMutation({
    mutationFn: (publicKey: string | null) =>
      publicKey === null ? disable(state.data.value?.id) : enable(publicKey),
    onSuccess: (next) => queryClient.setQueryData(pushStateKey, next),
  })
  return { state, change }
}

/**
 * On start: a browser that has notifications on belongs to whoever is signed in now, e.g. after
 * somebody else's session expired. Also repairs a copy the server has lost. Best effort.
 */
export async function claimPushSubscription(): Promise<void> {
  try {
    const subscription = await currentSubscription()
    if (subscription) await save(subscription)
  } catch {
    // Next start.
  }
}

/** On sign-out: nothing may appear here any more. The server drops its copy with the next message. */
export async function dropPushSubscription(): Promise<void> {
  try {
    await (await currentSubscription())?.unsubscribe()
  } catch {
    // The browser keeps it; the next account claims it.
  }
}
