import { provideLocationMocks } from '@angular/common/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { App } from './app';

const ready = { status: 'ok', application: 'ColoringApp', database: 'ok' };

describe('Foundation screen', () => {
  let fixture: ComponentFixture<App>;
  let http: HttpTestingController;
  const text = () => (fixture.nativeElement as HTMLElement).textContent;
  const button = () =>
    (fixture.nativeElement as HTMLElement).querySelector<HTMLButtonElement>(
      '.readiness button, app-guest-generation button',
    );
  const fail = () =>
    http.expectOne('/api/health/ready').flush({}, { status: 503, statusText: 'Unavailable' });

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [App],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideLocationMocks()],
    });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(App);
    fixture.detectChanges();
    http.expectOne('/api/auth/session').flush({ authenticated: false });
  });

  afterEach(() => {
    http.verify();
    vi.useRealTimers();
  });

  it('shows the title and loading state while exactly one request is pending', () => {
    expect(text()).toContain('ColoringApp');
    expect(text()).toContain('Twoje pomysły zamienimy w kolorowanki.');
    expect(text()).toContain('Łączymy się z aplikacją…');
    expect(button()).toBeNull();
    const request = http.expectOne('/api/health/ready');
    expect(request.request.method).toBe('GET');
    request.flush(ready);
  });

  it('shows generation controls after a single readiness check', () => {
    http.expectOne('/api/health/ready').flush(ready);
    fixture.detectChanges();
    expect(text()).not.toContain('Aplikacja jest gotowa.');
    expect(fixture.nativeElement.querySelector('.readiness')).toBeNull();
    expect(button()?.textContent).toContain('Nagraj pomysł');
    http.expectNone('/api/health/ready');
  });

  it('shows an actionable generic failure without backend details', () => {
    http
      .expectOne('/api/health/ready')
      .flush({ code: 'database_not_initialized' }, { status: 503, statusText: 'Unavailable' });
    fixture.detectChanges();
    expect(text()).toContain('Nie udało się połączyć z aplikacją. Spróbuj ponownie.');
    expect(text()).not.toContain('database_not_initialized');
    expect(button()?.textContent).toContain('Spróbuj ponownie');
  });

  it('handles network failure in the same way', () => {
    http.expectOne('/api/health/ready').error(new ProgressEvent('error'));
    fixture.detectChanges();
    expect(text()).toContain('Nie udało się połączyć z aplikacją. Spróbuj ponownie.');
  });

  it('retries once, disables the pending button, and returns to ready', () => {
    fail();
    fixture.detectChanges();
    button()?.click();
    fixture.detectChanges();
    expect(text()).toContain('Łączymy się z aplikacją…');
    expect(button()?.disabled).toBe(true);
    // A direct event also exercises the pending guard, independently of native disabled behavior.
    button()?.dispatchEvent(new Event('click'));
    http.expectOne('/api/health/ready').flush(ready);
    fixture.detectChanges();
    expect(text()).not.toContain('Aplikacja jest gotowa.');
    expect(fixture.nativeElement.querySelector('.readiness')).toBeNull();
    expect(button()?.textContent).toContain('Nagraj pomysł');
  });

  it('allows another retry after a second failure', () => {
    fail();
    fixture.detectChanges();
    button()?.click();
    fail();
    fixture.detectChanges();
    expect(button()?.disabled).toBe(false);
    button()?.click();
    http.expectOne('/api/health/ready').flush(ready);
    fixture.detectChanges();
    expect(text()).not.toContain('Aplikacja jest gotowa.');
    expect(fixture.nativeElement.querySelector('.readiness')).toBeNull();
  });

  it('shows the failure state when a retry exceeds the five-second deadline', () => {
    fail();
    fixture.detectChanges();
    vi.useFakeTimers();
    button()?.click();
    const request = http.expectOne('/api/health/ready');
    vi.advanceTimersByTime(5000);
    fixture.detectChanges();
    expect(request.cancelled).toBe(true);
    expect(text()).toContain('Nie udało się połączyć z aplikacją. Spróbuj ponownie.');
    expect(button()?.disabled).toBe(false);
  });

  it('cancels a pending request when the screen is destroyed', () => {
    const request = http.expectOne('/api/health/ready');
    fixture.destroy();
    expect(request.cancelled).toBe(true);
  });
});
