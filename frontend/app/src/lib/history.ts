import type { components } from '@scalenderplus/api-client'
import { calendarLevels, type CalendarLevel } from './calendarLevels'
import { levelLabel, principalLabel } from './eventPermissions'
import { describeRule } from './recurrenceText'

/**
 * The entries of `GET /audit` as sentences and values people can read. Actions and fields the app
 * does not know (yet) are shown as a plain "changed" or left out.
 */
export type HistoryEntry = components['schemas']['HistoryEntryResponse']
export type HistoryChange = components['schemas']['HistoryChangeResponse']

type Translate = (key: string, named?: Record<string, unknown>) => string

export interface HistoryContext {
  t: Translate
  locale: string
  /** Names by user or group id. */
  names: Record<string, string>
}

/** One line below an entry: a change (`before` → `after`) or, with `value`, what it is about. */
export type HistoryLine =
  { label: string; value: string } | { label: string; before: string; after: string }

/** `action` of the api by message key (`history.actions.*`). */
const actions: Record<string, string> = {
  'calendar.created': 'calendarCreated',
  'calendar.updated': 'calendarUpdated',
  'calendar.deleted': 'calendarDeleted',
  'calendar.frozen': 'frozen',
  'calendar.unfrozen': 'unfrozen',
  'calendar.grant.created': 'grantCreated',
  'calendar.grant.updated': 'grantUpdated',
  'calendar.grant.removed': 'grantRemoved',
  'calendar.grant.removed_with_group': 'grantRemovedWithGroup',
  'calendar.transferred': 'calendarTransferred',
  'calendar.grant.removed_with_user': 'grantRemovedWithUser',
  'calendar.ics_imported': 'icsImported',
  'calendar.ics_subscription.created': 'icsSubscriptionCreated',
  'calendar.ics_subscription.updated': 'icsSubscriptionUpdated',
  'calendar.ics_subscription.deleted': 'icsSubscriptionDeleted',
  'calendar.share_link.created': 'shareLinkCreated',
  'calendar.share_link.revoked': 'shareLinkRevoked',
  'calendar.share_link.taken_down': 'shareLinkTakenDown',
  'event.created': 'eventCreated',
  'event.updated': 'eventUpdated',
  'event.deleted': 'eventDeleted',
  'event.moved': 'eventMoved',
  'event.split': 'eventSplit',
  'event.occurrence.updated': 'occurrenceUpdated',
  'event.occurrence.cancelled': 'occurrenceCancelled',
  'event.overrides.changed': 'overridesChanged',
  'event.overrides.revoked': 'overridesRevoked',
  'event.overrides.removed_with_group': 'overridesRemovedWithGroup',
  'event.restored': 'eventRestored',
  'event.attendees.invited': 'attendeesInvited',
  'event.attendees.removed': 'attendeesRemoved',
  'event.overrides.removed_with_user': 'overridesRemovedWithUser',
  'group.created': 'groupCreated',
  'group.updated': 'groupUpdated',
  'group.deleted': 'groupDeleted',
  'group.frozen': 'frozen',
  'group.unfrozen': 'unfrozen',
  'group.billing_owner_transferred': 'billingOwnerTransferred',
  'group.organization_changed': 'organizationChanged',
  'group.invite.created': 'inviteCreated',
  'group.invite.revoked': 'inviteRevoked',
  'group.member.joined': 'memberJoined',
  'group.member.left': 'memberLeft',
  'group.member.removed': 'memberRemoved',
  'group.member.role_changed': 'memberRoleChanged',
  'group.owner_handed_over': 'ownerHandedOver',
}

/** Something was added or removed as a whole: its values describe it, nothing changed "from – to". */
const wholeActions = new Set([
  'calendar.grant.created',
  'calendar.grant.removed',
  'calendar.grant.removed_with_group',
  'calendar.grant.removed_with_user',
  'event.occurrence.cancelled',
  'group.invite.created',
  'group.invite.revoked',
  'group.member.joined',
  'group.member.left',
  'group.member.removed',
])

/** Field of the snapshots by message key (`history.fields.*`). */
const fields: Record<string, string> = {
  title: 'title',
  name: 'name',
  description: 'description',
  location: 'location',
  url: 'url',
  status: 'status',
  transparency: 'transparency',
  color: 'color',
  categories: 'categories',
  recurrence: 'recurrence',
  recurrenceId: 'occurrence',
  'times.allDay': 'allDay',
  'times.start': 'start',
  'times.end': 'end',
  'times.timeZone': 'timeZone',
  defaultTimeZone: 'timeZone',
  overrides: 'overrides',
  owner: 'owner',
  principal: 'principal',
  level: 'level',
  'aclRelevant.creatorsManageOwnEvents': 'creatorsManage',
  'aclRelevant.creatorsMayShareExternally': 'creatorsShare',
  'aclRelevant.groupRoleDefaults.admin': 'defaultAdmin',
  'aclRelevant.groupRoleDefaults.member': 'defaultMember',
  'aclRelevant.groupRoleDefaults.viewer': 'defaultViewer',
  memberListVisibility: 'memberListVisibility',
  billingOwnerId: 'billingOwner',
  organization: 'organization',
  userId: 'person',
  role: 'role',
  kind: 'inviteKind',
  email: 'email',
  maxUses: 'maxUses',
  expiresAt: 'expiresAt',
}

