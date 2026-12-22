import { createServer, type Server } from 'node:http'
import type { AddressInfo } from 'node:net'
import { expect, test, type Browser, type FrameLocator, type Page } from '@playwright/test'
import { linkTo, waitForEmail } from './mailpit'

const password = 'e2e correct horse battery'
const unsafe = { 'X-Requested-With': 'scal' }
const unique = (name: string) =>
  `e2e-${name}-${Date.now()}-${Math.random().toString(36).slice(2, 8)}@example.test`

/** A confirmed, signed-in account in its own browser context. */
async function host(browser: Browser) {
  const page = await (await browser.newContext()).newPage()
  const email = unique('host')
  await post(page, '/api/v1/auth/register', {
    email,
    password,
    displayName: 'Hanna Host',
    locale: 'en',
    timeZone: 'Europe/Berlin',
  })
  await page.goto(
    linkTo(await waitForEmail(page.request, email, /confirm your email/i), '/verify-email'),
  )
  await expect(page.getByRole('heading', { name: 'Email address confirmed' })).toBeVisible()
  await post(page, '/api/v1/auth/login', { email, password })
  return page
}

async function post(page: Page, path: string, data: unknown) {
  const response = await page.request.post(path, { headers: unsafe, data })
  expect(response.ok(), `${path}: ${response.status()} ${await response.text()}`).toBeTruthy()
  return response.status() === 204 ? null : JSON.parse((await response.text()) || 'null')
}

/** Another website (other site than `localhost`: no session cookie) with the embed code. */
async function website(snippet: string): Promise<{ url: string; server: Server }> {
  const server = createServer((_, response) => {
    response.setHeader('Content-Type', 'text/html; charset=utf-8')
    response.end(
      `<!doctype html><title>Club</title><h1>Our club</h1>${snippet}
       <script>addEventListener('scal:booked', () => { document.title = 'Thank you' })</script>`,
    )
  })
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve))
  return { url: `http://127.0.0.1:${(server.address() as AddressInfo).port}/`, server }
}

const times = (scope: Page | FrameLocator) => scope.getByTestId('booking-times').getByRole('button')

