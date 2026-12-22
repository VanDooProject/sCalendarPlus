import { errorMessage, isApiError } from './errorMessages'

export const organizationRoles = ['member', 'admin', 'owner'] as const
export type OrganizationRole = (typeof organizationRoles)[number]

const rank = (role: OrganizationRole) => organizationRoles.indexOf(role)

export const asOrganizationRole = (role: string | undefined): OrganizationRole =>
  organizationRoles.find((known) => known === role) ?? 'member'

/** Admins and owners see plan and usage, bring in groups and manage members. */
export const canManageOrganization = (role: OrganizationRole) => rank(role) >= rank('admin')

/** The roles `actor` may give a member who has `current` (Core/Organizations/OrganizationPolicy). */
export function rolesToGive(
  actor: OrganizationRole,
  current: OrganizationRole,
  self: boolean,
): OrganizationRole[] {
  if (actor === 'owner') return [...organizationRoles]
  return self ? organizationRoles.filter((role) => rank(role) <= rank(current)) : [current]
}

export const canRemoveMember = (
  actor: OrganizationRole,
  current: OrganizationRole,
  self: boolean,
) => self || actor === 'owner' || (actor === 'admin' && current === 'member')

/** Only a paid organization (or a self-hosted instance) takes groups. */
export const takesGroups = (plan: string) => plan === 'team' || plan === 'selfhost'

type Translate = (key: string, named?: Record<string, unknown>) => string

/** A sentence for an error of an organization page; `conflict` depends on what was tried. */
export function organizationErrorMessage(
  t: Translate,
  error: unknown,
  action: 'delete' | 'addGroup' | 'other' = 'other',
): string {
  if (isApiError(error, 'last_owner')) return t('organizations.errors.lastOwner')
  if (isApiError(error, 'insufficient_permission')) return t('organizations.errors.forbidden')
  if (isApiError(error, 'feature_not_in_plan')) return t('organizations.groups.needsTeam')
  if (isApiError(error, 'conflict') && action === 'delete') {
    return t('organizations.errors.deleteConflict')
  }
  if (isApiError(error, 'conflict') && action === 'addGroup') {
    return t('organizations.errors.groupTaken')
  }
  return errorMessage(t, error)
}
