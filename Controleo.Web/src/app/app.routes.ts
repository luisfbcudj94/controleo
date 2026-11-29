import { Routes } from '@angular/router';
import { AppShellComponent } from './shared/layout/app-shell/app-shell.component';
import { RegisterPageComponent } from './features/register/register-page/register-page.component';
import { ExpensesPageComponent } from './features/expenses/expenses-page/expenses-page.component';
import { DashboardPageComponent } from './features/dashboard/dashboard-page/dashboard-page.component';
import { BudgetsPageComponent } from './features/budgets/budgets-page/budgets-page.component';
import { SettingsPageComponent } from './features/settings/settings-page/settings-page.component';
import { LoginPageComponent } from './features/auth/login-page/login-page.component';
import { RecurringPageComponent } from './features/recurring/recurring-page/recurring-page.component';
import { GoalsPageComponent } from './features/goals/goals-page/goals-page.component';
import { MoneyCoachPageComponent } from './features/money-coach/money-coach-page/money-coach-page.component';
import { authChildGuard, adminGuard } from './core/guards/auth.guard';
import { AdminUsersPageComponent } from './features/admin-users/admin-users-page/admin-users-page.component';

export const routes: Routes = [
	{ path: 'login', component: LoginPageComponent },
	{
		path: '',
		component: AppShellComponent,
		canActivateChild: [authChildGuard],
		children: [
			{ path: '', pathMatch: 'full', redirectTo: 'registrar' },
			{ path: 'registrar', title: 'Registrar gasto', data: { crumb: 'Nuevo movimiento' }, component: RegisterPageComponent },
			{ path: 'gastos', title: 'Mis gastos', data: { crumb: 'Listado de movimientos' }, component: ExpensesPageComponent },
			{ path: 'dashboard', title: 'Dashboard', data: { crumb: 'Resumen general' }, component: DashboardPageComponent },
			{ path: 'presupuestos', title: 'Presupuestos', data: { crumb: 'Metas por categoría' }, component: BudgetsPageComponent },
			{ path: 'recurrentes', title: 'Recurrentes', data: { crumb: 'Programación mensual' }, component: RecurringPageComponent },
			{ path: 'configuracion', title: 'Configuración', data: { crumb: 'Catálogos y preferencias' }, component: SettingsPageComponent },
			{ path: 'metas', title: 'Metas de ahorro', data: { crumb: 'Progreso y aportes' }, component: GoalsPageComponent },
			{ path: 'coach', title: 'Coach IA', data: { crumb: 'Asistente financiero' }, component: MoneyCoachPageComponent },
			{ path: 'admin/usuarios', title: 'Administración', data: { crumb: 'Usuarios y permisos' }, component: AdminUsersPageComponent, canActivate: [adminGuard] }
		]
	},
	{ path: '**', redirectTo: 'login' }
];
