import AxeBuilder from '@axe-core/playwright'
import { expect, test, type Page } from '@playwright/test'
import { booking } from './fixtures'

const order = (page: Page) =>
  page.getByTestId('booking-fields').locator('[data-testid$="-toggle"] .font-medium')

async function center(page: Page, id: string) {
  const box = (await page.getByTestId(id).boundingBox())!
  return { x: box.x + box.width / 2, y: box.y + box.height / 2, height: box.height }
}

test('fields are dragged with the mouse, Escape cancels', async ({ page }) => {
  await page.goto(`/booking/${booking.pageId}/form`)
  await expect(order(page).first()).toHaveText('Email *')
  const from = await center(page, 'booking-field-0-drag')
  const to = await center(page, 'booking-field-2-drag')

  await page.mouse.move(from.x, from.y)
  await page.mouse.down()
  await page.mouse.move(to.x, to.y + 10, { steps: 5 })
  await page.keyboard.press('Escape')
  await page.mouse.up()
  await expect(order(page).first()).toHaveText('Email *')

  await page.mouse.move(from.x, from.y)
  await page.mouse.down()
  await page.mouse.move(to.x, to.y + 10, { steps: 5 })
  await page.mouse.up()
  await expect(order(page).nth(0)).toHaveText('Phone *')
  await expect(order(page).nth(2)).toHaveText('Email *')
})

test('files and patterns are set up and tried in the preview', async ({ page }) => {
  await page.goto(`/booking/${booking.pageId}/form`)
  await expect(order(page).first()).toHaveText('Email *')
  const rows = page.getByTestId('booking-fields').locator('[data-field]')
  const index = await rows.count()
  await page.getByTestId('booking-field-add').click()
  await page.getByTestId('booking-field-add-file').click()
  await page.getByTestId(`booking-field-${index}-label`).fill('Floor plan')
  await page.getByTestId('booking-field-add').click()
  await page.getByTestId('booking-field-add-text').click()
  const code = `booking-field-${index + 1}`
  await page.getByTestId(`${code}-label`).fill('Customer number')
  await page.getByTestId(`${code}-pattern`).fill('[A-Z][0-9]+')
  await page.getByTestId(`${code}-patternMessage`).fill('It looks like A123.')

  const preview = page.getByTestId('booking-preview')
  const pdf = { name: 'plan.pdf', mimeType: 'application/pdf', buffer: Buffer.from('%PDF-') }
  await preview.getByLabel('Floor plan').setInputFiles([pdf, { ...pdf, name: 'plan-2.pdf' }])
  await expect(preview.getByText('plan-2.pdf')).toBeVisible()
  await preview.getByRole('button', { name: 'Remove plan.pdf' }).click()
  await expect(preview.getByText('plan.pdf')).toBeHidden()
  await preview.getByLabel('Customer number').fill('123')
  await page.getByTestId('booking-preview-check').click()
  await expect(preview.getByText('It looks like A123.')).toBeVisible()
  await preview.getByLabel('Customer number').fill('A1')
  await expect(preview.getByText('It looks like A123.')).toBeHidden()

  const { violations } = await new AxeBuilder({ page }).analyze()
  expect(violations).toEqual([])
})

test.describe('on a phone', () => {
  test.use({ viewport: { width: 390, height: 844 }, hasTouch: true, isMobile: true })

  test('fields are dragged with a finger, edit and preview take turns', async ({ page }) => {
    await page.goto(`/booking/${booking.pageId}/form`)
    await expect(order(page).first()).toHaveText('Email *')
    await page.getByTestId('booking-field-0-drag').scrollIntoViewIfNeeded()
    const from = await center(page, 'booking-field-0-drag')
    const to = await center(page, 'booking-field-1-drag')
    const touch = await page.context().newCDPSession(page)
    const send = (type: 'touchStart' | 'touchMove' | 'touchEnd', y?: number) =>
      touch.send('Input.dispatchTouchEvent', {
        type,
        touchPoints: y === undefined ? [] : [{ x: from.x, y }],
      })
    await send('touchStart', from.y)
    for (const part of [0.3, 0.6, 1]) await send('touchMove', from.y + (to.y - from.y + 8) * part)
    await send('touchEnd')
    await expect(order(page).first()).toHaveText('Phone *')

    await expect(page.getByTestId('booking-preview')).toBeHidden()
    await page.getByTestId('booking-form-preview').click()
    await expect(page.getByTestId('booking-preview')).toBeVisible()
    await expect(page.getByTestId('booking-fields')).toBeHidden()
    const overflow = await page.evaluate(
      () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
    )
    expect(overflow).toBe(0)
  })
})
