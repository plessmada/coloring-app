import { Location } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import {
  Component,
  DestroyRef,
  ElementRef,
  Injector,
  OnInit,
  afterNextRender,
  effect,
  inject,
  output,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { EMPTY, Observable, Subject, Subscription, finalize, of, switchMap, takeUntil } from 'rxjs';
import { AccountService, Session } from '../authentication/account.service';
import { GenerationService } from '../generations/generation.service';
import { saveColoringPage } from '../generations/result-download';
import { HistoryItem, HistoryService } from './history.service';

type Owner = { email: string; revision: number };
type HistoryEntry = { historyFromHome?: boolean; historyPreview?: boolean };
const path = '/history';
const polishDate = new Intl.DateTimeFormat('pl-PL', { dateStyle: 'long', timeStyle: 'short' });

@Component({
  selector: 'app-account-history',
  templateUrl: './account-history.html',
  styleUrl: './account-history.css',
  host: {
    '(window:focus)': 'checkSession()',
    '(document:visibilitychange)': 'checkVisibleSession()',
    '(window:pagehide)': 'forgetOnPageHide()',
    '(window:pageshow)': 'restoreAfterPageShow($event)',
  },
})
export class AccountHistory implements OnInit {
  readonly signInRequested = output<void>();
  private readonly account = inject(AccountService);
  private readonly history = inject(HistoryService);
  private readonly generations = inject(GenerationService);
  private readonly location = inject(Location);
  private readonly destroyRef = inject(DestroyRef);
  private readonly injector = inject(Injector);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly heading = viewChild<ElementRef<HTMLElement>>('heading');
  private readonly previewHeading = viewChild<ElementRef<HTMLElement>>('previewHeading');
  private readonly pageCount = viewChild<ElementRef<HTMLElement>>('pageCount');
  protected readonly session = signal<'checking' | 'ready' | 'signed-out' | 'failure'>('checking');
  protected readonly hadSession = signal(false);
  protected readonly items = signal<HistoryItem[]>([]);
  protected readonly totalCount = signal<number | null>(null);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly listBusy = signal(false);
  protected readonly listError = signal(false);
  protected readonly missingThumbnails = signal(new Set<string>());
  protected readonly selected = signal<HistoryItem | null>(null);
  protected readonly previewUrl = signal<string | null>(null);
  protected readonly imageState = signal<'loading' | 'loaded' | 'missing' | 'failure'>('loading');
  protected readonly downloading = signal(false);
  protected readonly printing = signal(false);
  protected readonly actionMessage = signal('');
  private readonly previewClosed = new Subject<void>();
  private owner: Owner | null = null;
  private sessionCheck?: Subscription;
  private pageRequest?: Subscription;
  private failedCursor: string | null = null;
  private returnPoint?: { id: string; button: HTMLElement; scrollY: number };
  private revokeDownload?: () => void;

  constructor() {
    effect(() => {
      const email = this.account.email();
      const revision = this.account.revision();
      if (
        (this.owner && (email !== this.owner.email || revision !== this.owner.revision)) ||
        (!this.owner && email && this.session() === 'signed-out')
      ) {
        untracked(() => this.checkSession());
      }
    });
    this.destroyRef.onDestroy(() => {
      this.pageRequest?.unsubscribe();
      this.closePreview();
    });
  }

  ngOnInit(): void {
    this.destroyRef.onDestroy(
      this.location.onUrlChange((url, state) => {
        if (url.split(/[?#]/)[0].replace(/\/$/, '') === path) {
          this.showEntry((state as HistoryEntry | null)?.historyPreview === true);
        }
      }),
    );
    this.checkSession();
    this.focusHeading();
  }

  protected checkVisibleSession(): void {
    if (document.visibilityState === 'visible') this.checkSession();
  }

  protected forgetOnPageHide(): void {
    // Hide the current DOM before the browser can snapshot it for Back/Forward.
    this.host.nativeElement.style.visibility = 'hidden';
    this.sessionCheck?.unsubscribe();
    this.clearHistory();
    this.session.set('checking');
  }

  protected restoreAfterPageShow(event: PageTransitionEvent): void {
    if (event.persisted) {
      this.checkSession();
      this.afterRender(() => this.host.nativeElement.style.removeProperty('visibility'));
    }
  }

  protected checkSession(): void {
    if (this.owner && !this.isCurrent(this.owner)) {
      this.sessionCheck?.unsubscribe();
      this.clearHistory();
    }
    if (this.sessionCheck && !this.sessionCheck.closed) return;
    if (!this.owner) this.session.set('checking');
    this.sessionCheck = this.account
      .refresh()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (session) => this.applySession(session),
        error: () => {
          if (!this.owner) this.session.set('failure');
        },
      });
  }

  protected date(value: string): string {
    return polishDate.format(new Date(value));
  }

  protected thumbnailFailed(id: string): void {
    this.missingThumbnails.update((missing) => new Set(missing).add(id));
    this.checkSession();
  }

  protected loadMore(): void {
    const cursor = this.nextCursor();
    if (cursor) this.loadPage(cursor);
  }

  protected retryList(): void {
    this.loadPage(this.failedCursor);
  }

  protected refreshList(): void {
    this.loadPage(null);
  }

  protected returnHome(): void {
    if (this.entryState()?.historyFromHome) this.location.back();
    else this.location.replaceState('/');
  }

  protected open(item: HistoryItem, button: HTMLElement): void {
    if (!this.owner || !this.isCurrent(this.owner) || this.selected()) return;
    this.returnPoint = { id: item.id, button, scrollY: window.scrollY };
    this.location.go(path, '', { ...this.entryState(), historyPreview: true });
    this.showEntry(true);
  }

  protected returnToList(): void {
    this.location.back();
  }

  protected retryImage(): void {
    const item = this.selected();
    if (item) this.loadImage(item);
  }

  protected imageLoaded(image: HTMLImageElement): void {
    if (image.src === this.previewUrl() && image.complete && image.naturalWidth > 0) {
      this.imageState.set('loaded');
    }
  }

  protected imageFailed(image?: HTMLImageElement): void {
    if (image && image.src !== this.previewUrl()) return;
    this.releasePreviewUrl();
    this.imageState.set('missing');
  }

  protected download(): void {
    const item = this.selected();
    if (!item || this.imageState() !== 'loaded' || this.downloading()) return;
    this.actionMessage.set('');
    this.downloading.set(true);
    this.confirmOwner(this.generations.download(item.imageUrl))
      .pipe(
        takeUntil(this.previewClosed),
        finalize(() => this.downloading.set(false)),
      )
      .subscribe({
        next: (response) => {
          if (response.body) {
            this.revokeDownload?.();
            this.revokeDownload = saveColoringPage(response);
          } else {
            this.actionMessage.set('Nie udało się pobrać pliku. Spróbuj ponownie.');
          }
        },
        error: (error: unknown) =>
          this.previewError(error, 'Nie udało się pobrać pliku. Spróbuj ponownie.'),
      });
  }

  protected print(): void {
    const item = this.selected();
    if (!item || this.imageState() !== 'loaded' || this.printing()) return;
    this.actionMessage.set('');
    this.printing.set(true);
    this.confirmOwner(this.generations.status(`/api/generations/${item.id}`))
      .pipe(
        takeUntil(this.previewClosed),
        finalize(() => this.printing.set(false)),
      )
      .subscribe({
        next: ({ status }) => {
          if (status === 'Succeeded' && this.imageState() === 'loaded') window.print();
          else this.imageFailed();
        },
        error: (error: unknown) =>
          this.previewError(error, 'Nie udało się przygotować wydruku. Spróbuj ponownie.'),
      });
  }

  private applySession(session: Session): void {
    if (!session.authenticated) {
      this.clearHistory();
      this.session.set('signed-out');
      return;
    }
    if (this.owner && this.isCurrent(this.owner)) return;
    this.clearHistory();
    this.owner = { email: session.email, revision: this.account.revision() };
    this.hadSession.set(true);
    this.session.set('ready');
    this.loadPage(null);
  }

  private isCurrent(owner: Owner): boolean {
    return (
      this.owner === owner &&
      this.account.email() === owner.email &&
      this.account.revision() === owner.revision
    );
  }

  private confirmOwner<T>(request: Observable<T>): Observable<T> {
    const owner = this.owner;
    if (!owner || !this.isCurrent(owner)) return EMPTY;
    return request.pipe(
      switchMap((value) =>
        this.account.refresh().pipe(
          switchMap((session) => {
            if (this.isCurrent(owner)) return of(value);
            if (this.owner === owner) this.applySession(session);
            return EMPTY;
          }),
        ),
      ),
    );
  }

  private loadPage(cursor: string | null): void {
    if (this.listBusy() || !this.owner) return;
    const retry = this.listError();
    this.listBusy.set(true);
    this.listError.set(false);
    this.failedCursor = cursor;
    this.pageRequest = this.confirmOwner(this.history.page(cursor))
      .pipe(finalize(() => this.listBusy.set(false)))
      .subscribe({
        next: (page) => {
          const items = new Map(
            (cursor === null ? [] : this.items()).map((item) => [item.id, item]),
          );
          for (const item of page.items) items.set(item.id, item);
          this.items.set([...items.values()]);
          this.totalCount.set(page.totalCount);
          this.nextCursor.set(page.nextCursor);
          if (cursor === null) this.missingThumbnails.set(new Set());
          if (retry || (cursor !== null && page.nextCursor === null)) {
            this.afterRender(() => {
              if (!this.selected()) this.pageCount()?.nativeElement.focus();
            });
          }
        },
        error: (error: unknown) => {
          this.listError.set(true);
          if (error instanceof HttpErrorResponse && error.status === 401) this.checkSession();
        },
      });
  }

  private showEntry(preview: boolean): void {
    const point = this.returnPoint;
    const item = preview && point ? this.items().find((entry) => entry.id === point.id) : undefined;
    if (this.selected() === (item ?? null)) return;
    this.closePreview();
    if (item && this.owner && this.isCurrent(this.owner)) {
      this.selected.set(item);
      this.loadImage(item);
      this.afterRender(() => {
        if (this.selected() !== item) return;
        this.previewHeading()?.nativeElement.focus();
        window.scrollTo(0, 0);
      });
    } else if (point) {
      this.afterRender(() => {
        if (this.selected() || this.returnPoint !== point) return;
        point.button.focus({ preventScroll: true });
        window.scrollTo(0, point.scrollY);
      });
    }
  }

  private loadImage(item: HistoryItem): void {
    this.imageState.set('loading');
    this.confirmOwner(this.generations.image(item.imageUrl))
      .pipe(takeUntil(this.previewClosed))
      .subscribe({
        next: (image) => this.previewUrl.set(URL.createObjectURL(image)),
        error: (error: unknown) => this.previewError(error),
      });
  }

  private previewError(error: unknown, actionMessage?: string): void {
    const unavailable =
      error instanceof HttpErrorResponse && [401, 403, 404, 410].includes(error.status);
    const reportFailure = () => {
      if (actionMessage) this.actionMessage.set(actionMessage);
      else this.imageState.set('failure');
    };
    if (!unavailable) {
      reportFailure();
      return;
    }

    const owner = this.owner;
    this.account
      .refresh()
      .pipe(takeUntil(this.previewClosed))
      .subscribe({
        next: (session) => {
          if (owner && this.isCurrent(owner)) this.imageFailed();
          else this.applySession(session);
        },
        error: reportFailure,
      });
  }

  private clearHistory(): void {
    this.owner = null;
    this.pageRequest?.unsubscribe();
    this.closePreview();
    this.returnPoint = undefined;
    this.items.set([]);
    this.totalCount.set(null);
    this.nextCursor.set(null);
    this.failedCursor = null;
    this.listError.set(false);
    this.missingThumbnails.set(new Set());
  }

  private closePreview(): void {
    this.previewClosed.next();
    this.selected.set(null);
    this.actionMessage.set('');
    this.releasePreviewUrl();
    this.revokeDownload?.();
    this.revokeDownload = undefined;
  }

  private releasePreviewUrl(): void {
    const url = this.previewUrl();
    if (url) URL.revokeObjectURL(url);
    this.previewUrl.set(null);
  }

  private entryState(): HistoryEntry | null {
    return this.location.getState() as HistoryEntry | null;
  }

  private focusHeading(): void {
    this.afterRender(() => this.heading()?.nativeElement.focus());
  }

  private afterRender(write: () => void): void {
    afterNextRender({ write }, { injector: this.injector });
  }
}
