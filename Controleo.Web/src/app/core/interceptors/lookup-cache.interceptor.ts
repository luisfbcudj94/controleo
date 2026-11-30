import { HttpInterceptorFn, HttpResponse } from '@angular/common/http';
import { of, tap } from 'rxjs';
import { environment } from '../../../environments/environment';

const entries = new Map<string, { response: HttpResponse<unknown>; expires: number }>();
let session: string | null = null;
let generation = 0;
const maxEntries = 16;

export const lookupCacheInterceptor: HttpInterceptorFn = (request, next) => {
  if (!request.url.startsWith(environment.apiBaseUrl + '/api/')) return next(request);
  const active = request.headers.get('Authorization');
  if (session !== active) {
    invalidate();
    session = active;
  }
  if (request.method !== 'GET') {
    invalidate();
    return next(request).pipe(tap(event => { if (event instanceof HttpResponse) invalidate(); }));
  }
  const endpoint = request.url.split('?', 1)[0];
  if (!active || !/\/api\/(catalogs|expenses\/(months|paged))$/.test(endpoint)) return next(request);
  const key = request.urlWithParams;
  const hit = entries.get(key);
  if (hit && hit.expires > Date.now()) return of(hit.response.clone());
  const version = generation;
  return next(request).pipe(tap(event => {
    if (!(event instanceof HttpResponse) || session !== active || version !== generation) return;
    entries.delete(key);
    if (entries.size >= maxEntries) {
      const oldest = entries.keys().next();
      if (!oldest.done) entries.delete(oldest.value);
    }
    entries.set(key, { response: event.clone(), expires: Date.now() + 20000 });
  }));
};

function invalidate(): void {
  generation++;
  entries.clear();
}
