import { Component } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { finalize } from 'rxjs';
import { AuthService } from '../../../core/services/auth.service';
import { ApiService } from '../../../core/services/api.service';
import { NotificationService } from '../../../core/services/notification.service';
import { ExpenseEntryRequest, MovementTypeConfig, PaymentMethodConfig } from '../../../core/models/api.models';
import { SelectorModalComponent, SelectorOptionItem } from '../../../shared/ui/selector-modal/selector-modal.component';
import { CustomDateInputComponent } from '../../../shared/ui/custom-date-input/custom-date-input.component';
import {
  resolveMovementColor,
  resolveMovementIcon,
  resolvePaymentIcon,
  resolvePaymentStyle
} from '../../../core/utils/catalog-visual.utils';

@Component({
  selector: 'app-register-page',
  imports: [CommonModule, ReactiveFormsModule, SelectorModalComponent, CustomDateInputComponent],
  templateUrl: './register-page.component.html',
  styleUrl: './register-page.component.scss'
})
export class RegisterPageComponent {
  movementTypes: string[] = [];
  paymentMethods: string[] = [];
  movementTypeConfigs: MovementTypeConfig[] = [];
  paymentMethodConfigs: PaymentMethodConfig[] = [];
  isSaving = false;
  selectorOpen = false;
  selectorTitle = '';
  selectorItems: SelectorOptionItem[] = [];
  selectorValue = '';
  selectorContext: 'movementType' | 'paymentMethod' | null = null;

  recentCategories: string[] = [];
  recentPayments: string[] = [];
  editingId = '';
  lastSaved?: { id: string; value: ExpenseEntryRequest };

  get missingField(): string {
    if (this.form.controls.amount.invalid) return 'Introduce un monto mayor que cero.';
    if (!this.form.controls.description.value.trim()) return 'Escribe una descripción.';
    if (!this.form.controls.movementType.value) return 'Elige una categoría.';
    if (!this.form.controls.paymentMethod.value) return 'Elige un medio de pago.';
    return 'Revisa la fecha y los datos del gasto.';
  }

  editLast(): void {
    if (!this.lastSaved) return;
    this.editingId = this.lastSaved.id;
    this.form.patchValue(this.lastSaved.value);
  }

  readonly form;

  constructor(
    private readonly auth: AuthService,
    private readonly fb: FormBuilder,
    private readonly api: ApiService,
    private readonly notify: NotificationService
  ) {
    this.form = this.fb.nonNullable.group({
      date: [new Date().toISOString().slice(0, 10), Validators.required],
      description: ['', [Validators.required, Validators.maxLength(120)]],
      amount: [0, [Validators.required, Validators.min(0.01)]],
      movementType: ['', Validators.required],
      paymentMethod: ['', Validators.required]
    });

    this.loadInitialData();
  }

  get amountPreview(): number {
    return Number(this.form.controls.amount.value) || 0;
  }

  get descriptionPreview(): string {
    return this.form.controls.description.value?.trim() || '—';
  }

  get movementTypePreview(): string {
    return this.form.controls.movementType.value || '—';
  }

  get paymentMethodPreview(): string {
    return this.form.controls.paymentMethod.value || '—';
  }

  get movementTypeColor(): string {
    const selectedType = this.form.controls.movementType.value;
    if (selectedType) {
      return this.colorForMovementType(selectedType);
    }

    return this.amountPreview > 0 ? 'var(--danger)' : 'var(--accent)';
  }

  get movementTypeSelectionLabel(): string {
    const value = this.form.controls.movementType.value;
    if (!value) {
      return 'Seleccionar tipo';
    }

    return `${this.iconForMovementType(value)} ${value}`;
  }

  get paymentMethodSelectionLabel(): string {
    const value = this.form.controls.paymentMethod.value;
    if (!value) {
      return 'Seleccionar medio';
    }

    return `${this.iconForPaymentMethod(value)} ${value}`;
  }

  openMovementTypeSelector(): void {
    this.openSelector(
      'movementType',
      'Tipo de movimiento',
      this.buildMovementTypeSelectorItems(),
      this.form.controls.movementType.value || ''
    );
  }

  openPaymentMethodSelector(): void {
    this.openSelector(
      'paymentMethod',
      'Medio de pago',
      this.buildPaymentMethodSelectorItems(),
      this.form.controls.paymentMethod.value || ''
    );
  }

  closeSelector(): void {
    this.selectorOpen = false;
    this.selectorContext = null;
  }

  selectOption(value: string): void {
    if (this.selectorContext === 'movementType') {
      this.form.patchValue({ movementType: value });
    }

    if (this.selectorContext === 'paymentMethod') {
      this.form.patchValue({ paymentMethod: value });
    }

    this.closeSelector();
  }

  onAmountFocus(event: FocusEvent): void {
    const target = event.target as HTMLInputElement | null;
    if (!target) {
      return;
    }

    if (target.value === '0') {
      target.value = '';
      target.dispatchEvent(new Event('input', { bubbles: true }));
    }
  }

