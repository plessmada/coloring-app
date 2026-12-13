import { HttpClient, HttpErrorResponse, HttpResponse } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { Observable, tap, timeout } from 'rxjs';

export interface Challenge {
  challengeId: string;
  expiresAt: string;
  resendAt: string;
}

type Session = { authenticated: false } | { authenticated: true; email: string };

export function problemCode(error: unknown): string | undefined {
  return error instanceof HttpErrorResponse ? error.error?.code : undefined;
}

@Injectable({ providedIn: 'root' })
export class AccountService {
  private readonly http = inject(HttpClient);
  private readonly currentEmail = signal<string | null>(null);
  readonly email = this.currentEmail.asReadonly();

  refresh(): Observable<Session> {
    return this.http.get<Session>('/api/auth/session').pipe(
      timeout(8000),
      tap((session) => this.currentEmail.set(session.authenticated ? session.email : null)),
    );
  }

  requestCode(email: string): Observable<HttpResponse<Challenge>> {
    return this.http
      .post<Challenge>('/api/auth/challenges', { email }, { observe: 'response' })
      .pipe(timeout(25_000));
  }

  verify(challengeId: string, code: string): Observable<{ email: string }> {
    return this.http.post<{ email: string }>('/api/auth/verify', { challengeId, code }).pipe(
      timeout(10_000),
      tap(({ email }) => this.currentEmail.set(email)),
    );
  }

  logout(): Observable<void> {
    return this.http.post<void>('/api/auth/logout', {}).pipe(
      timeout(8000),
      tap(() => this.currentEmail.set(null)),
    );
  }

  forgetSession(): void {
    this.currentEmail.set(null);
  }
}
