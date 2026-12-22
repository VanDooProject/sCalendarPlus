import { expect, test } from '@playwright/test'
import { linkTo, waitForEmail } from './mailpit'

test('add a passkey and sign in with it', async ({ page, request }) => {
  const email = `e2e-${Date.now()}-${Math.random().toString(36).slice(2, 8)}@example.test`
  const password = 'e2e correct horse battery'

  // Chromium's virtual authenticator stands in for Touch ID, Windows Hello and the like.
  const cdp = await page.context().newCDPSession(page)
  await cdp.send('WebAuthn.enable')
  await cdp.send('WebAuthn.addVirtualAuthenticator', {
    options: {
      protocol: 'ctap2',
      transport: 'internal',
      hasResidentKey: true,
      hasUserVerification: true,
      isUserVerified: true,
      automaticPresenceSimulation: true,
    },
  })

  await page.goto('/register')
  await page.getByLabel('Name').fill('Passkey Tester')
  await page.getByLabel('Email address').fill(email)
  await page.getByLabel('Password', { exact: true }).fill(password)
  await page.getByLabel('Repeat the password').fill(password)
  await page.getByRole('button', { name: 'Create account' }).click()
  await page.goto(
    linkTo(await waitForEmail(request, email, /confirm your email/i), '/verify-email'),
  )
  await expect(page.getByRole('heading', { name: 'Email address confirmed' })).toBeVisible()
  await page.goto('/login?next=/settings/security')
  await page.getByLabel('Email address').fill(email)
  await page.getByLabel('Password', { exact: true }).fill(password)
  await page.getByRole('button', { name: 'Sign in' }).click()

  await page.getByRole('button', { name: 'Add a passkey' }).click()
  await page.getByLabel('Current password').fill(password)
  await page.getByRole('button', { name: 'Continue' }).click()
  await expect(page.getByTestId('passkey')).toHaveCount(1)

  // Sign out and in again, without email address or password.
  await page.getByTestId('user-menu-trigger').click()
  await page.getByRole('menuitem', { name: 'Sign out' }).click()
  await expect(page).toHaveURL(/\/login/)
  await page.getByRole('button', { name: 'Use a passkey' }).click()
  await expect(page).toHaveURL(/\/calendar$/)
  await expect(page.getByTestId('user-menu-trigger')).toContainText('Passkey Tester')

  // A removed passkey is refused.
  await page.goto('/settings/security')
  await page.getByTestId('passkey-remove').click()
  await page.getByTestId('passkey-remove-confirm').click()
  await expect(page.getByTestId('passkey')).toHaveCount(0)
  await page.getByTestId('user-menu-trigger').click()
  await page.getByRole('menuitem', { name: 'Sign out' }).click()
  await page.getByRole('button', { name: 'Use a passkey' }).click()
  await expect(page.getByTestId('form-error')).toContainText('not known here')
})
