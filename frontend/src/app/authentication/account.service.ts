import { HttpClient, HttpErrorResponse, HttpResponse } from '@angular/common/http';
import { DestroyRef, Injectable, inject, signal } from '@angular/core';
import { Observable, filter, finalize, shareReplay, tap, timeout } from 'rxjs';

export interface Challenge {
  challengeId: string;
  expiresAt: string;
  resendAt: string;
}

export type Session = { authenticated: false } | { authenticated: true; email: string };

export function problemCode(error: unknown): string | undefined {
  return error instanceof HttpErrorResponse ? error.error?.code : undefined;
}

@Injectable({ providedIn: 'root' })
export class AccountService {
  private readonly http = inject(HttpClient);
  private readonly currentEmail = signal<string | null>(null);
  readonly email = this.currentEmail.asReadonly();
  private readonly sessionRevision = signal(0);
  readonly revision = this.sessionRevision.asReadonly();
  private readonly channel =
    typeof window.BroadcastChannel === 'function'
      ? new window.BroadcastChannel('coloring-account')
      : undefined;
  private pendingRefresh?: Observable<Session>;

  constructor() {
    this.channel?.addEventListener('message', () => {
      this.forgetSession();
      this.refresh().subscribe({ error: () => {} });
    });
    inject(DestroyRef).onDestroy(() => this.channel?.close());
  }

  refresh(): Observable<Session> {
    if (this.pendingRefresh) return this.pendingRefresh;
    const revision = this.revision();
    const request = this.http.get<Session>('/api/auth/session').pipe(
      timeout(8000),
      filter(() => this.revision() === revision),
      tap((session) => this.currentEmail.set(session.authenticated ? session.email : null)),
      finalize(() => {
        if (this.pendingRefresh === request) this.pendingRefresh = undefined;
      }),
      shareReplay({ bufferSize: 1, refCount: true }),
    );
    this.pendingRefresh = request;
    return request;
  }

  requestCode(email: string): Observable<HttpResponse<Challenge>> {
    return this.http
      .post<Challenge>('/api/auth/challenges', { email }, { observe: 'response' })
      .pipe(timeout(25_000));
  }

  verify(challengeId: string, code: string): Observable<{ email: string }> {
    return this.http.post<{ email: string }>('/api/auth/verify', { challengeId, code }).pipe(
      timeout(10_000),
      tap(({ email }) => this.changeSession(email)),
    );
  }

  logout(): Observable<void> {
    return this.http.post<void>('/api/auth/logout', {}).pipe(
      timeout(8000),
      tap(() => this.changeSession(null)),
    );
  }

  forgetSession(): void {
    this.changeSession(null, false);
  }

  private changeSession(email: string | null, notify = true): void {
    this.pendingRefresh = undefined;
    this.sessionRevision.update((revision) => revision + 1);
    this.currentEmail.set(email);
    if (notify) this.channel?.postMessage(null);
  }
}
