import { HttpResponse } from '@angular/common/http';

export function saveColoringPage(response: HttpResponse<Blob>): () => void {
  if (!response.body) throw new Error('Empty image response');
  const link = document.createElement('a');
  const url = URL.createObjectURL(response.body);
  link.href = url;
  link.download =
    response.headers.get('Content-Disposition')?.match(/kolorowanka-[\da-f]{32}\.png/i)?.[0] ??
    'kolorowanka.png';
  link.click();
  const timer = window.setTimeout(() => URL.revokeObjectURL(url), 1000);
  return () => {
    window.clearTimeout(timer);
    URL.revokeObjectURL(url);
  };
}
