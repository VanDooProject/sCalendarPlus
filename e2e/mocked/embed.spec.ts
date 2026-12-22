import { expect, test } from "@playwright/test";
import { expectAccessible } from "../support/a11y";
import { calendars, embedTokens, startSignedOut } from "./fixtures";

test("visitors browse an embedded calendar and open an event", async ({
  page,
}) => {
  await startSignedOut(page);
  await page.goto(`/embed/calendar?view=month#${embedTokens.read}`);
  const title = page.getByTestId("widget-title");
  await expect(page.getByTestId("widget-event").first()).toBeVisible();
  const month = await title.innerText();
  await page.getByTestId("widget-next").click();
  await expect(title).not.toHaveText(month);

  await page
    .getByTestId("widget-event")
    .filter({ hasText: "Training" })
    .click();
  await expect(
    page.getByRole("heading", { level: 1, name: "Training" }),
  ).toBeFocused();
  await expect(page.getByText("Sports hall")).toBeVisible();
  await expectAccessible(page, "embedded event");
  await page.getByTestId("widget-back").click();
  await expect(title).not.toHaveText(month); // still the month they were in
});

test("visitors register for an event without leaving the frame", async ({
  page,
}) => {
  await startSignedOut(page);
  await page.goto(`/embed/calendar?view=month&theme=dark#${embedTokens.read}`);
  await page.getByTestId("widget-next").click();
  await page
    .getByTestId("widget-event")
    .filter({ hasText: "Pottery workshop" })
    .click();
  await expect(page.getByTestId("widget-registration")).toBeVisible();
  await expectAccessible(page, "embedded event with registration");
  await page.getByTestId("widget-register").click();
  await expect(page.getByTestId("booking-form")).toBeVisible();
  await expect(page.locator("html")).toHaveClass(/dark/);
  await expectAccessible(page, "registration from the embedded calendar");
  await page.getByTestId("booking-to-calendar").click();
  await expect(
    page.getByRole("heading", { level: 1, name: "Pottery workshop" }),
  ).toBeFocused();
});

test("a narrow frame starts with the agenda and never scrolls sideways", async ({
  page,
}) => {
  await page.setViewportSize({ width: 340, height: 700 });
  await page.goto(`/embed/calendar?lang=de&theme=dark#${embedTokens.busy}`);
  await expect(page.getByTestId("widget-view-agenda")).toHaveAttribute(
    "aria-checked",
    "true",
  );
  await expect(page.getByTestId("busy-event").first()).toBeVisible();
  await expect(page.locator("html")).toHaveClass(/dark/);
  await expect(page.getByText("Training")).toHaveCount(0);
  expect(
    await page.evaluate(() => document.documentElement.scrollWidth),
  ).toBeLessThanOrEqual(340);
});

test("a manager gets the code for a website", async ({ page }) => {
  await page.goto(`/calendars/${calendars.lions}/settings`);
  await page.getByTestId("share-link-create").click();
  await page.getByTestId("share-link-embed").getByRole("checkbox").click();
  await page.getByTestId("share-link-submit").click();
  await expect(page.getByTestId("embed-script")).toContainText(
    '<scal-calendar calendar="',
  );
  await page.getByTestId("embed-builder").selectOption("wix");
  await expect(page.getByTestId("embed-wix-url")).toContainText(
    "/embed.js#calendar=",
  );
  await expectAccessible(page, "website code");
  await page.getByTestId("share-link-done").click();
  await expect(page.getByTestId("share-links-list")).toContainText(
    "on a website",
  );
});
