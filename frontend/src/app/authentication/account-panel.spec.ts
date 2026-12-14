import { Location } from '@angular/common';
import { provideLocationMocks } from '@angular/common/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { AccountPanel } from './account-panel';

const email = 'reader@example.test';
const id = '659fd410-3bf1-4fa2-b986-b2da3aa0248a';
const now = new Date('2026-12-13T10:00:00Z');

describe('Account panel', () => {
  let fixture: ComponentFixture<AccountPanel>;
  let http: HttpTestingController;
  const panel = () => fixture.nativeElement as HTMLElement;
  const click = (text: string) => {
    const button = [...panel().querySelectorAll('button')].find(
      (item) => item.textContent?.trim() === text,
    );
    expect(button).toBeDefined();
    button!.click();
    fixture.detectChanges();
  };
  const submit = () => {
    panel()
      .querySelector('form')!
      .dispatchEvent(new Event('submit', { cancelable: true }));
    fixture.detectChanges();
  };
  const field = () => panel().querySelector('input')!;
  const enter = (value: string) => {
    field().value = value;
    field().dispatchEvent(new Event('input'));
  };
  const deliver = () =>
    http.expectOne('/api/auth/challenges').flush({
      challengeId: id,
      expiresAt: new Date(now.getTime() + 600_000).toISOString(),
      resendAt: new Date(now.getTime() + 60_000).toISOString(),
    });

  beforeEach(() => {
    vi.useFakeTimers();
    vi.setSystemTime(now);
    TestBed.configureTestingModule({
      imports: [AccountPanel],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideLocationMocks()],
    });
    fixture = TestBed.createComponent(AccountPanel);
    http = TestBed.inject(HttpTestingController);
    fixture.detectChanges();
  });

  afterEach(() => {
    fixture.destroy();
    http.verify();
    vi.useRealTimers();
  });

  it('restores a session and requests logout, then removes the verified address', () => {
    http.expectOne('/api/auth/session').flush({ authenticated: true, email });
    fixture.detectChanges();
    expect(panel().textContent).toContain(email);
    click('Wyloguj się');
    http.expectOne('/api/auth/logout').flush(null);
    fixture.detectChanges();
    expect(panel().textContent).not.toContain(email);
    expect(panel().textContent).toContain('Zaloguj się');
  });

  it('rejects an incomplete email domain before asking the API for a code', () => {
    http.expectOne('/api/auth/session').flush({ authenticated: false });
    fixture.detectChanges();
    click('Zaloguj się');

    enter('bukon@szukon');
    submit();
    http.expectNone('/api/auth/challenges');
    const error = panel().querySelector('[role=alert]');
    expect(error?.textContent).toContain('Wpisz poprawny adres e-mail.');
    expect(field().nextElementSibling).toBe(error);
    expect(field().getAttribute('aria-describedby')).toBe(error?.id);

    enter(email);
    submit();
    deliver();
  });

  it('preserves a leading zero and passes the selected save intent through verification', () => {
    http.expectOne('/api/auth/session').flush({ authenticated: false });
    const onVerified = vi.fn();
    fixture.componentInstance.verified.subscribe(onVerified);
    fixture.componentInstance.show(id);
    fixture.detectChanges();
    enter(`  ${email}  `);
    submit();
    const issuance = http.expectOne('/api/auth/challenges');
    expect(issuance.request.body.email).toBe(email);
    issuance.flush({
      challengeId: id,
      expiresAt: new Date(now.getTime() + 600_000).toISOString(),
      resendAt: new Date(now.getTime() + 60_000).toISOString(),
    });
    fixture.detectChanges();
    expect(field().inputMode).toBe('numeric');
    expect(field().autocomplete).toBe('off');
    enter('000123');
    submit();
    const verification = http.expectOne('/api/auth/verify');
    expect(verification.request.body.code.startsWith('0')).toBe(true);
    verification.flush({ email });
    fixture.detectChanges();
    expect(onVerified).toHaveBeenCalledWith({ email, saveId: id });
  });

  it('announces exhausted attempts and enables resend at the cooldown boundary', () => {
    http.expectOne('/api/auth/session').flush({ authenticated: false });
    fixture.detectChanges();
    click('Zaloguj się');
    enter(email);
    submit();
    deliver();
    fixture.detectChanges();
    enter('123456');
    submit();
    http
      .expectOne('/api/auth/verify')
      .flush({ code: 'attempts_exhausted' }, { status: 400, statusText: 'Bad Request' });
    fixture.detectChanges();
    const error = panel().querySelector('[role=alert]');
    expect(error?.textContent).toContain('Wykorzystano wszystkie próby');
    expect(field().nextElementSibling).toBe(error);
    expect(field().getAttribute('aria-describedby')).toBe(error?.id);
    expect(panel().querySelector('button[type=submit]')?.hasAttribute('disabled')).toBe(true);
    vi.advanceTimersByTime(59_000);
    fixture.detectChanges();
    expect(panel().textContent).toContain('Wyślij kod ponownie (1 s)');
    vi.advanceTimersByTime(1000);
    fixture.detectChanges();
    click('Wyślij kod ponownie');
    deliver();
    fixture.detectChanges();
    expect(field().value).toBe('');
    expect(panel().querySelector('button[type=submit]')?.hasAttribute('disabled')).toBe(false);
  });

  it('uses the server clock for resend when the browser clock is ahead', () => {
    vi.setSystemTime(new Date(now.getTime() + 120_000));
    http.expectOne('/api/auth/session').flush({ authenticated: false });
    fixture.detectChanges();
    click('Zaloguj się');
    enter(email);
    submit();
    http.expectOne('/api/auth/challenges').flush(
      {
        challengeId: id,
        expiresAt: new Date(now.getTime() + 600_000).toISOString(),
        resendAt: new Date(now.getTime() + 60_000).toISOString(),
      },
      { headers: { Date: now.toUTCString() } },
    );
    fixture.detectChanges();
    expect(panel().textContent).toContain('Wyślij kod ponownie (60 s)');
    vi.advanceTimersByTime(60_000);
    fixture.detectChanges();
    click('Wyślij kod ponownie');
    deliver();
  });

  it('closes the login screen and cancels pending delivery when the browser goes back', () => {
    http.expectOne('/api/auth/session').flush({ authenticated: false });
    fixture.componentInstance.show(id);
    fixture.detectChanges();
    const location = TestBed.inject(Location);
    expect(location.path()).toBe('/login');
    enter(email);
    submit();
    const issuance = http.expectOne('/api/auth/challenges');
    location.back();
    fixture.detectChanges();
    expect(issuance.cancelled).toBe(true);
    expect(fixture.componentInstance.loginVisible()).toBe(false);
    expect(panel().querySelector('form')).toBeNull();
  });

  it('cancels the save intent without claiming after later standalone sign-in', () => {
    http.expectOne('/api/auth/session').flush({ authenticated: false });
    const onVerified = vi.fn();
    fixture.componentInstance.verified.subscribe(onVerified);
    fixture.componentInstance.show(id);
    fixture.detectChanges();
    click('Anuluj');
    click('Zaloguj się');
    enter(email);
    submit();
    deliver();
    fixture.detectChanges();
    enter('123456');
    submit();
    http.expectOne('/api/auth/verify').flush({ email });
    expect(onVerified).toHaveBeenCalledWith({ email, saveId: null });
    http.expectNone(`/api/generations/${id}/claim`);
  });
});
