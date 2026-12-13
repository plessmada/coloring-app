import { HttpErrorResponse } from '@angular/common/http';
import {
  Component,
  DestroyRef,
  ElementRef,
  Injector,
  afterNextRender,
  computed,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { AccountService } from '../authentication/account.service';
import { GenerationService, GenerationStatus } from './generation.service';
import { saveColoringPage } from './result-download';

type State =
  | { kind: 'idle' | 'permission' | 'recording' | 'uploading' | 'checking' }
  | { kind: 'waiting'; processing: boolean }
  | { kind: 'retry' | 'error'; message: string }
  | { kind: 'sign-in'; message: string }
  | { kind: 'result'; imageUrl: string };

type SaveState = 'available' | 'saving' | 'saved' | 'retry' | 'expired';

const format = 'audio/webm;codecs=opus';
const timeLimit = 60_000;
const sizeLimit = 5 * 1024 * 1024;
const unavailable = 'Ta kolorowanka wygasła lub jest niedostępna. Nagraj nowy pomysł.';
const technical = 'Problem techniczny przerwał tworzenie kolorowanki. Nagraj pomysł ponownie.';

@Component({
  selector: 'app-guest-generation',
  templateUrl: './guest-generation.html',
  styleUrl: './guest-generation.css',
  host: { '(window:pagehide)': 'leavePage()' },
})
export class GuestGeneration {
  readonly active = input(true);
  readonly saveRequested = output<string>();
  readonly signInRequested = output<string>();
  private readonly account = inject(AccountService);
  private readonly api = inject(GenerationService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly injector = inject(Injector);
  private readonly primary = viewChild<ElementRef<HTMLElement>>('primary');
  protected readonly state = signal<State>({ kind: 'idle' });
  protected readonly seconds = signal(0);
  protected readonly imageLoaded = signal(false);
  protected readonly downloading = signal(false);
  protected readonly saveState = signal<SaveState>('available');
  protected readonly accountOwned = signal(false);
  protected readonly printing = signal(false);
  protected readonly downloadMessage = signal('');
  readonly historyAllowed = computed(
    () =>
      !['permission', 'recording', 'uploading', 'waiting', 'checking'].includes(
        this.state().kind,
      ) && this.saveState() !== 'saving',
  );
  private stream?: MediaStream;
  private recorder?: MediaRecorder;
  private elapsedTimer?: number;
  private stopTimer?: number;
  private pollTimer?: number;
  private statusUrl?: string;
  private generationId?: string;
  private ownerEmail?: string;
  private logoutCount = 0;
  private captureAttempt = 0;
  private stateBeforeRecording?: State;

  constructor() {
    this.destroyRef.onDestroy(() => {
      this.cancelCapture();
      window.clearTimeout(this.pollTimer);
    });
  }

  protected async startRecording(): Promise<void> {
    if (!['idle', 'error', 'result', 'sign-in'].includes(this.state().kind)) return;

    if (this.saveState() === 'saving') return;

    if (!window.isSecureContext) {
      this.fail('Otwórz aplikację przez HTTPS albo na localhost, aby użyć mikrofonu.');
      return;
    }
    if (
      typeof MediaRecorder === 'undefined' ||
      !navigator.mediaDevices?.getUserMedia ||
      !MediaRecorder.isTypeSupported?.(format)
    ) {
      this.fail('Ta przeglądarka nie nagrywa w wymaganym formacie. Otwórz aplikację w Chrome.');
      return;
    }

    this.stateBeforeRecording = this.state();
    this.state.set({ kind: 'permission' });
    const attempt = ++this.captureAttempt;
    try {
      const stream = await navigator.mediaDevices.getUserMedia({ audio: true });
      if (attempt !== this.captureAttempt || this.destroyRef.destroyed) {
        stream.getTracks().forEach((track) => track.stop());
        return;
      }

      this.stream = stream;
      const recorder = new MediaRecorder(stream, { mimeType: format });
      this.recorder = recorder;
      const chunks: Blob[] = [];
      let bytes = 0;
      recorder.addEventListener('dataavailable', ({ data }) => {
        if (this.recorder !== recorder || !data.size) return;
        bytes += data.size;
        if (bytes > sizeLimit) {
          this.fail('Nagranie jest zbyt duże. Nagraj krótszy opis.');
          return;
        }
        chunks.push(data);
      });
      recorder.addEventListener('error', () => {
        if (this.recorder === recorder) this.fail('Nagranie się nie udało. Sprawdź mikrofon.');
      });
      recorder.addEventListener(
        'stop',
        () => {
          if (this.recorder !== recorder) return;
          this.recorder = undefined;
          this.releaseMicrophone();
          this.submit(new Blob(chunks, { type: format }));
        },
        { once: true },
      );
      recorder.start(250);
      const started = performance.now();
      this.seconds.set(0);
      this.state.set({ kind: 'recording' });
      this.elapsedTimer = window.setInterval(
        () => this.seconds.set(Math.min(60, Math.floor((performance.now() - started) / 1000))),
        200,
      );
      this.stopTimer = window.setTimeout(() => this.stopRecording(), timeLimit);
      this.focusPrimary();
    } catch (error: unknown) {
      if (attempt !== this.captureAttempt || this.destroyRef.destroyed) return;
      const name = error instanceof DOMException ? error.name : '';
      if (name === 'NotAllowedError' || name === 'SecurityError') {
        this.fail('Zezwól na użycie mikrofonu w ustawieniach tej strony i spróbuj ponownie.');
      } else if (name === 'NotFoundError' || name === 'NotReadableError' || name === 'AbortError') {
        this.fail('Mikrofon jest niedostępny. Podłącz go lub zamknij aplikację, która go używa.');
      } else {
        this.fail('Nie udało się nagrać dźwięku. Sprawdź mikrofon i spróbuj ponownie w Chrome.');
      }
    }
  }

  protected stopRecording(): void {
    if (this.state().kind !== 'recording' || !this.recorder) return;
    this.state.set({ kind: 'uploading' });
    if (this.recorder.state !== 'inactive') this.recorder.stop();
    this.releaseMicrophone();
  }

  leavePage(): void {
    if (['recording', 'permission'].includes(this.state().kind)) {
      this.cancelCapture();
      this.imageLoaded.set(false);
      this.printing.set(false);
      this.state.set(
        this.stateBeforeRecording ? { ...this.stateBeforeRecording } : { kind: 'idle' },
      );
      this.stateBeforeRecording = undefined;
    }
  }

  protected cancelRecording(): void {
    this.leavePage();
    this.focusPrimary();
  }

  private submit(audio: Blob): void {
    this.clearJob();
    if (!audio.size) {
      this.fail('Nagranie jest puste. Nagraj pomysł jeszcze raz.');
      return;
    }
    this.state.set({ kind: 'uploading' });
    const logoutCount = this.logoutCount;
    const ownerEmail = this.account.email() ?? undefined;
    this.api
      .submit(audio)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (accepted) => {
          if (
            accepted.accountOwned &&
            (this.logoutCount !== logoutCount ||
              (ownerEmail && this.account.email() !== ownerEmail))
          ) {
            this.state.set({ kind: 'idle' });
            this.focusPrimary();
            return;
          }
          this.generationId = accepted.id;
          this.statusUrl = accepted.statusUrl;
          this.accountOwned.set(accepted.accountOwned);
          this.ownerEmail = accepted.accountOwned
            ? (ownerEmail ?? this.account.email() ?? undefined)
            : undefined;
          this.wait(false);
        },
        error: (error: unknown) => {
          const status = error instanceof HttpErrorResponse ? error.status : 0;
          if (status === 413) this.fail('Nagranie jest zbyt duże. Nagraj krótszy opis.');
          else if (status === 415)
            this.fail('Format nagrania jest nieobsługiwany. Spróbuj ponownie w Chrome.');
          else if (status === 400)
            this.fail('Nagranie jest nieprawidłowe. Nagraj pomysł jeszcze raz.');
          else this.fail('Nie udało się potwierdzić wysłania nagrania. Możesz nagrać nowy pomysł.');
        },
      });
  }

  private wait(processing: boolean): void {
    this.state.set({ kind: 'waiting', processing });
    this.pollTimer = window.setTimeout(() => this.readStatus(), 3000);
  }

  protected retryStatus(): void {
    if (this.state().kind !== 'retry') return;
    this.state.set({ kind: 'checking' });
    this.readStatus();
  }

  private readStatus(afterSignIn = false): void {
    const url = this.statusUrl;
    if (!url) return;
    this.api
      .status(url)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (status) => {
          if (this.statusUrl === url) this.showStatus(status);
        },
        error: (error: unknown) => {
          if (this.statusUrl !== url) return;
          if (error instanceof HttpErrorResponse && [401, 403, 404, 410].includes(error.status)) {
            if (afterSignIn) this.fail(unavailable);
            else this.accessLost();
            return;
          }
          this.state.set({
            kind: 'retry',
            message: 'Nie udało się sprawdzić, czy kolorowanka jest gotowa.',
          });
          this.focusPrimary();
        },
      });
  }

  private showStatus(result: GenerationStatus): void {
    switch (result.status) {
      case 'Pending':
      case 'Processing':
        this.wait(result.status === 'Processing');
        break;
      case 'Succeeded':
        this.state.set({ kind: 'result', imageUrl: result.imageUrl });
        this.focusPrimary();
        break;
      default:
        this.fail(
          result.errorCode === 'unintelligible_audio'
            ? 'Nie udało się zrozumieć opisu. Nagraj go jeszcze raz.'
            : result.errorCode === 'content_rejected'
              ? 'Spróbuj opisać inny pomysł na kolorowankę.'
              : technical,
        );
    }
  }

  protected onImageLoad(image: HTMLImageElement): void {
    this.imageLoaded.set(image.complete && image.naturalWidth > 0);
  }

  protected onImageError(): void {
    if (this.state().kind === 'result') this.accessLost();
  }

  protected download(): void {
    const current = this.state();
    if (current.kind !== 'result' || !this.imageLoaded() || this.downloading()) return;
    this.downloading.set(true);
    this.downloadMessage.set('');
    this.api
      .download(current.imageUrl)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (response) => {
          this.downloading.set(false);
          if (this.state() !== current || !response.body) return;
          saveColoringPage(response);
        },
        error: (error: unknown) => {
          this.downloading.set(false);
          if (this.state() !== current) return;
          if (error instanceof HttpErrorResponse && error.status === 404) this.accessLost();
          else this.downloadMessage.set('Nie udało się pobrać pliku. Spróbuj ponownie.');
        },
      });
  }

  protected print(): void {
    const current = this.state();
    const url = this.statusUrl;
    if (current.kind !== 'result' || !url || !this.imageLoaded() || this.printing()) return;
    this.printing.set(true);
    this.downloadMessage.set('');
    this.api
      .status(url)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (status) => {
          if (this.state() !== current) return;
          this.printing.set(false);
          if (status.status === 'Succeeded' && this.active()) window.print();
        },
        error: (error: unknown) => {
          if (this.state() !== current) return;
          this.printing.set(false);
          if (error instanceof HttpErrorResponse && error.status === 404) this.accessLost();
          else this.downloadMessage.set('Nie udało się przygotować wydruku. Spróbuj ponownie.');
        },
      });
  }

  protected requestSave(): void {
    if (this.generationId && this.state().kind === 'result')
      this.saveRequested.emit(this.generationId);
  }

  protected requestSignIn(): void {
    this.signInRequested.emit(this.ownerEmail ?? '');
  }

  onVerified({ email, saveId }: { email: string; saveId: string | null }): void {
    if (saveId && this.generationId === saveId && this.state().kind === 'result') {
      this.claim(saveId, email);
    } else if (this.state().kind === 'sign-in' && !saveId) {
      if (this.ownerEmail && this.ownerEmail.toUpperCase() !== email.toUpperCase()) {
        this.state.set({
          kind: 'sign-in',
          message: 'Zaloguj się na konto, które utworzyło tę kolorowankę.',
        });
        this.focusPrimary();
        return;
      }
      this.ownerEmail = email;
      this.state.set({ kind: 'checking' });
      this.readStatus(true);
    }
  }

  onSignedOut(): void {
    this.logoutCount++;
    if (this.accountOwned() || ['saving', 'retry'].includes(this.saveState())) {
      this.clearJob();
      if (!['permission', 'recording', 'uploading'].includes(this.state().kind)) {
        this.state.set({ kind: 'idle' });
      }
    }
  }

  onAccountChanged(email: string | null): void {
    if (this.ownerEmail && this.ownerEmail !== email && this.state().kind !== 'sign-in') {
      this.onSignedOut();
    }
  }

  private claim(id: string, email: string): void {
    if (this.saveState() === 'saving' || this.accountOwned()) return;
    this.saveState.set('saving');
    this.api
      .claim(id)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          if (this.generationId !== id) return;
          this.ownerEmail = email;
          this.accountOwned.set(true);
          this.saveState.set('saved');
        },
        error: (error: unknown) => {
          if (this.generationId !== id) return;
          const status = error instanceof HttpErrorResponse ? error.status : 0;
          if (status === 401) this.account.forgetSession();
          this.saveState.set(status === 404 ? 'expired' : 'retry');
        },
      });
  }

  private accessLost(): void {
    if (!this.accountOwned()) {
      this.fail(unavailable);
      return;
    }
    const url = this.statusUrl;
    this.imageLoaded.set(false);
    this.state.set({
      kind: 'sign-in',
      message: 'Zaloguj się ponownie, aby otworzyć tę kolorowankę.',
    });
    this.focusPrimary();
    this.account
      .refresh()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (session) => {
          if (
            this.statusUrl === url &&
            this.state().kind === 'sign-in' &&
            session.authenticated &&
            session.email === this.ownerEmail
          )
            this.fail(unavailable);
        },
        error: () => {},
      });
  }

  private fail(message: string): void {
    this.cancelCapture();
    this.clearJob();
    this.state.set({ kind: 'error', message });
    this.focusPrimary();
  }

  private clearJob(): void {
    window.clearTimeout(this.pollTimer);
    this.statusUrl = undefined;
    this.stateBeforeRecording = undefined;
    this.generationId = undefined;
    this.ownerEmail = undefined;
    this.accountOwned.set(false);
    this.imageLoaded.set(false);
    this.saveState.set('available');
    this.downloadMessage.set('');
    this.downloading.set(false);
    this.printing.set(false);
  }

  private cancelCapture(): void {
    this.captureAttempt++;
    const recorder = this.recorder;
    this.recorder = undefined;
    if (recorder && recorder.state !== 'inactive') recorder.stop();
    this.releaseMicrophone();
  }

  private releaseMicrophone(): void {
    window.clearTimeout(this.stopTimer);
    window.clearInterval(this.elapsedTimer);
    this.stream?.getTracks().forEach((track) => track.stop());
    this.stream = undefined;
  }

  private focusPrimary(): void {
    afterNextRender(
      { write: () => this.primary()?.nativeElement.focus() },
      { injector: this.injector },
    );
  }
}
