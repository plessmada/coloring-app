import { HttpErrorResponse } from '@angular/common/http';
import {
  Component,
  DestroyRef,
  ElementRef,
  Injector,
  OnInit,
  afterNextRender,
  inject,
  computed,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { AccountService, Challenge, problemCode } from './account.service';

@Component({
  selector: 'app-account-panel',
  templateUrl: './account-panel.html',
  styleUrl: './account-panel.css',
})
export class AccountPanel implements OnInit {
  private readonly account = inject(AccountService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly injector = inject(Injector);
  private readonly field = viewChild<ElementRef<HTMLInputElement>>('field');
  private readonly accountButton = viewChild<ElementRef<HTMLButtonElement>>('accountButton');
  readonly verified = output<{ email: string; saveId: string | null }>();
  readonly signedOut = output<void>();
  protected readonly email = this.account.email;
  protected readonly open = signal(false);
  protected readonly loading = signal(true);
  protected readonly busy = signal(false);
  protected readonly challenge = signal<Challenge | null>(null);
  protected readonly seconds = signal(0);
  protected readonly challengeClosed = signal(false);
  protected readonly message = signal('');
  protected address = '';
  private readonly saveId = signal<string | null>(null);
  readonly saving = computed(() => this.open() && this.saveId() !== null);
  private opener?: HTMLElement;
  private readonly cooldowns = new Map<string, number>();
  private timer?: number;

  constructor() {
    this.destroyRef.onDestroy(() => window.clearInterval(this.timer));
  }

  ngOnInit(): void {
    this.account
      .refresh()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => this.loading.set(false),
        error: () => this.loading.set(false),
      });
  }

  show(saveId: string | null = null, address = ''): void {
    if (this.busy() || this.loading()) return;
    if (saveId && this.email()) {
      this.verified.emit({ email: this.email()!, saveId });
      return;
    }
    this.opener =
      document.activeElement instanceof HTMLElement ? document.activeElement : undefined;
    this.saveId.set(saveId);
    this.address = address;
    this.challenge.set(null);
    this.challengeClosed.set(false);
    this.message.set('');
    this.open.set(true);
    this.updateCountdown();
    window.clearInterval(this.timer);
    this.timer = window.setInterval(() => this.updateCountdown(), 1000);
    this.focusField();
  }

  protected cancel(): void {
    if (this.busy()) return;
    this.close();
    afterNextRender(
      {
        write: () =>
          (this.opener?.isConnected ? this.opener : this.accountButton()?.nativeElement)?.focus(),
      },
      { injector: this.injector },
    );
  }

  protected changeAddress(): void {
    this.challenge.set(null);
    this.challengeClosed.set(false);
    this.message.set('');
    this.focusField();
  }

  protected requestCode(event?: Event): void {
    event?.preventDefault();
    if (this.busy()) return;
    this.address = this.address.trim();
    if (!this.address || this.address.length > 254) {
      this.message.set('Wpisz poprawny adres e-mail.');
      return;
    }
    this.updateCountdown();
    if (this.seconds() > 0) return;

    this.busy.set(true);
    this.message.set('');
    this.account
      .requestCode(this.address)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (response) => {
          const challenge = response.body!;
          const resendAt = Date.parse(challenge.resendAt);
          const serverTime = Date.parse(response.headers.get('Date') ?? '');
          this.setCooldown(
            Number.isFinite(serverTime) ? Date.now() + resendAt - serverTime : resendAt,
          );
          const field = this.field()?.nativeElement;
          if (field?.name === 'code') field.value = '';
          this.challenge.set(challenge);
          this.challengeClosed.set(false);
          this.busy.set(false);
          this.focusField();
        },
        error: (error: unknown) => {
          this.busy.set(false);
          const code = problemCode(error);
          if (error instanceof HttpErrorResponse && error.headers.has('Retry-After')) {
            this.setCooldown(Date.now() + Number(error.headers.get('Retry-After')) * 1000);
          }
          if (code === 'delivery_failed') {
            this.challengeClosed.set(true);
            this.message.set('Nie udało się dostarczyć kodu. Spróbuj wysłać go ponownie.');
          } else if (code === 'resend_cooldown') {
            this.message.set('Poczekaj chwilę przed wysłaniem kolejnego kodu.');
          } else if (code === 'invalid_email') {
            this.message.set('Wpisz poprawny adres e-mail.');
          } else {
            this.message.set('Nie udało się wysłać kodu. Spróbuj ponownie.');
          }
        },
      });
  }

  protected verify(event: Event, field: HTMLInputElement): void {
    event.preventDefault();
    const challenge = this.challenge();
    if (this.busy() || !challenge || this.challengeClosed()) return;
    const code = field.value.trim();
    if (!/^[0-9]{6}$/.test(code)) {
      this.message.set('Wpisz sześć cyfr z wiadomości.');
      this.focusField();
      return;
    }
    this.busy.set(true);
    this.message.set('');
    this.account
      .verify(challenge.challengeId, code)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: ({ email }) => {
          this.busy.set(false);
          const saveId = this.saveId();
          this.close();
          this.verified.emit({ email, saveId });
          this.focusAccountButton();
        },
        error: (error: unknown) => {
          this.busy.set(false);
          switch (problemCode(error)) {
            case 'invalid_code':
              this.message.set('Kod jest nieprawidłowy. Sprawdź wiadomość i spróbuj ponownie.');
              field.select();
              break;
            case 'challenge_expired':
              this.challengeClosed.set(true);
              this.message.set('Kod wygasł. Wyślij nowy kod.');
              break;
            case 'attempts_exhausted':
              this.challengeClosed.set(true);
              this.message.set('Wykorzystano wszystkie próby. Wyślij nowy kod.');
              break;
            default:
              this.message.set('Nie udało się potwierdzić logowania. Spróbuj ponownie.');
          }
        },
      });
  }

  protected logout(): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.message.set('');
    this.account
      .logout()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          this.busy.set(false);
          this.cooldowns.clear();
          this.close();
          this.signedOut.emit();
          this.focusAccountButton();
        },
        error: () => {
          this.busy.set(false);
          this.message.set('Nie udało się wylogować. Spróbuj ponownie.');
        },
      });
  }

  protected updateAddress(address: string): void {
    this.address = address;
    this.updateCountdown();
  }

  private setCooldown(until: number): void {
    this.cooldowns.set(this.address.trim().toUpperCase(), until);
    this.updateCountdown();
  }

  private updateCountdown(): void {
    const now = Date.now();
    for (const [email, until] of this.cooldowns) {
      if (until <= now) this.cooldowns.delete(email);
    }
    const until = this.cooldowns.get(this.address.trim().toUpperCase()) ?? now;
    this.seconds.set(Math.max(0, Math.ceil((until - now) / 1000)));
  }

  private close(): void {
    window.clearInterval(this.timer);
    this.open.set(false);
    this.challenge.set(null);
    this.address = '';
    this.saveId.set(null);
    this.message.set('');
  }

  private focusField(): void {
    afterNextRender(
      { write: () => this.field()?.nativeElement.focus() },
      { injector: this.injector },
    );
  }

  private focusAccountButton(): void {
    afterNextRender(
      { write: () => this.accountButton()?.nativeElement.focus() },
      { injector: this.injector },
    );
  }
}
