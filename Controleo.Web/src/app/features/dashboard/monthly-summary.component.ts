import { CurrencyPipe } from '@angular/common';
import { Component, Input } from '@angular/core';
import { RouterLink } from '@angular/router';

@Component({
  selector: 'app-monthly-summary',
  imports: [CurrencyPipe, RouterLink],
  template: `
    <article class="summary" aria-labelledby="summary-title">
      <header>
        <h2 id="summary-title">Resumen de {{ month }}</h2>
        <a routerLink="/presupuestos">Ajustar presupuestos <span aria-hidden="true">→</span></a>
      </header>
      <dl>
        <div class="total"><dt>Gasto total</dt><dd>{{ total | currency:'COP':'symbol-narrow':'1.0-0' }}</dd></div>
        <div><dt>Mes anterior</dt><dd>{{ previous === null ? 'Sin datos' : (previous | currency:'COP':'symbol-narrow':'1.0-0') }}</dd></div>
        @if (change) {
          <div><dt>Mayor cambio por categoría</dt><dd>{{ change.category }}
            <span class="difference">{{ change.amount > 0 ? '+' : '' }}{{ change.amount | currency:'COP':'symbol-narrow':'1.0-0' }}</span>
          </dd></div>
        } @else if (previous !== null) {
          <div><dt>Variación por categoría</dt><dd>Sin cambios</dd></div>
        }
      </dl>
    </article>
  `,
  styleUrl: './monthly-summary.component.scss'
})
export class MonthlySummaryComponent {
  @Input({ required: true }) month!: string;
  @Input({ required: true }) total!: number;
  @Input() previous: number | null = null;
  @Input() change: { category: string; amount: number } | null = null;
}
