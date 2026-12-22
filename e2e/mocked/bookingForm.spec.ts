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
