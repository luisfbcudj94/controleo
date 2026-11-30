import { HttpInterceptorFn, HttpResponse } from '@angular/common/http';
import { of, tap } from 'rxjs';
import { environment } from '../../../environments/environment';

const entries = new Map<string, { response: HttpResponse<unknown>; expires: number }>();
let session: string | null = null;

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
  if (!active || !/\/api\/(catalogs|expenses\/months)$/.test(request.url)) return next(request);
  const key = request.urlWithParams;
  const hit = entries.get(key);
  if (hit && hit.expires > Date.now()) return of(hit.response.clone());
  const version = generation;
  return next(request).pipe(tap(event => {
    if (event instanceof HttpResponse && session === active && version === generation)
      entries.set(key, { response: event.clone(), expires: Date.now() + 20000 });
  }));
};

let generation = 0;
function invalidate(): void {
  generation++;
  entries.clear();
}
