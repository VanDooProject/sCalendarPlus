import { expect, test } from "@playwright/test";
import { calendars } from "./fixtures";

/** Subscriptions to external calendars against the MSW mock (frontend/packages/api-client/src/mocks/subscriptions.ts). */

test("subscribe to a calendar by its address, pause and remove it", async ({
  page,
}) => {
  await page.goto(`/calendars/${calendars.lions}/settings`);
  await page.getByRole("button", { name: "Subscribe to calendar" }).click();
  const dialog = page.getByRole("dialog", { name: "Subscribe to calendar" });
  await dialog
    .getByLabel("Calendar address")
    .fill("webcal://team.example.org/secret.ics");
  await dialog.getByRole("button", { name: "Check address" }).click();
  await expect(dialog.getByTestId("ics-subscription-preview")).toContainText(
    "3 new events",
  );
  await dialog.getByLabel("Name").fill("Team plan");
  await dialog.getByTestId("ics-subscription-interval").click();
  await page.getByRole("option", { name: "Every 6 hours" }).click();
  await dialog.getByRole("button", { name: "Subscribe" }).click();
  await expect(dialog).toBeHidden();

  const card = page.getByTestId("ics-subscriptions");
  await expect(card).toContainText("Team plan");
  await expect(card).toContainText(
    "team.example.org · Every 6 hours · 3 events",
  );
  await expect(card).not.toContainText("secret");

  await page.getByRole("button", { name: "Pause Team plan" }).click();
  await expect(card).toContainText("Paused");
  await page.getByRole("button", { name: "Remove Team plan" }).click();
  await page.getByTestId("ics-subscription-remove-submit").click();
  await expect(page.getByTestId("toast").last()).toContainText(
    "Team plan was removed.",
  );
  await expect(card).not.toContainText("Team plan");
});

test("an address that cannot be loaded is explained", async ({ page }) => {
  await page.goto(`/calendars/${calendars.lions}/settings`);
  await page.getByRole("button", { name: "Subscribe to calendar" }).click();
  await page
    .getByLabel("Calendar address")
    .fill("https://example.org/missing.ics");
  await page.getByRole("button", { name: "Check address" }).click();
  await expect(page.getByTestId("ics-subscription-dialog")).toContainText(
    "The calendar could not be loaded",
  );
});

test("readers and frozen calendars", async ({ page }) => {
  await page.goto(`/calendars/${calendars.frozen}/settings`);
  await expect(
    page.getByRole("button", { name: "Subscribe to calendar" }),
  ).toBeDisabled();
  await page.goto(`/calendars/${calendars.bookClub}/settings`);
  await expect(page.getByTestId("calendar-settings-title")).toBeVisible();
  await expect(page.getByTestId("ics-subscriptions")).toHaveCount(0);
});
