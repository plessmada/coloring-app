import { readFile } from 'node:fs/promises';
import { APIRequestContext, expect, Page, test } from '@playwright/test';
import { controls, emailAddress, enterEmail, verify } from './account';
import { record, useSyntheticMicrophone } from './recording';

const history = '/api/generations/history';
const transcript = 'Smok buduje wieżę z kolorowych klocków. <b>To część opisu.</b>';
const historyButton = (page: Page) => page.getByRole('button', { name: 'Moje kolorowanki' });
const login = (page: Page) => page.getByRole('button', { name: 'Zaloguj się', exact: true });
const cards = (page: Page) => page.getByRole('button', { name: /Otwórz kolorowankę/ });
const preview = (page: Page) => page.getByRole('img', { name: 'Zapisana kolorowanka' });
const logout = (page: Page) => page.getByRole('button', { name: 'Wyloguj się' });

test.use({ trace: 'off', screenshot: 'off', video: 'off' });

async function seed(
  request: APIRequestContext,
  email: string,
  count: number,
  withMissingImage = false,
): Promise<string[]> {
  const response = await request.post(`${controls}/history/seed/${count}`, {
    data: { email, transcript, withMissingImage },
  });
  expect(response.ok()).toBe(true);
  return response.json() as Promise<string[]>;
}

async function signIn(page: Page, request: APIRequestContext, email: string): Promise<void> {
  await login(page).click();
  await enterEmail(page, email);
  await verify(page, request);
}

test('direct access offers sign-in, allows cancellation and loads an empty collection after verification', async ({
  page,
  request,
}) => {
  let listRequests = 0;
  page.on('request', (pending) => {
    if (new URL(pending.url()).pathname === history) listRequests++;
  });
  await page.goto('/history');
  await expect(login(page)).toBeVisible();
  expect(listRequests).toBe(0);
  await login(page).click();
  await page.getByRole('button', { name: 'Anuluj' }).click();
  await expect(page).toHaveURL(/\/$/);
  await expect(page.getByRole('button', { name: 'Nagraj pomysł' })).toBeVisible();
  await page.goto('/history');
  await signIn(page, request, emailAddress());
  await expect(page).toHaveURL(/\/history$/);
  await expect(page.getByRole('heading', { name: 'Moje kolorowanki 0' })).toBeVisible();
  await expect(page.getByText('Nie masz jeszcze zapisanych kolorowanek.')).toBeVisible();
  await logout(page).click();
  await expect(page).toHaveURL(/\/$/);
});

