import { expect, test, type Page } from "@playwright/test";
import { expectAccessible } from "../support/a11y";
import { groups, mock } from "./fixtures";

/**
 * Attendees against the MSW mocks (frontend/packages/api-client/src/mocks/attendees.ts): the mock
 * user is invited to "Training" (2 Nov 2026) and may invite people from FC Lions.
 */
async function openTraining(page: Page) {
  await page.goto("/calendar?view=week&date=2026-11-02");
  await page
    .getByTestId("calendar-event")
    .filter({ hasText: "Training" })
    .first()
    .click();
  return page.getByTestId("event-attendees");
}

test("answers an invitation and changes the answer", async ({ page }) => {
  const attendees = await openTraining(page);
  const me = attendees.getByTestId(`attendee-${mock.userId}`);
  await expect(me).toContainText("No answer yet");
  await attendees.getByTestId("rsvp-accepted").click();
  await expect(me).toContainText("Accepted");
  await expect(attendees.getByTestId("rsvp-accepted")).toHaveAttribute(
    "aria-pressed",
    "true",
  );
  await attendees.getByTestId("rsvp-declined").click();
  await expect(me).toContainText("Declined");
  await expectAccessible(page, "event attendees");
});

test("invites and removes people, and explains a refused invitation", async ({
  page,
}) => {
  const attendees = await openTraining(page);
  await attendees.getByTestId("attendees-open").click();

  await attendees.getByTestId("attendee-person").click();
  await page.getByRole("option", { name: "Olga" }).click();
  await attendees.getByTestId("attendee-invite").click();
  await expect(attendees.getByTestId("form-error")).toContainText(
    "only calendar managers may share",
  );

  await attendees.getByTestId("attendee-person").click();
  await page.getByRole("option", { name: "Max" }).click();
  await attendees
    .getByRole("checkbox", { name: "Attendance is optional" })
    .click();
  await attendees.getByTestId("attendee-invite").click();
  const max = attendees.getByTestId(`attendee-${groups.max}`);
  await expect(max).toContainText("(optional)");
  await expect(attendees.getByTestId("form-error")).toHaveCount(0);
  await expectAccessible(page, "inviting attendees");

  await attendees.getByRole("button", { name: "Remove Max" }).click();
  await expect(max).toHaveCount(0);
});
