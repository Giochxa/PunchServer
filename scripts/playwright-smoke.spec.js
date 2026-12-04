const { test, expect } = require("@playwright/test");

const personalId = process.env.PUNCHSERVER_PERSONAL_ID;
const password = process.env.PUNCHSERVER_PASSWORD;

const protectedPages = [
  { name: "Dashboard", path: "/", text: /Dashboard|დაფა|My Status/i },
  { name: "Calendar", path: "/Home/Calendar", text: /Calendar|კალენდარი/i },
  { name: "Reports", path: "/Reports/MonthlyPunchReport", text: /Report|რეპორტი|Monthly Punch Report/i },
  { name: "Settings", path: "/Settings", text: /Settings|პარამეტრები/i },
];

const privilegedPages = [
  { name: "Variance", path: "/Variance", text: /Variance|ვარიაცია/i },
  { name: "Hour Adjustments", path: "/HourAdjustments", text: /Hour Adjustment|საათების კორექტირება/i },
  { name: "Charts", path: "/Charts", text: /Charts|დიაგრამა/i },
  { name: "System Health", path: "/Settings?activeTab=systemhealth", text: /System health|სისტემის/i },
  { name: "Communications", path: "/Settings?activeTab=communications", text: /Communications|კომუნიკაცია/i },
];

test.beforeEach(async ({ page }) => {
  test.skip(!personalId || !password, "Set PUNCHSERVER_PERSONAL_ID and PUNCHSERVER_PASSWORD before running login smoke tests.");

  await page.goto("/Account/Login", { waitUntil: "domcontentloaded" });
  await expect(page.locator("body")).not.toContainText("An unhandled exception occurred");

  await page.locator("input[name='PersonalId']").fill(personalId);
  await page.locator("input[name='Password']").fill(password);

  const rememberMe = page.locator("input[type='checkbox'][name='RememberMe']");
  if (await rememberMe.count()) {
    await rememberMe.check();
  }

  await Promise.all([
    page.waitForURL((url) => !url.pathname.toLowerCase().includes("/account/login"), { timeout: 15_000 }),
    page.locator("button[type='submit']").click(),
  ]);

  await expect(page.locator("body")).not.toContainText("Incorrect password");
  await expect(page.locator("body")).not.toContainText("არასწორი");
});

for (const pageInfo of protectedPages) {
  test(`${pageInfo.name} opens after login`, async ({ page }) => {
    await openAndCheck(page, pageInfo);
  });
}

for (const pageInfo of privilegedPages) {
  test(`${pageInfo.name} opens or redirects safely`, async ({ page }) => {
    const response = await page.goto(pageInfo.path, { waitUntil: "domcontentloaded" });
    expect(response, `${pageInfo.name} response`).not.toBeNull();
    expect(response.status(), `${pageInfo.name} status`).toBeLessThan(500);
    await assertNoServerError(page);

    const currentPath = new URL(page.url()).pathname.toLowerCase();
    if (currentPath.includes("/account/login")) {
      throw new Error(`${pageInfo.name} redirected to login after successful login. Check auth/session cookies.`);
    }

    if (response.status() !== 403) {
      await expect(page.locator("body")).toContainText(pageInfo.text);
    }
  });
}

test("Dashboard main controls are clickable", async ({ page }) => {
  await openAndCheck(page, protectedPages[0]);

  const monthButtons = page.locator("a,button").filter({ hasText: /^<|>$/ });
  if (await monthButtons.count()) {
    await monthButtons.first().click();
    await assertNoServerError(page);
  }
});

test("Calendar filter and legend controls do not throw", async ({ page }) => {
  await openAndCheck(page, protectedPages[1]);

  const filterButton = page.locator("button, input[type='submit']").filter({ hasText: /Filter|ფილტრი/i }).first();
  if (await filterButton.count()) {
    await filterButton.click();
    await page.waitForLoadState("domcontentloaded");
    await assertNoServerError(page);
  }

  const legendButton = page.locator("button, a").filter({ hasText: /Legend|ლეგენდა/i }).first();
  if (await legendButton.count()) {
    await legendButton.click();
    await assertNoServerError(page);
  }
});

test("Salary Export tab and export button are present for privileged users", async ({ page }) => {
  await openAndCheck(page, protectedPages[2]);

  const salaryTab = page.locator("a").filter({ hasText: /Salary Export/i }).first();
  if (!(await salaryTab.count())) {
    test.skip(true, "Current user does not see Salary Export.");
  }

  await salaryTab.click();
  await page.waitForLoadState("domcontentloaded");
  await assertNoServerError(page);
  await expect(page.locator("#salaryExportBtn")).toHaveCount(1);
});

async function openAndCheck(page, pageInfo) {
  const response = await page.goto(pageInfo.path, { waitUntil: "domcontentloaded" });
  expect(response, `${pageInfo.name} response`).not.toBeNull();
  expect(response.status(), `${pageInfo.name} status`).toBeLessThan(500);
  await assertNoServerError(page);
  await expect(page.locator("body")).toContainText(pageInfo.text);
}

async function assertNoServerError(page) {
  const body = page.locator("body");
  await expect(body).not.toContainText("An unhandled exception occurred");
  await expect(body).not.toContainText("NullReferenceException");
  await expect(body).not.toContainText("InvalidOperationException");
}
