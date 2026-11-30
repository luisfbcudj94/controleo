import { HttpClient, HttpHeaders, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { environment } from '../../../environments/environment';
import { lookupCacheInterceptor } from './lookup-cache.interceptor';

describe('authenticated expense page cache', () => {
  it('reuses a page until a write or account change and drops stale in-flight reads', () => {
    TestBed.configureTestingModule({ providers: [
      provideHttpClient(withInterceptors([lookupCacheInterceptor])), provideHttpClientTesting()
    ] });
    const client = TestBed.inject(HttpClient);
    const http = TestBed.inject(HttpTestingController);
    const expenses = environment.apiBaseUrl + '/api/expenses';
    const url = expenses + '/paged?month=2024-02&pageNumber=1';
    const headers = new HttpHeaders({ Authorization: 'Bearer first-test-session' });
    const read = () => client.get(url, { headers }).subscribe();

    read();
    http.expectOne(url).flush({ items: [] });
    read();
    http.expectNone(url);
    client.post(expenses, {}, { headers }).subscribe();
    read();
    const stale = http.expectOne(url);
    http.expectOne(expenses).flush({});
    stale.flush({ items: [] });
    read();
    http.expectOne(url).flush({ items: ['new'] });
    client.get(url, { headers: headers.set('Authorization', 'Bearer second-test-session') }).subscribe();
    http.expectOne(url).flush({ items: [] });
    http.verify();
  });
});
