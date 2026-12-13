import { provideLocationMocks } from '@angular/common/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { AccountService } from '../authentication/account.service';
import { AccountHistory } from './account-history';
import { HistoryItem } from './history.service';

const sessionUrl = '/api/auth/session';
const historyUrl = '/api/generations/history';
const firstEmail = 'first@example.test';

function item(id: string, transcript = 'Smok układa klocki'): HistoryItem {
  return {
    id,
    transcript,
    createdAt: '2026-12-13T21:40:00Z',
    imageUrl: `/api/generations/${id}/image`,
    thumbnailUrl: `/api/generations/${id}/thumbnail`,
  };
}

describe('Account history', () => {
  let fixture: ComponentFixture<AccountHistory>;
  let http: HttpTestingController;
  const view = () => fixture.nativeElement as HTMLElement;
  const click = (name: string) => {
    const button = [...view().querySelectorAll('button')].find(
      (element) => element.textContent?.trim() === name,
    );
    expect(button).toBeDefined();
    button!.dispatchEvent(new Event('click'));
    fixture.detectChanges();
  };
  const confirmSession = (email = firstEmail) => {
    http.expectOne(sessionUrl).flush({ authenticated: true, email });
    fixture.detectChanges();
  };

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [AccountHistory],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideLocationMocks()],
    });
    fixture = TestBed.createComponent(AccountHistory);
    http = TestBed.inject(HttpTestingController);
    fixture.detectChanges();
  });

  afterEach(() => {
    fixture.destroy();
    http.verify();
  });

  it('resolves the session before requesting data and distinguishes empty history from failure', () => {
    http.expectNone(historyUrl);
    confirmSession();
    http.expectOne(historyUrl).flush({}, { status: 503, statusText: 'Unavailable' });
    fixture.detectChanges();
    expect(view().textContent).toContain('Nie udało się wczytać kolorowanek');
    expect(view().textContent).not.toContain('Nie masz jeszcze zapisanych kolorowanek');
    click('Spróbuj ponownie');
    http.expectOne(historyUrl).flush({ items: [], totalCount: 0, nextCursor: null });
    confirmSession();
    expect(view().querySelector('.total')?.textContent).toBe('0');
    expect(view().textContent).toContain('Nie masz jeszcze zapisanych kolorowanek');
  });

  it('requests one continuation, preserves both counts on failure and counts distinct cards on retry', () => {
    const first = item('first', '<b>Opis jako tekst</b>');
    confirmSession();
    http.expectOne(historyUrl).flush({ items: [first], totalCount: 2, nextCursor: 'next' });
    confirmSession();
    expect(view().querySelector('.caption b')).toBeNull();
    expect(view().querySelector('.transcript')?.textContent).toContain('<b>Opis jako tekst</b>');
    click('Pokaż więcej');
    click('Pokaż więcej');
    const continuation = `${historyUrl}?cursor=next`;
    http.expectOne(continuation).flush({}, { status: 503, statusText: 'Unavailable' });
    fixture.detectChanges();
    expect(view().querySelector('.total')?.textContent).toBe('2');
    expect(view().querySelector('.pagination')?.textContent).toContain('Wyświetlono 1 z 2');
    click('Spróbuj ponownie');
    http
      .expectOne(continuation)
      .flush({ items: [first, item('second')], totalCount: 2, nextCursor: null });
    confirmSession();
    expect(view().querySelector('.pagination')?.textContent).toContain('Wyświetlono 2 z 2');
    expect(view().textContent).not.toContain('Pokaż więcej');
  });

  it('clears rows and discards a pending page when the session changes', () => {
    confirmSession();
    http.expectOne(historyUrl).flush({ items: [item('first')], totalCount: 2, nextCursor: 'next' });
    confirmSession();
    click('Pokaż więcej');
    const oldPage = http.expectOne(`${historyUrl}?cursor=next`);
    TestBed.inject(AccountService).forgetSession();
    fixture.detectChanges();
    expect(oldPage.cancelled).toBe(true);
    expect(view().querySelectorAll('.card')).toHaveLength(0);
    expect(view().querySelector('.total')).toBeNull();

    confirmSession('second@example.test');
    http.expectOne(historyUrl).flush({ items: [], totalCount: 0, nextCursor: null });
    confirmSession('second@example.test');
    expect(view().textContent).toContain('Nie masz jeszcze zapisanych kolorowanek');
    expect(view().textContent).not.toContain('Smok układa klocki');
  });
});
