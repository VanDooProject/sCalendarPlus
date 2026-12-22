import {
  createRouter,
  createWebHistory,
  type RouteLocationNormalized,
  type RouterHistory,
} from 'vue-router'
import type { QueryClient } from '@tanstack/vue-query'
import { sessionQuery } from '@/composables/session'
import { legalDocuments, legalRouteName } from '@/lib/legal'
import { safeNext } from '@/lib/redirect'

declare module 'vue-router' {
  interface RouteMeta {
    /** i18n key of the page title. */
    title?: string
    /** Signed-out visitors are sent to `/login?next=…`. */
    requiresAuth?: boolean
    /** Signed-in users are sent on (`next` or the calendar), e.g. login and register. */
    guestOnly?: boolean
    /** May be framed by other websites (deploy/caddy/web.Caddyfile): never leads to other pages. */
    embed?: boolean
    /** AuthLayout: a wide reading column instead of the narrow form card (legal pages). */
    wide?: boolean
  }
}

export interface AppRouterOptions {
  history?: RouterHistory
  queryClient: QueryClient
}

export const homeRoute = { name: 'calendar' } as const

/** Every page is its own chunk; layouts too (signed-out visitors never load the shell). */
export function createAppRouter({ history = createWebHistory(), queryClient }: AppRouterOptions) {
  const router = createRouter({
    history,
    routes: [
      {
        path: '/',
        component: () => import('./layouts/AppShell.vue'),
        meta: { requiresAuth: true },
        children: [
          { path: '', redirect: homeRoute },
          {
            path: 'calendar',
            name: 'calendar',
            component: () => import('./views/calendar/CalendarView.vue'),
            meta: { title: 'nav.calendar' },
          },
          {
            path: 'calendars/:calendarId/settings',
            name: 'calendar-settings',
            component: () => import('./views/calendar/CalendarSettingsView.vue'),
            meta: { title: 'calendar.settings' },
          },
          {
            path: 'approvals',
            name: 'approvals',
            component: () => import('./views/approvals/ApprovalsView.vue'),
            meta: { title: 'approvals.title' },
          },
          {
            path: 'groups',
            name: 'groups',
            component: () => import('./views/groups/GroupsView.vue'),
            meta: { title: 'nav.groups' },
          },
          {
            path: 'groups/:groupId',
            component: () => import('./views/groups/GroupView.vue'),
            children: [
              {
                path: '',
                name: 'group',
                redirect: (to) => ({ name: 'group-members', params: to.params }),
              },
              {
                path: 'members',
                name: 'group-members',
                component: () => import('./views/groups/GroupMembersView.vue'),
                meta: { title: 'groups.tabs.members' },
              },
              {
                path: 'availability',
                name: 'group-availability',
                component: () => import('./views/groups/GroupAvailabilityView.vue'),
                meta: { title: 'groups.tabs.availability' },
              },
              {
                path: 'invites',
                name: 'group-invites',
                component: () => import('./views/groups/GroupInvitesView.vue'),
                meta: { title: 'groups.tabs.invites' },
              },
              {
                path: 'settings',
                name: 'group-settings',
                component: () => import('./views/groups/GroupSettingsView.vue'),
                meta: { title: 'groups.tabs.settings' },
              },
            ],
          },
          // Event links (feed descriptions link here): open the calendar at the event.
          {
            path: 'e/:eventId',
            name: 'event-link',
            component: () => import('./views/calendar/EventLinkView.vue'),
            meta: { title: 'eventLink.title' },
          },
          {
            path: 'e/:eventId/edit',
            name: 'event-link-edit',
            component: () => import('./views/calendar/EventLinkView.vue'),
            props: { edit: true },
            meta: { title: 'eventLink.title' },
          },
          {
            path: 'help/calendar-apps',
            name: 'help-calendar-apps',
            component: () => import('./views/help/CalendarAppsView.vue'),
            meta: { title: 'help.calendarApps.title' },
          },
          {
            path: 'booking',
            name: 'booking',
            component: () => import('./views/booking/BookingPagesView.vue'),
            meta: { title: 'nav.booking' },
          },
          {
            path: 'booking/new',
            name: 'booking-new',
            component: () => import('./views/booking/BookingPageNewView.vue'),
            meta: { title: 'bookingPages.new' },
          },
          {
            path: 'booking/:pageId',
            component: () => import('./views/booking/BookingPageView.vue'),
            children: [
              {
                path: '',
                redirect: (to) => ({ name: 'booking-appointments', params: to.params }),
              },
              {
                path: 'appointments',
                name: 'booking-appointments',
                component: () => import('./views/booking/BookingAppointmentsView.vue'),
                meta: { title: 'bookingPages.tabs.appointments' },
              },
              {
                path: 'dates',
                name: 'booking-dates',
                component: () => import('./views/booking/BookingDatesView.vue'),
                meta: { title: 'bookingPages.tabs.dates' },
              },
              {
                path: 'form',
                name: 'booking-form',
                component: () => import('./views/booking/BookingFormView.vue'),
                meta: { title: 'bookingPages.tabs.form' },
              },
              {
                path: 'settings',
                name: 'booking-settings',
                component: () => import('./views/booking/BookingSettingsView.vue'),
                meta: { title: 'bookingPages.tabs.settings' },
              },
              {
                path: 'share',
                name: 'booking-share',
                component: () => import('./views/booking/BookingShareView.vue'),
                meta: { title: 'bookingPages.tabs.share' },
              },
            ],
          },
          {
            path: 'admin',
            component: () => import('./layouts/AdminLayout.vue'),
            children: [
              { path: '', name: 'admin', redirect: { name: 'admin-users' } },
              {
                path: 'users',
                name: 'admin-users',
                component: () => import('./views/admin/AdminUsersView.vue'),
                meta: { title: 'admin.title' },
              },
              {
                path: 'organizations',
                name: 'admin-organizations',
                component: () => import('./views/admin/AdminOrganizationsView.vue'),
                meta: { title: 'admin.title' },
              },
              {
                path: 'reports',
                name: 'admin-reports',
                component: () => import('./views/admin/AdminReportsView.vue'),
                meta: { title: 'admin.title' },
              },
              {
                path: 'features',
                name: 'admin-features',
                component: () => import('./views/admin/AdminFeaturesView.vue'),
                meta: { title: 'admin.title' },
              },
            ],
          },
          {
            path: 'settings',
            component: () => import('./layouts/SettingsLayout.vue'),
            children: [
              {
                path: 'webhooks',
                name: 'settings-webhooks',
                component: () => import('./views/settings/WebhooksView.vue'),
                meta: { title: 'webhooks.title' },
              },
              { path: '', name: 'settings', redirect: { name: 'settings-profile' } },
              {
                path: 'profile',
                name: 'settings-profile',
                component: () => import('./views/settings/ProfileView.vue'),
                meta: { title: 'settings.profile.title' },
              },
              {
                path: 'security',
                name: 'settings-security',
                component: () => import('./views/settings/SecurityView.vue'),
                meta: { title: 'settings.security.title' },
              },
              {
                path: 'api-tokens',
                name: 'settings-api-tokens',
                component: () => import('./views/settings/ApiTokensView.vue'),
                meta: { title: 'apiTokens.title' },
              },
              {
                path: 'feeds',
                name: 'settings-feeds',
                component: () => import('./views/settings/FeedsView.vue'),
                meta: { title: 'feeds.title' },
              },
              {
                path: 'notifications',
                name: 'settings-notifications',
                component: () => import('./views/settings/NotificationsView.vue'),
                meta: { title: 'settings.notifications.title' },
              },
              {
                path: 'billing',
                name: 'settings-billing',
                component: () => import('./views/settings/BillingView.vue'),
                meta: { title: 'settings.billing.title' },
              },
              {
                path: 'branding',
                name: 'settings-branding',
                component: () => import('./views/settings/BrandingView.vue'),
                meta: { title: 'branding.title' },
              },
              {
                path: 'organizations',
                name: 'settings-organizations',
                component: () => import('./views/settings/OrganizationsView.vue'),
                meta: { title: 'organizations.title' },
              },
            ],
          },
          {
            path: 'organizations/:organizationId',
            name: 'organization',
            component: () => import('./views/organizations/OrganizationView.vue'),
            meta: { title: 'organizations.one' },
          },
        ],
      },
      {
        path: '/',
        component: () => import('./layouts/AuthLayout.vue'),
        children: [
          {
            path: 'login',
            name: 'login',
            component: () => import('./views/auth/LoginView.vue'),
            meta: { title: 'auth.login.title', guestOnly: true },
          },
          {
            path: 'login/external',
            name: 'login-external',
            component: () => import('./views/auth/ExternalLoginView.vue'),
            meta: { title: 'auth.login.title' },
          },
          {
            path: 'register',
            name: 'register',
            component: () => import('./views/auth/RegisterView.vue'),
            meta: { title: 'auth.register.title', guestOnly: true },
          },
          {
            path: 'forgot-password',
            name: 'forgot-password',
            component: () => import('./views/auth/ForgotPasswordView.vue'),
            meta: { title: 'auth.forgot.title' },
          },
          {
            path: 'reset-password',
            name: 'reset-password',
            component: () => import('./views/auth/ResetPasswordView.vue'),
            meta: { title: 'auth.reset.title' },
          },
          {
            path: 'verify-email',
            name: 'verify-email',
            component: () => import('./views/auth/VerifyEmailView.vue'),
            meta: { title: 'auth.verify.title' },
          },
          {
            path: 'invite',
            name: 'invite',
            component: () => import('./views/invite/InviteView.vue'),
            meta: { title: 'invite.title' },
          },
          {
            path: 'report-abuse',
            name: 'report-abuse',
            component: () => import('./views/ReportAbuseView.vue'),
            meta: { title: 'abuse.title' },
          },
          // Public for everyone, signed in or not.
          ...legalDocuments.map((doc) => ({
            path: `legal/${doc}`,
            name: legalRouteName(doc),
            component: () => import('./views/legal/LegalView.vue'),
            props: { doc },
            meta: { title: `legal.pages.${doc}.title`, wide: true },
          })),
        ],
      },
      {
        path: '/',
        component: () => import('./layouts/BookingLayout.vue'),
        children: [
          {
            path: 'book/:slug',
            name: 'book',
            component: () => import('./views/booking/BookView.vue'),
            meta: { title: 'booking.title' },
          },
          {
            path: 'appointment',
            name: 'appointment',
            component: () => import('./views/booking/AppointmentView.vue'),
            meta: { title: 'booking.appointment.title' },
          },
        ],
      },
      {
        path: '/embed',
        component: () => import('./layouts/EmbedLayout.vue'),
        meta: { embed: true },
        children: [
          {
            path: 'book/:slug',
            name: 'embed-book',
            component: () => import('./views/booking/BookView.vue'),
            meta: { title: 'booking.title' },
          },
          {
            path: 'calendar',
            name: 'embed-calendar',
            component: () => import('./views/embed/EmbedCalendarView.vue'),
            meta: { title: 'calendar.title' },
          },
          {
            path: ':pathMatch(.*)*',
            name: 'embed-not-found',
            component: () => import('./views/embed/EmbedNotFoundView.vue'),
            meta: { title: 'notFound.title' },
          },
        ],
      },
      {
        path: '/:pathMatch(.*)*',
        name: 'not-found',
        component: () => import('./views/NotFoundView.vue'),
        meta: { title: 'notFound.title' },
      },
    ],
  })

  router.beforeEach(async (to: RouteLocationNormalized, from: RouteLocationNormalized) => {
    // A framed document stays an embed page: the rest of the app must not run inside other websites.
    if (from.meta.embed && !to.meta.embed) return false
    if (!to.meta.requiresAuth && !to.meta.guestOnly) return true
    let signedIn: boolean
    try {
      signedIn = (await queryClient.ensureQueryData(sessionQuery())) !== null
    } catch {
      // The api is unreachable: show the page; the shell renders the error with a retry.
      return true
    }
    if (to.meta.requiresAuth && !signedIn) {
      // The home page is where a login leads anyway: keep the URL clean.
      const home = router.resolve(homeRoute).fullPath
      return { name: 'login', query: to.fullPath === home ? {} : { next: to.fullPath } }
    }
    if (to.meta.guestOnly && signedIn) {
      return safeNext(to.query.next) ?? homeRoute
    }
    return true
  })

  return router
}