test('restores a paginated gallery, retries failures, downloads original PNG and prints one A4 page', async ({
  page,
  request,
}) => {
  const email = emailAddress();
  await page.goto('/');
  await signIn(page, request, email);
  const ids = await seed(request, email, 25, true);

  let originals = 0;
  page.on('request', (pending) => {
    if (new URL(pending.url()).pathname.endsWith('/image')) originals++;
  });
  await page.route(
    `**${history}`,
    (route) => route.fulfill({ status: 503, json: { code: 'history_unavailable' } }),
    { times: 1 },
  );
  await historyButton(page).press('Enter');
  await expect(page.getByRole('alert')).toHaveText('Nie udało się wczytać kolorowanek.');
  await expect(page.getByRole('heading', { name: 'Moje kolorowanki' })).toBeFocused();
  await expect(page.getByText('Nie masz jeszcze zapisanych kolorowanek.')).toHaveCount(0);
  await page.getByRole('button', { name: 'Spróbuj ponownie' }).click();
  await expect(page.getByRole('heading', { name: 'Moje kolorowanki 25' })).toBeVisible();
  await expect(cards(page)).toHaveCount(12);
  await expect(page.getByText('Wyświetlono 12 z 25')).toBeVisible();
  await expect(page.getByText('Miniatura niedostępna')).toBeVisible();
  expect(originals).toBe(0);
  await expect(page.locator('.thumbnail[loading=lazy]').first()).toHaveJSProperty(
    'naturalWidth',
    256,
  );
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);

  await cards(page).first().click();
  await expect(page.getByRole('alert')).toHaveText('Zapisany obraz kolorowanki jest niedostępny.');
  await expect(page.getByRole('button', { name: 'Pobierz PNG' })).toBeDisabled();
  await expect(page.getByRole('button', { name: 'Drukuj' })).toBeDisabled();
  await page.getByRole('button', { name: 'Wróć do historii' }).click();
  await expect(cards(page).first()).toBeFocused();

  await page.route(
    `**${history}?cursor=*`,
    (route) => route.fulfill({ status: 503, json: { code: 'history_unavailable' } }),
    { times: 1 },
  );
  const more = page.getByRole('button', { name: 'Pokaż więcej' });
  await more.click();
  await expect(page.getByRole('alert')).toHaveText('Nie udało się wczytać kolorowanek.');
  await expect(page.getByText('Wyświetlono 12 z 25')).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Moje kolorowanki 25' })).toBeVisible();
  await page.getByRole('button', { name: 'Spróbuj ponownie' }).click();
  await expect(page.getByText('Wyświetlono 24 z 25')).toBeVisible();
  await more.click();
  await expect(page.getByText('Wyświetlono 25 z 25')).toBeVisible();
  await expect(more).toHaveCount(0);
  expect(await cards(page).count()).toBe(25);

  const last = cards(page).last();
  await last.scrollIntoViewIfNeeded();
  const scrollY = await page.evaluate(() => window.scrollY);
  await last.press('Enter');
  await expect(page.getByRole('heading', { name: 'Podgląd kolorowanki' })).toBeFocused();
  await expect(preview(page)).toHaveJSProperty('naturalWidth', 1024);
  await expect(page.locator('.description')).toHaveText(`${transcript} 25`);
  const download = page.getByRole('button', { name: 'Pobierz PNG' });
  await page.route('**/image?download=true', (route) => route.fulfill({ status: 503 }), {
    times: 1,
  });
  await download.click();
  await expect(page.getByRole('alert')).toHaveText('Nie udało się pobrać pliku. Spróbuj ponownie.');
  const downloaded = page.waitForEvent('download');
  await download.click();
  const file = await downloaded;
  const original = await page.request.get(`/api/generations/${ids.at(-1)}/image`);
  expect((await readFile((await file.path())!)).equals(await original.body())).toBe(true);

  await page.evaluate(() => {
    window.print = () => {
      document.documentElement.dataset['printOpened'] = 'true';
    };
  });
  await page.route(`**/generations/${ids.at(-1)}`, (route) => route.fulfill({ status: 503 }), {
    times: 1,
  });
  const print = page.getByRole('button', { name: 'Drukuj' });
  await print.click();
  await expect(page.getByRole('alert')).toHaveText(
    'Nie udało się przygotować wydruku. Spróbuj ponownie.',
  );
  await print.click();
  await expect(page.locator('html')).toHaveAttribute('data-print-opened', 'true');
  await expectPortraitPrint(page);

  await page.goBack();
  await expect(last).toBeFocused();
  await expect.poll(() => page.evaluate(() => window.scrollY)).toBeCloseTo(scrollY, 0);
  await expect(page.getByText('Wyświetlono 25 z 25')).toBeVisible();
  await page.goForward();
  await expect(preview(page)).toHaveJSProperty('naturalWidth', 1024);
  await page.getByRole('button', { name: 'Wróć do historii' }).click();
  await expect(last).toBeFocused();
  await page.getByRole('button', { name: 'Wróć do tworzenia' }).click();
  await expect(historyButton(page)).toBeFocused();

  await historyButton(page).click();
  await expect(page.getByText('Wyświetlono 12 z 25')).toBeVisible();
  await seed(request, email, 1);
  await more.click();
  await expect(page.getByText('Wyświetlono 24 z 26')).toBeVisible();
  await more.click();
  await expect(page.getByText('Wyświetlono 25 z 26')).toBeVisible();
  await page.getByRole('button', { name: 'Odśwież historię' }).click();
  await expect(page.getByText('Wyświetlono 12 z 26')).toBeVisible();
});

