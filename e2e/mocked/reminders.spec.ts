import { expect, test } from "@playwright/test";
import { expectAccessible } from "../support/a11y";

/** My reminders in the event dialog, against the MSW mocks (api-client/src/mocks/reminders.ts). */
test("adds and removes reminders of an event", async ({ page }) => {
  await page.goto("/calendar?view=week&date=2026-11-02");
  await page
    .getByTestId("calendar-event")
    .filter({ hasText: "Training" })
    .first()
    .click();
  const reminders = page.getByTestId("event-reminders");

  await reminders.getByTestId("reminder-add").click();
  await page.getByRole("option", { name: "1 hour before" }).click();
  await expect(reminders.getByTestId("reminder-60")).toBeVisible();

  await reminders.getByTestId("reminder-add").click();
  await expect(page.getByRole("option", { name: "1 hour before" })).toHaveCount(
    0,
  );
  await page.getByRole("option", { name: "10 minutes before" }).click();
  await expect(reminders.getByRole("listitem")).toHaveText([
    "10 minutes before",
    "1 hour before",
  ]);
  await expectAccessible(page, "event reminders");

  await reminders
    .getByRole("button", { name: "Remove: 10 minutes before" })
    .click();
  await expect(reminders.getByRole("listitem")).toHaveText(["1 hour before"]);
});
