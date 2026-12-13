import { randomUUID } from 'node:crypto';
import { APIRequestContext, expect, Page } from '@playwright/test';

export const controls = 'http://127.0.0.1:5215';
export const emailAddress = () => `browser-${randomUUID()}@example.test`;

export async function enterEmail(page: Page, email: string): Promise<void> {
  const field = page.getByLabel('Adres e-mail');
  await expect(field).toBeFocused();
  await field.fill(email);
  const challenge = page.waitForResponse('/api/auth/challenges');
  await field.press('Enter');
  expect((await challenge).status()).toBe(202);
  await expect(page.getByLabel('Kod logowania')).toBeFocused();
  await expect(page.getByRole('button', { name: /Wyślij kod ponownie/ })).toBeDisabled();
}

export async function verify(page: Page, request: APIRequestContext): Promise<void> {
  const delivered = await request.post(`${controls}/mail/latest`);
  expect(delivered.ok()).toBe(true);
  const { code } = (await delivered.json()) as { code: string };
  const field = page.getByLabel('Kod logowania');
  await field.evaluate((input: HTMLInputElement, value) => {
    input.value = value;
  }, code);
  const verified = page.waitForResponse('/api/auth/verify');
  await field.press('Enter');
  expect((await verified).status()).toBe(200);
  await expect(page.getByRole('button', { name: 'Wyloguj się' })).toBeEnabled();
}
