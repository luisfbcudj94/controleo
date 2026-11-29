import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of, Subject } from 'rxjs';
import { ApiService } from '../../../core/services/api.service';
import { PagedExpenseResult } from '../../../core/models/api.models';
import { ExpensesPageComponent } from './expenses-page.component';

describe('Expenses page navigation', () => {
  it('waits for the months and list before offering to register an expense', () => {
    const months = new Subject<string[]>();
    const page = new Subject<PagedExpenseResult>();
    TestBed.configureTestingModule({ providers: [provideRouter([]), { provide: ApiService, useValue: {
      getCatalogs: () => of({ movementTypes: [], paymentMethods: [] }),
      getAvailableMonths: () => months,
      getExpensesPage: () => page
    } }] });
    const fixture = TestBed.createComponent(ExpensesPageComponent);
    const text = () => { fixture.detectChanges(); return fixture.nativeElement.textContent as string; };
    expect(text()).toContain('Cargando gastos');
    expect(text()).not.toContain('Registrar un gasto');
    months.next(['2026-11']);
    expect(text()).toContain('Cargando gastos');
    page.error(new Error('Unavailable'));
    expect(text()).toContain('Reintentar');
    expect(text()).not.toContain('Registrar un gasto');
  });
});
