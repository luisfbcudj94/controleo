import { TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { ApiService } from '../../../core/services/api.service';
import { AuthService } from '../../../core/services/auth.service';
import { NotificationService } from '../../../core/services/notification.service';
import { RegisterPageComponent } from './register-page.component';

describe('RegisterPageComponent defaults', () => {
  it('restores only valid choices from the active account after saving', () => {
    const session = { currentUserId: 'test-entry-one' };
    const catalog = { movementTypes: ['Hogar', 'Salud'], paymentMethods: ['Banco', 'Efectivo'] };
    const api = {
      getCatalogs: () => of(catalog),
      getExpensesPage: () => of({ items: [] }),
      saveExpense: () => of({ isSuccess: true, expenseId: 'expense' })
    };
    TestBed.configureTestingModule({ providers: [
      { provide: ApiService, useValue: api }, { provide: AuthService, useValue: session },
      { provide: NotificationService, useValue: { success: () => {} } }
    ] });
    const open = () => TestBed.createComponent(RegisterPageComponent).componentInstance;
    try {
      const entry = open();
      entry.form.patchValue({ amount: 20, description: 'Café', movementType: 'Salud', paymentMethod: 'Efectivo' });
      entry.save();
      expect(open().form.controls.movementType.value).toBe('Salud');
      session.currentUserId = 'test-entry-two';
      expect(open().form.controls.paymentMethod.value).toBe('Banco');
      catalog.movementTypes = ['Transporte'];
      session.currentUserId = 'test-entry-one';
      const reopened = open();
      expect(reopened.form.controls.movementType.value).toBe('Transporte');
      expect(reopened.form.controls.paymentMethod.value).toBe('Efectivo');
    } finally {
      localStorage.removeItem('controleo.entry.test-entry-one');
    }
  });
});
