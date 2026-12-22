import { expect, test } from "@playwright/test";
import { expectAccessible } from "../support/a11y";

/** Personal data export against the stateful mocks (frontend/packages/api-client/src/mocks/dataExport.ts). */
test("requests a data export and gets a download link", async ({ page }) => {
  await page.goto("/settings/profile");
  await page.getByTestId("data-export-request").click();
  await expect(page.getByTestId("data-export-pending")).toBeVisible();
  await expect(page.getByTestId("data-export-download")).toHaveAttribute(
    "href",
    "/api/v1/me/export/download",
    { timeout: 10_000 },
  );
  await expectAccessible(page, "data export ready");
});