const roles = ['owner', 'admin', 'member', 'viewer']

export function actionLabel(t: Translate, action: string): string {
  return t(`history.actions.${actions[action] ?? 'changed'}`)
}

/** Who did it: the person, a deleted account, someone without an account, or the system. */
export function actorLabel(t: Translate, actor: HistoryEntry['actor']): string {
  if (actor.name) return actor.name
  if (actor.kind === 'system') return t('history.actor.system')
  if (actor.kind === 'anonymous') return t('history.actor.anonymous')
  return t('history.actor.former')
}

export function historyLines(ctx: HistoryContext, entry: HistoryEntry): HistoryLine[] {
  const allDay = entry.changes.some((c) => c.field === 'times.allDay' && c.after === 'true')
  return entry.changes.flatMap((change): HistoryLine[] => {
    const key = fields[change.field]
    // A switch to or from all-day sets or clears the zone as well; the switch says it.
    if (!key || (change.field === 'times.timeZone' && allDay)) return []
    const label = ctx.t(`history.fields.${key}`)
    if (wholeActions.has(entry.action) || change.before === change.after) {
      return [{ label, value: valueText(ctx, change.field, change.after ?? change.before) }]
    }
    return [
      {
        label,
        before: valueText(ctx, change.field, change.before),
        after: valueText(ctx, change.field, change.after),
      },
    ]
  })
}

export function valueText(
  ctx: HistoryContext,
  field: string,
  value: string | null | undefined,
): string {
  const { t, names } = ctx
  if (value === null || value === undefined || value === '') return t('history.values.none')
  if (value === 'true') return t('history.values.yes')
  if (value === 'false') return t('history.values.no')
  switch (field) {
    case 'times.start':
    case 'times.end':
    case 'recurrenceId':
      return wallClock(ctx, value)
    case 'expiresAt':
      return new Intl.DateTimeFormat(ctx.locale, {
        dateStyle: 'medium',
        timeStyle: 'short',
      }).format(new Date(value))
    case 'recurrence':
      return describeRule(t, value.split(' ')[0]!)
    case 'times.timeZone':
    case 'defaultTimeZone':
      return value.replaceAll('_', ' ')
    case 'categories':
      return value.split(',').join(', ')
    case 'userId':
    case 'billingOwnerId':
      return names[value] ?? t('history.actor.former')
    case 'principal':
    case 'owner':
      return principalText(ctx, value)
    case 'overrides':
      return value
        .split('\n')
        .map((line) => {
          const [principal = '', level = ''] = line.split(' → ')
          return `${principalText(ctx, principal)}: ${levelLabel(t, level)}`
        })
        .join(', ')
    case 'role':
      return roles.includes(value) ? t(`groups.roles.${value}`) : value
    case 'level':
    case 'aclRelevant.groupRoleDefaults.admin':
    case 'aclRelevant.groupRoleDefaults.member':
    case 'aclRelevant.groupRoleDefaults.viewer':
      return calendarLevels.includes(value as CalendarLevel)
        ? t(`calendarSettings.levels.${value}.label`)
        : value
    case 'status':
      return choice(t, 'status', value, ['confirmed', 'tentative', 'cancelled'])
    case 'transparency':
      return choice(t, 'transparency', value, ['opaque', 'transparent'])
    case 'kind':
      return choice(t, 'inviteKind', value, ['email', 'link'])
    case 'memberListVisibility':
      return choice(t, 'memberListVisibility', value, ['all_members', 'members_and_above'])
    default:
      return value
  }
}

const choice = (t: Translate, key: string, value: string, known: string[]) =>
  known.includes(value) ? t(`history.values.${key}.${value}`) : value

/** `user:{id}`, `group:{id}[{minRole}]`, `anonymous` or `everyone`. */
function principalText({ t, names }: HistoryContext, value: string): string {
  const [, type = value, id, minRole] =
    /^(user|group):([0-9a-f-]+)(?:\[(\w+)\])?$/.exec(value) ?? []
  return principalLabel(t, { type, id, minRole }, id ? (names[id] ?? null) : null)
}

/** The event's own wall clock ("2026-11-02T18:00:00", or a date), not converted to another zone. */
function wallClock({ locale }: HistoryContext, value: string): string {
  const dateOnly = !value.includes('T')
  const date = new Date(dateOnly ? `${value}T00:00:00Z` : `${value.replace(/Z$/, '')}Z`)
  if (Number.isNaN(date.getTime())) return value
  return new Intl.DateTimeFormat(locale, {
    dateStyle: 'medium',
    ...(dateOnly ? {} : { timeStyle: 'short' }),
    timeZone: 'UTC',
  }).format(date)
}
