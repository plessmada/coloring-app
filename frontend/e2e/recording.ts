import { expect, Page } from '@playwright/test';

export async function useSyntheticMicrophone(page: Page): Promise<void> {
  // Record a deterministic, audible stream with Chromium's real MediaRecorder.
  await page.addInitScript(() => {
    const mediaDevices = navigator.mediaDevices;
    mediaDevices.getUserMedia = async () => {
      const audio = new AudioContext();
      await audio.resume();
      const destination = audio.createMediaStreamDestination();
      const tone = audio.createOscillator();
      tone.frequency.value = 550;
      tone.connect(destination);
      tone.start();
      const track = destination.stream.getAudioTracks()[0];
      const stop = track.stop.bind(track);
      track.stop = () => {
        stop();
        tone.stop();
        void audio.close();
        document.documentElement.dataset['microphoneReleased'] = 'true';
      };
      return destination.stream;
    };
  });
}

export async function record(page: Page, next = false, navigate = true): Promise<string> {
  let submissions = 0;
  const count = (request: import('@playwright/test').Request) => {
    if (new URL(request.url()).pathname === '/api/generations' && request.method() === 'POST') {
      submissions++;
    }
  };
  page.on('request', count);
  try {
    const start = page.getByRole('button', {
      name: next ? 'Nagraj kolejny pomysł' : 'Nagraj pomysł',
    });
    if (!next) {
      if (navigate) await page.goto('/');
      await expect(start).toBeVisible();
      if (navigate) {
        const account = page.getByRole('button', { name: 'Zaloguj się', exact: true });
        await expect(account).toBeEnabled();
        await page.keyboard.press('Tab');
        await expect(account).toBeFocused();
        await page.keyboard.press('Tab');
      } else {
        await start.focus();
      }
      await expect(start).toBeFocused();
      await page.keyboard.press('Enter');
    } else {
      await start.click();
    }
    const stop = page.getByRole('button', { name: 'Zatrzymaj nagrywanie' });
    await expect(stop).toBeFocused();
    await expect(page.getByText('1 / 60 s')).toBeVisible();
    const accepted = page.waitForResponse(
      (response) =>
        new URL(response.url()).pathname === '/api/generations' &&
        response.request().method() === 'POST',
    );
    await page.keyboard.press('Enter');
    await page.keyboard.press('Enter');
    const response = await accepted;
    expect(response.status()).toBe(202);
    expect(submissions).toBe(1);
    await expect(page.locator('html')).toHaveAttribute('data-microphone-released', 'true');
    const result = (await response.json()) as { id: string; status: string };
    expect(result.status).toBe('Pending');
    expect(response.headers()['location']).toBe(`/api/generations/${result.id}`);
    return result.id;
  } finally {
    page.off('request', count);
  }
}
