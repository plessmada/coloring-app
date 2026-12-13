import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, timeout } from 'rxjs';

export interface HistoryItem {
  id: string;
  createdAt: string;
  transcript: string;
  thumbnailUrl: string;
  imageUrl: string;
}

export interface HistoryPage {
  items: HistoryItem[];
  totalCount: number;
  nextCursor: string | null;
}

@Injectable({ providedIn: 'root' })
export class HistoryService {
  private readonly http = inject(HttpClient);

  page(cursor: string | null): Observable<HistoryPage> {
    return this.http
      .get<HistoryPage>('/api/generations/history', { params: cursor === null ? {} : { cursor } })
      .pipe(timeout(8000));
  }
}
