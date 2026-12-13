import { expect, test } from '@playwright/test';
import { controls, emailAddress, enterEmail, verify } from './account';
import { record, useSyntheticMicrophone } from './recording';

// Email codes and cookies stay in memory, including on assertion failures.
test.use({ trace: 'off', screenshot: 'off', video: 'off' });

test('standalone keyboard sign-in survives a fresh browser context and backend restart', async ({
  page,
  request,
  browser,
}) => {
  const email = emailAddress();
  await page.goto('/');
  const login = page.getByRole('button', { name: 'Zaloguj się', exact: true });
  await expect(login).toBeEnabled();
  const loginPosition = await login.boundingBox();
  const homeHeading = await page.getByRole('heading', { name: 'ColoringApp' }).boundingBox();
  expect(loginPosition!.y).toBeLessThan(homeHeading!.y);
  expect(loginPosition!.x + loginPosition!.width / 2).toBeGreaterThan(
    page.viewportSize()!.width / 2,
  );
  await page.keyboard.press('Tab');
  await expect(login).toBeFocused();
  await login.press('Enter');
  await expect(page).toHaveURL(/\/login$/);
  await expect(page.getByRole('heading', { name: 'ColoringApp' })).toBeHidden();
  await expect(page.getByRole('button', { name: 'Nagraj pomysł' })).toBeHidden();
  await enterEmail(page, email);
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  await verify(page, request);
  await expect(page).toHaveURL(/\/$/);
  const accountCookie = (await page.context().cookies()).find(
    ({ name }) => name === 'coloring_account',
  );
  expect(
    Boolean(accountCookie?.secure && accountCookie.httpOnly && accountCookie.sameSite === 'Strict'),
  ).toBe(true);

  expect((await request.post(`${controls}/restart`)).ok()).toBe(true);
  const reopened = await browser.newContext({ storageState: await page.context().storageState() });
  try {
    const home = await reopened.newPage();
    await home.goto('http://localhost:4201');
    await expect
      .poll(async () =>
        (await home.getByRole('region', { name: 'Konto' }).textContent())?.includes(email),
      )
      .toBe(true);
    await home.getByRole('button', { name: 'Wyloguj się' }).click();
    await expect(home.getByRole('button', { name: 'Zaloguj się', exact: true })).toBeEnabled();
    await home.reload();
    await expect(home.getByRole('button', { name: 'Zaloguj się', exact: true })).toBeEnabled();
    await page.reload();
    await expect(login).toBeEnabled();
  } finally {
    await reopened.close();
  }
});