  onAmountBlur(event: FocusEvent): void {
    const target = event.target as HTMLInputElement | null;
    if (!target) {
      return;
    }

    if (!target.value.trim()) {
      target.value = '0';
      target.dispatchEvent(new Event('input', { bubbles: true }));
    }
  }

  save(): void {
    if (this.form.invalid || this.isSaving) {
      this.notify.warning('Completa todos los campos.');
      return;
    }

    const value = this.form.getRawValue();
    const parsedAmount = Number(value.amount);
    if (!Number.isFinite(parsedAmount) || parsedAmount === 0) {
      this.notify.warning('El valor debe ser numérico y diferente de cero.');
      return;
    }

    if (!value.description.trim()) {
      this.notify.warning('Escribe una descripción.');
      return;
    }
    this.isSaving = true;

    const request = { ...value, description: value.description.trim(), amount: parsedAmount };
    const id = this.editingId;
    const userId = this.auth.currentUserId;
    const operation = id ? this.api.updateExpense(id, request) : this.api.saveExpense(request);
    operation.pipe(finalize(() => (this.isSaving = false)))
      .subscribe({
        next: result => {
          if (!result.isSuccess) { this.notify.error(result.message); return; }
          if (userId) {
            try {
              localStorage.setItem('controleo.entry.' + userId, JSON.stringify({
                movementType: request.movementType, paymentMethod: request.paymentMethod
              }));
            } catch { /* Storage may be unavailable in private browsing. */ }
          }
          const savedId = id || ('expenseId' in result && typeof result.expenseId === 'string' ? result.expenseId : '');
          this.lastSaved = savedId ? { id: savedId, value: request } : undefined;
          this.editingId = '';
          this.notify.success('Gasto guardado correctamente.');
          this.form.patchValue({ description: '', amount: 0 });
        },
        error: () => {
          this.notify.error('No fue posible guardar el gasto.');
        }
      });
  }

  private loadInitialData(): void {
    this.api.getCatalogs().subscribe({
      next: (catalog) => {
        this.movementTypes = catalog.movementTypes;
        this.paymentMethods = catalog.paymentMethods;
        this.movementTypeConfigs = catalog.movementTypeConfigs ?? [];
        this.paymentMethodConfigs = catalog.paymentMethodConfigs ?? [];
        this.api.getExpensesPage(this.form.controls.date.value.slice(0, 7), 1, 10).subscribe({
          next: page => {
            this.recentCategories = [...new Set(page.items.map(e => e.movementType))].filter(n => catalog.movementTypes.includes(n)).slice(0, 3);
            this.recentPayments = [...new Set(page.items.map(e => e.paymentMethod))].filter(n => catalog.paymentMethods.includes(n)).slice(0, 3);
          }, error: () => {}
        });
        let saved: Partial<ExpenseEntryRequest> = {};
        try {
          saved = JSON.parse(localStorage.getItem('controleo.entry.' + this.auth.currentUserId) ?? '{}') ?? {};
        } catch { /* Ignore stale or unavailable preferences. */ }
        this.form.patchValue({
          movementType: saved.movementType && catalog.movementTypes.includes(saved.movementType) ? saved.movementType : catalog.movementTypes[0] ?? '',
          paymentMethod: saved.paymentMethod && catalog.paymentMethods.includes(saved.paymentMethod) ? saved.paymentMethod : catalog.paymentMethods[0] ?? ''
        });
      },
      error: () => {
        this.notify.error('No fue posible cargar catálogos.');
      }
    });
  }

  private openSelector(
    context: 'movementType' | 'paymentMethod',
    title: string,
    optionItems: SelectorOptionItem[],
    currentValue: string
  ): void {
    this.selectorContext = context;
    this.selectorTitle = title;
    this.selectorItems = optionItems;
    this.selectorValue = currentValue;
    this.selectorOpen = true;
  }

  private buildMovementTypeSelectorItems(): SelectorOptionItem[] {
    return this.movementTypes.map((movementType) => ({
      value: movementType,
      label: movementType,
      icon: this.iconForMovementType(movementType),
      color: this.colorForMovementType(movementType)
    }));
  }

  private buildPaymentMethodSelectorItems(): SelectorOptionItem[] {
    return this.paymentMethods.map((paymentMethod) => {
      const style = this.styleForPaymentMethod(paymentMethod);

      return {
        value: paymentMethod,
        label: paymentMethod,
        icon: this.iconForPaymentMethod(paymentMethod),
        color: style.background,
        textColor: style.foreground
      };
    });
  }

  private iconForMovementType(movementType: string): string {
    return resolveMovementIcon(movementType, this.movementTypeConfigs);
  }

  private colorForMovementType(movementType: string): string {
    return resolveMovementColor(movementType, this.movementTypeConfigs);
  }

  private iconForPaymentMethod(paymentMethod: string): string {
    return resolvePaymentIcon(paymentMethod, this.paymentMethodConfigs);
  }

  private styleForPaymentMethod(paymentMethod: string): { background: string; foreground: string } {
    return resolvePaymentStyle(paymentMethod);
  }

}