test('a guest books in an embedded page: buffers hold, answers are checked, the link cancels', async ({
  browser,
}) => {
  test.slow()
  const owner = await host(browser)
  const calendar = await post(owner, '/api/v1/calendars', {
    name: 'Practice',
    defaultTimeZone: 'Europe/Berlin',
  })

  // The owner creates the page in the app: 30 minutes free before and 60 after, custom form.
  await owner.goto('/booking/new')
  await expect(owner.getByTestId('booking-page-calendar')).toContainText('Practice')
  await owner.getByTestId('booking-page-title').fill('First visit')
  await owner.getByTestId('booking-page-interval').fill('30')
  await owner.getByTestId('booking-page-bufferBefore').fill('30')
  await owner.getByTestId('booking-page-bufferAfter').fill('60')
  await owner.getByTestId('booking-page-save').click()

  // The form tab follows: "On site" leads to a field of its own, one field is hidden.
  await expect(owner.getByTestId('booking-form-editor')).toBeVisible()
  await owner.getByTestId('booking-page-country').selectOption('AT')
  const add = async (type: string) => {
    await owner.getByTestId('booking-field-add').click()
    await owner.getByTestId(`booking-field-add-${type}`).click()
  }
  await add('phone')
  await owner.getByTestId('booking-field-1-required').getByRole('checkbox').click()
  await add('billing_address')
  await owner.getByTestId('booking-field-2-required').getByRole('checkbox').click()
  await add('textarea')
  await owner.getByTestId('booking-field-3-label').fill('Internal note')
  await owner.getByTestId('booking-field-3-hide').click()
  await add('select')
  await owner.getByTestId('booking-field-4-label').fill('Where?')
  await owner.getByTestId('booking-field-4-option-0').fill('Online')
  await owner.getByTestId('booking-field-4-option-1').fill('On site')
  await owner.getByTestId('booking-field-4-option-1-add').click()
  await owner.getByTestId('booking-field-4-option-1-add-text').click()
  await owner.getByTestId('booking-field-5-label').fill('Which floor?')
  await owner.getByTestId('booking-field-5-required').getByRole('checkbox').click()
  await owner.getByTestId('booking-form-language-de').click()
  await owner.getByTestId('booking-field-4-label').fill('Wo?')
  await owner.getByTestId('booking-field-4-option-1').fill('Vor Ort')
  await owner.getByTestId('booking-field-5-label').fill('Welcher Stock?')
  await owner.getByTestId('booking-form-save').click()
  await expect(owner.getByTestId('booking-form-save')).toBeDisabled()
  await owner.getByTestId('tab-share').click()
  const snippet = await owner.getByTestId('booking-share-script').innerText()
  const pageUrl = await owner.getByTestId('booking-share-link').innerText()

  // Wednesday of next week, 12:00–13:00 is busy: free are starts until 10:00 and from 13:30.
  const now = new Date()
  const wednesday = new Date(now.getTime() + (((3 - now.getUTCDay() + 7) % 7) + 7) * 86_400_000)
  const date = wednesday.toISOString().slice(0, 10)
  await post(owner, '/api/v1/events', {
    calendarId: calendar.id,
    title: 'Secret lunch',
    start: { dateTime: `${date}T12:00:00`, timeZone: 'Europe/Berlin' },
    end: { dateTime: `${date}T13:00:00` },
  })

  const { url, server } = await website(snippet)
  try {
    const context = await browser.newContext({ timezoneId: 'Europe/Berlin', locale: 'en-GB' })
    const page = await context.newPage()
    const errors: string[] = []
    page.on('console', (m) => {
      // The api refuses one phone number below (400) on purpose.
      if (m.type() === 'error' && !/status of 400|favicon/.test(m.text())) errors.push(m.text())
    })
    await page.goto(url)
    const frame = page.frameLocator('iframe[title="First visit"]')
    await expect(frame.getByRole('heading', { name: 'First visit' })).toBeVisible()
    const day = frame.getByTestId(`booking-day-${date}`)
    await expect(times(frame).first()).toBeVisible()
    if (!(await day.isVisible())) await frame.getByTestId('booking-next-month').click()
    await day.click()
    await expect(times(frame)).toHaveText([
      '9:00 AM',
      '9:30 AM',
      '10:00 AM',
      '1:30 PM',
      '2:00 PM',
      '2:30 PM',
      '3:00 PM',
      '3:30 PM',
      '4:00 PM',
    ])
    await times(frame).filter({ hasText: '2:00 PM' }).click()

    const email = unique('guest')
    await frame.getByTestId('booking-name').fill('Gina Guest')
    await frame.getByTestId('booking-email_address').fill(email)
    await frame.getByTestId('booking-phone_number').fill('01 23')
    await frame.getByTestId('booking-billing_address-name').fill('Gina Guest')
    await frame.getByTestId('booking-billing_address-street').fill('Ring 1')
    await frame.getByTestId('booking-billing_address-postalCode').fill('10100')
    await frame.getByTestId('booking-billing_address-city').fill('Wien')
    await expect(frame.getByText('Internal note')).toHaveCount(0)
    await expect(frame.getByText('Which floor?')).toHaveCount(0)
    await frame.getByTestId('booking-where').selectOption({ label: 'On site' })
    await frame.getByTestId('booking-which_floor').fill('Third')
    await frame.getByTestId('booking-submit').click()
    await expect(frame.getByText('This is not a valid postal code for the country.')).toBeVisible()
    await expect(frame.getByText('Enter a valid phone number.')).toBeVisible()
    await frame.getByTestId('booking-phone_number').fill('01 5136100')
    await frame.getByTestId('booking-billing_address-postalCode').fill('1010')
    await frame.getByTestId('booking-submit').click()
    await expect(frame.getByRole('heading', { name: 'Your appointment is booked' })).toBeVisible()
    await expect(page).toHaveTitle('Thank you')

    // The iframe is as high as its content.
    const heights = await page.locator('iframe').evaluate((el) => el.clientHeight)
    const content = await frame.getByTestId('embed').evaluate((el) => el.clientHeight)
    expect(Math.abs(heights - content)).toBeLessThanOrEqual(2)

    // The booked time and its buffers are gone on the public page too.
    const visitor = await context.newPage()
    await visitor.goto(pageUrl)
    await expect(times(visitor).first()).toBeVisible()
    if (!(await visitor.getByTestId(`booking-day-${date}`).isVisible())) {
      await visitor.getByTestId('booking-next-month').click()
    }
    await visitor.getByTestId(`booking-day-${date}`).click()
    await expect(times(visitor)).toHaveText(['9:00 AM', '9:30 AM', '10:00 AM', '4:00 PM'])

    // The owner sees the answers.
    await owner.getByTestId('tab-appointments').click()
    await expect(owner.getByRole('heading', { name: 'Gina Guest' })).toBeVisible()
    await expect(owner.getByRole('link', { name: '+4315136100' })).toBeVisible()
    await expect(owner.getByText('Austria')).toBeVisible()
    await expect(owner.getByText('On site')).toBeVisible()
    await expect(owner.getByText('Third')).toBeVisible()

    // A German guest reads the German texts.
    const german = await (await browser.newContext({ locale: 'de-DE' })).newPage()
    await german.goto(pageUrl)
    await times(german).first().click()
    await expect(german.getByText('Wo?')).toBeVisible()
    await german.getByTestId('booking-where').selectOption({ label: 'Vor Ort' })
    await expect(german.getByText('Welcher Stock?')).toBeVisible()

    // The link in the mail cancels.
    const mail = await waitForEmail(page.request, email, /First visit/)
    await visitor.goto(linkTo(mail, '/appointment'))
    await visitor.getByTestId('appointment-cancel').click()
    await visitor.getByTestId('appointment-cancel-confirm').click()
    await expect(visitor.getByText('This appointment is cancelled.')).toBeVisible()
    expect(errors).toEqual([])
  } finally {
    server.close()
  }
})

test('only embed pages may be framed', async ({ page, baseURL }) => {
  const { url, server } = await website(
    `<iframe id="app" src="${baseURL}/login"></iframe><iframe id="embed" src="${baseURL}/embed/book/unknown"></iframe>`,
  )
  try {
    await page.goto(url)
    await expect(
      page
        .frameLocator('#embed')
        .getByRole('heading', { name: 'This booking page is not available' }),
    ).toBeVisible()
    await expect(page.frameLocator('#app').getByRole('heading', { name: 'Sign in' })).toHaveCount(0)
  } finally {
    server.close()
  }
})