test('a direct login link opens the dedicated screen and can return home', async ({ page }) => {
  await page.goto('/login');
  await expect(page.getByRole('heading', { name: 'Zaloguj się przez e-mail' })).toBeVisible();
  await expect(page.getByLabel('Adres e-mail')).toBeFocused();
  await expect(page.getByRole('button', { name: 'Nagraj pomysł' })).toBeHidden();
  await page.getByRole('button', { name: 'Anuluj' }).click();
  await expect(page).toHaveURL(/\/$/);
  await expect(page.getByRole('button', { name: 'Nagraj pomysł' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Zaloguj się', exact: true })).toBeFocused();
});

test('save CTA retains the preview, retries an error and claims only the selected page', async ({
  page,
  request,
  browser,
}) => {
  await request.post(`${controls}/scenario/success`);
  await useSyntheticMicrophone(page);
  const other = await record(page);
  const preview = page.getByRole('img', { name: 'Wygenerowana kolorowanka' });
  await expect(preview).toHaveJSProperty('naturalWidth', 1024);
  const chosen = await record(page, true);
  await expect(preview).toHaveJSProperty('naturalWidth', 1024);
  const save = page.getByRole('button', { name: 'Zachowaj tę kolorowankę na swoim koncie' });
  await save.click();
  await expect(page.getByLabel('Adres e-mail')).toBeFocused();
  await expect(page).toHaveURL(/\/login$/);
  await expect(preview).toBeHidden();
  await page.goBack();
  await expect(page).toHaveURL(/\/$/);
  await expect(save).toBeFocused();
  await expect(preview).toHaveJSProperty('naturalWidth', 1024);
  await expect(page.getByLabel('Adres e-mail')).toHaveCount(0);
  await save.press('Enter');

  const guestCookie = (await page.context().cookies()).find(
    ({ name }) => name === 'coloring_guest',
  );
  const guest = await browser.newContext({ baseURL: 'http://localhost:4201' });
  try {
    await guest.addCookies([guestCookie!]);
    const imagePath = `/api/generations/${chosen}/image`;
    const imageBefore = await (await guest.request.get(imagePath)).body();
    const snapshot = async () =>
      (await (await request.get(`${controls}/jobs/${chosen}`)).json()) as { calls: string[] };
    const calls = (await snapshot()).calls;
    await page.route(
      '**/claim',
      (route) => route.fulfill({ status: 503, json: { code: 'claim_unavailable' } }),
      { times: 1 },
    );
    await enterEmail(page, emailAddress());
    await verify(page, request);
    const retry = page.getByRole('button', { name: 'Ponów zapis' });
    await expect(retry).toBeVisible();
    await expect(page).toHaveURL(/\/$/);
    await expect(preview).toBeVisible();
    await expect(page.getByText('Kolorowanka zapisana na Twoim koncie')).toHaveCount(0);
    await retry.click();
    await expect(page.getByText('Kolorowanka zapisana na Twoim koncie')).toBeVisible();
    expect((await snapshot()).calls).toEqual(calls);
    const ownedImage = await page.context().request.get(`${imagePath}?download=true`);
    expect(ownedImage.status()).toBe(200);
    expect((await ownedImage.body()).equals(imageBefore)).toBe(true);
    for (const suffix of ['', '/image', '/image?download=true']) {
      expect((await guest.request.get(`/api/generations/${chosen}${suffix}`)).status()).toBe(404);
    }
    expect((await guest.request.get(`/api/generations/${other}/image`)).status()).toBe(200);
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(
      true,
    );
    await page.getByRole('button', { name: 'Wyloguj się' }).click();
    await expect(preview).toHaveCount(0);
    await expect(page.getByRole('button', { name: 'Nagraj pomysł' })).toBeVisible();
  } finally {
    await guest.close();
  }
});

test('an expired account-owned job can be reopened after signing in again', async ({
  page,
  request,
}) => {
  await request.post(`${controls}/scenario/pause_image`);
  await useSyntheticMicrophone(page);
  const email = emailAddress();
  await page.goto('/');
  await page.getByRole('button', { name: 'Zaloguj się', exact: true }).click();
  await enterEmail(page, email);
  await verify(page, request);
  const id = await record(page, false, false);
  try {
    await expect(page.getByText('Tworzymy kolorowankę…')).toBeVisible();
    expect((await request.post(`${controls}/expire-account-sessions`)).ok()).toBe(true);
    const signIn = page.getByRole('button', { name: 'Zaloguj się ponownie' });
    await expect(signIn).toBeVisible();
    await expect(page.getByRole('button', { name: 'Wyloguj się' })).toHaveCount(0);
    expect((await request.post(`${controls}/allow-resend`)).ok()).toBe(true);
    await page.clock.setFixedTime(new Date(Date.now() + 61_000));
    await signIn.click();
    expect((await page.getByLabel('Adres e-mail').inputValue()) === email).toBe(true);
    await enterEmail(page, email);
    await verify(page, request);
    await expect(page.getByText('Tworzymy kolorowankę…')).toBeVisible();
    expect((await page.context().request.get(`/api/generations/${id}`)).status()).toBe(200);
  } finally {
    expect((await request.post(`${controls}/expire-lease/${id}`)).ok()).toBe(true);
    // Stop the paused provider before the next test submits a job.
    expect((await request.post(`${controls}/restart`)).ok()).toBe(true);
    await expect
      .poll(async () => {
        const job = await request.get(`${controls}/jobs/${id}`);
        return (await job.json()).status;
      })
      .toBe('Failed');
  }
});