test('keeps the home result and reopens claimed and signed-in coloring pages without provider calls', async ({
  page,
  request,
}) => {
  const email = emailAddress();
  await request.post(`${controls}/scenario/success`);
  await useSyntheticMicrophone(page);
  const claimed = await record(page);
  const save = page.getByRole('button', { name: 'Zachowaj tę kolorowankę na swoim koncie' });
  const homeImage = page.getByRole('img', { name: 'Wygenerowana kolorowanka' });
  await expect(save).toBeVisible();
  await signIn(page, request, email);
  await historyButton(page).click();
  await expect(page.getByRole('heading', { name: 'Moje kolorowanki 0' })).toBeVisible();
  await page.goBack();
  await expect(homeImage).toBeVisible();
  await expect(save).toBeVisible();
  await save.click();
  await expect(page.getByText('Kolorowanka zapisana na Twoim koncie')).toBeVisible();

  await page.getByRole('button', { name: 'Nagraj kolejny pomysł' }).click();
  await expect(historyButton(page)).toBeDisabled();
  await page.getByRole('button', { name: 'Anuluj' }).click();
  await expect(homeImage).toBeVisible();
  const accountOwned = await record(page, true);
  await expect(historyButton(page)).toBeDisabled();
  await expect(homeImage).toHaveAttribute('src', `/api/generations/${accountOwned}/image`);
  await expect(homeImage).toHaveJSProperty('naturalWidth', 1024);
  const job = async (id: string) =>
    (await (await request.get(`${controls}/jobs/${id}`)).json()) as {
      calls: string[];
    };
  const calls = await Promise.all([job(claimed), job(accountOwned)]);
  await historyButton(page).click();
  await expect(page.getByText('Wyświetlono 2 z 2')).toBeVisible();
  await cards(page).last().click();
  await expect(preview(page)).toHaveJSProperty('naturalWidth', 1024);
  await expect(homeImage).toBeHidden();
  await expectPortraitPrint(page);

  await logout(page).click();
  await expect(page).toHaveURL(/\/$/);
  await expect(homeImage).toHaveCount(0);
  await page.goBack();
  await expect(login(page)).toBeVisible();
  await expect(page.locator('.card')).toHaveCount(0);
  expect((await request.post(`${controls}/allow-resend`)).ok()).toBe(true);
  await page.clock.setFixedTime(new Date(Date.now() + 61_000));
  await signIn(page, request, email);
  await expect(page.getByText('Wyświetlono 2 z 2')).toBeVisible();
  expect(await Promise.all([job(claimed), job(accountOwned)])).toEqual(calls);
});

test('drops a late page during account changes and clears an expired preview', async ({
  page,
  request,
  context,
}) => {
  const first = emailAddress();
  await page.goto('/');
  await signIn(page, request, first);
  await seed(request, first, 13);
  await historyButton(page).click();
  await expect(cards(page)).toHaveCount(12);
  let fetched = false;
  let released = false;
  let release!: () => void;
  const hold = new Promise<void>((resolve) => {
    release = resolve;
  });
  await page.route(`**${history}?cursor=*`, async (route) => {
    const response = await route.fetch();
    expect(response.ok()).toBe(true);
    fetched = true;
    await hold;
    await route.fulfill({ response }).catch(() => undefined);
    released = true;
  });
  await page.getByRole('button', { name: 'Pokaż więcej' }).click();
  await expect.poll(() => fetched).toBe(true);
  const second = emailAddress();
  const otherTab = await context.newPage();
  try {
    await otherTab.goto('/');
    await logout(otherTab).click();
    await expect(login(page)).toBeVisible();
    await expect(page.locator('.card')).toHaveCount(0);
    await signIn(otherTab, request, second);
    await expect(page.getByText('Nie masz jeszcze zapisanych kolorowanek.')).toBeVisible();
  } finally {
    release();
    await expect.poll(() => released).toBe(true);
    await otherTab.close();
  }
  await expect(page.locator('.card')).toHaveCount(0);
  await seed(request, second, 1);
  await page.reload();
  await cards(page).first().click();
  await expect(preview(page)).toHaveJSProperty('naturalWidth', 1024);
  expect((await request.post(`${controls}/expire-account-sessions`)).ok()).toBe(true);
  await page.getByRole('button', { name: 'Drukuj' }).click();
  await expect(login(page)).toBeVisible();
  await expect(page.locator('.card, .description, .preview img')).toHaveCount(0);
  await page.goBack();
  await expect(login(page)).toBeVisible();
  await expect(page.locator('.card, .description')).toHaveCount(0);
});

async function expectPortraitPrint(page: Page): Promise<void> {
  await page.emulateMedia({ media: 'print' });
  await expect(page.getByRole('heading')).toHaveCount(0);
  await expect(page.getByRole('button')).toHaveCount(0);
  await expect(page.getByRole('img')).toHaveCount(1);
  await expect(preview(page)).toBeVisible();
  const source = (await page.pdf({ preferCSSPageSize: true, displayHeaderFooter: true })).toString(
    'latin1',
  );
  expect(source.match(/\/Type \/Page\b/g)).toHaveLength(1);
  expect(source).not.toMatch(/\/Type \/Font\b/);
  const [, width, height] =
    /\/MediaBox\s*\[0 0 (\d+(?:\.\d+)?) (\d+(?:\.\d+)?)\]/.exec(source) ?? [];
  expect(Number(width)).toBeCloseTo(595, 0);
  expect(Number(height)).toBeCloseTo(842, 0);
  await page.emulateMedia({ media: 'screen' });
}
