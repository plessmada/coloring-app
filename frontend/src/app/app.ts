import { Location } from '@angular/common';
import {
  Component,
  DestroyRef,
  effect,
  inject,
  OnInit,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { AccountPanel } from './authentication/account-panel';
import { AccountService } from './authentication/account.service';
import { GuestGeneration } from './generations/guest-generation';
import { HealthService } from './health/health.service';
import { AccountHistory } from './history/account-history';

type ReadinessState = 'loading' | 'ready' | 'failure';

@Component({
  selector: 'app-root',
  imports: [AccountPanel, AccountHistory, GuestGeneration],
  templateUrl: './app.html',
  styleUrl: './app.css',
})
export class App implements OnInit {
  private readonly health = inject(HealthService);
  private readonly account = inject(AccountService);
  private readonly location = inject(Location);
  private readonly destroyRef = inject(DestroyRef);
  private readonly accountPanel = viewChild(AccountPanel);
  protected readonly state = signal<ReadinessState>('loading');
  protected readonly generation = viewChild(GuestGeneration);
  protected readonly retryVisible = signal(false);
  protected readonly historyVisible = signal(this.isHistory(this.location.path()));
  private pending = false;

  constructor() {
    effect(() => {
      const email = this.account.email();
      const generation = this.generation();
      untracked(() => generation?.onAccountChanged(email));
    });
  }

  ngOnInit(): void {
    const stop = this.location.onUrlChange((url) => {
      const history = this.isHistory(url);
      if (history && !this.historyVisible()) this.generation()?.leavePage();
      if (this.historyVisible() && !history && url.split(/[?#]/)[0] !== '/login') {
        this.accountPanel()?.focusHistoryButton();
      }
      this.historyVisible.set(history);
    });
    this.destroyRef.onDestroy(stop);
    this.checkReadiness();
  }

  protected openHistory(): void {
    if (this.account.email() && this.generation()?.historyAllowed()) {
      this.location.go('/history', '', { historyFromHome: true });
    }
  }

  protected signedOut(): void {
    this.generation()?.onSignedOut();
    if (this.historyVisible()) this.location.replaceState('/');
  }

  private isHistory(url: string): boolean {
    return /^\/history\/?(?:[?#]|$)/.test(url);
  }

  protected checkReadiness(): void {
    if (this.pending) return;
    this.pending = true;
    this.state.set('loading');
    this.health
      .checkReadiness()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          this.pending = false;
          this.state.set('ready');
          this.retryVisible.set(false);
        },
        error: () => {
          this.pending = false;
          this.state.set('failure');
          this.retryVisible.set(true);
        },
      });
  }
}
