import { createServer, type Server } from 'node:http'
import type { AddressInfo } from 'node:net'
import { expect, test, type Page } from '@playwright/test'
import { expectAccessible } from '../support/a11y'
import { booking, embedTokens } from './fixtures'

/** Another website: a different site than the app on `localhost`. */
let server: Server
let html = ''
let url = ''

test.beforeAll(async () => {
  server = createServer((_, response) => {
    response.setHeader('Content-Type', 'text/html; charset=utf-8')
    response.end(
      `<!doctype html><html lang="en"><meta name="viewport" content="width=device-width"><title>Club</title><h1>Our club</h1>${html}`,
    )
  })
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve))
  url = `http://127.0.0.1:${(server.address() as AddressInfo).port}/`
})
test.afterAll(() => server.close())

const heading = (page: Page, tag: string) =>
  page.locator(tag).frameLocator('iframe').getByRole('heading', { name: 'First call' })

async function expectFittingHeight(page: Page, tag: string) {
  const frame = page.locator(`${tag} iframe`)
  const content = page.locator(tag).frameLocator('iframe').getByTestId('embed')
  await expect
    .poll(async () => {
      const [outer, inner] = [await frame.boundingBox(), await content.boundingBox()]
      return Math.abs(outer!.height - inner!.height)
    })
    .toBeLessThanOrEqual(2)
}

test('Squarespace: the code from the Share tab shows the page', async ({ page }) => {
  await page.goto(`/booking/${booking.pageId}/share`)
  html = await page.getByTestId('booking-share-script').innerText()
  await page.goto(url)
  await expect(heading(page, 'scal-booking')).toBeVisible()
  await expectFittingHeight(page, 'scal-booking')

  // `normal` on a dark website too, else the browser paints a box behind a transparent booking page.
  await page.addStyleTag({ content: 'html { color-scheme: dark }' })
  await expect(page.locator('scal-booking iframe')).toHaveCSS('color-scheme', 'normal')
})

function addLikeWix(page: Page, src: string, tag: string, type: string) {
  return page.evaluate(
    ({ src, tag, type }) => {
      document.getElementById('container')!.append(document.createElement(tag))
      const script = document.createElement('script')
      script.type = type
      script.src = src
      document.head.append(script)
    },
    { src, tag, type },
  )
}

/** How Wix loads the script is not documented, so both ways must work. */
for (const type of ['text/javascript', 'module']) {
  test(`Wix: the two values from the Share tab show the page (${type})`, async ({ page }) => {
    await page.goto(`/booking/${booking.pageId}/share`)
    await page.getByTestId('booking-share-builder').selectOption('wix')
    await expectAccessible(page, 'steps for Wix')
    const src = await page.getByTestId('booking-share-wix-url').innerText()
    const tag = await page.getByTestId('booking-share-wix-tag').innerText()

    html = '<div id="container" style="display:flex"></div>'
    await page.setViewportSize({ width: 390, height: 844 })
    await page.goto(url)
    await addLikeWix(page, src, tag, type)
    await expect(heading(page, tag)).toBeVisible()
    await expectFittingHeight(page, tag)
    expect((await page.locator(`${tag} iframe`).boundingBox())!.width).toBeGreaterThan(350)

    // Wix changes pages without a reload: the element leaves and comes back.
    await page.evaluate((tag) => {
      const container = document.getElementById('container')!
      container.replaceChildren()
      container.append(document.createElement(tag))
    }, tag)
    await expect(heading(page, tag)).toBeVisible()
    await expectFittingHeight(page, tag)
  })
}

/** The mocks only know fixed secrets, so these use one instead of the code of a new link. */
for (const type of ['text/javascript', 'module']) {
  test(`Wix: a calendar with registration for an event (${type})`, async ({ page, baseURL }) => {
    const requests: string[] = []
    page.on('request', (request) => requests.push(request.url()))
    html = '<div id="container" style="display:flex"></div>'
    await page.goto(url)
    const tag = `scal-calendar-${embedTokens.read.slice(0, 8).toLowerCase()}`
    await addLikeWix(page, `${baseURL}/embed.js#calendar=${embedTokens.read}`, tag, type)
    const frame = page.locator(tag).frameLocator('iframe')
    await expect(frame.getByTestId('widget-event').first()).toBeVisible()
    await expectFittingHeight(page, tag)

    await frame.getByTestId('widget-event').filter({ hasText: 'Training' }).first().click()
    await expect(frame.getByRole('heading', { name: 'Training' })).toBeVisible()
    await expectFittingHeight(page, tag)
    // Registration for an event opens in the same frame and leads back to it.
    await frame.getByTestId('widget-back').click()
    await frame.getByTestId('widget-next').click()
    await frame.getByTestId('widget-event').filter({ hasText: 'Pottery workshop' }).click()
    await frame.getByTestId('widget-register').click()
    await expect(frame.getByTestId('booking-form')).toBeVisible()
    await expectFittingHeight(page, tag)
    await frame.getByTestId('booking-to-calendar').click()
    await expect(frame.getByRole('heading', { name: 'Pottery workshop' })).toBeVisible()

    // Playwright reports addresses with their fragment, which is all a server never sees.
    expect(requests.map((r) => r.split('#')[0]).join()).not.toContain(embedTokens.read)
  })
}

test('Squarespace: a booking page and a calendar on the same page', async ({ page, baseURL }) => {
  html = `<scal-booking page="${booking.slug}"></scal-booking><scal-calendar calendar="${embedTokens.busy}" lang="de"></scal-calendar><script async src="${baseURL}/embed.js"></script>`
  await page.goto(url)
  await expect(heading(page, 'scal-booking')).toBeVisible()
  const calendar = page.locator('scal-calendar').frameLocator('iframe')
  await expect(calendar.getByTestId('busy-event').first()).toBeVisible()
  await expectFittingHeight(page, 'scal-booking')
  await expectFittingHeight(page, 'scal-calendar')
})
