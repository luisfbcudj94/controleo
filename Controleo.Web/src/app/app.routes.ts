import { Routes } from '@angular/router';
import { authChildGuard, adminGuard } from './core/guards/auth.guard';

export const routes: Routes = [
	{ path: 'login', loadComponent: () => import('./features/auth/login-page/login-page.component').then(m => m.LoginPageComponent) },
	{
		path: '',
		loadComponent: () => import('./shared/layout/app-shell/app-shell.component').then(m => m.AppShellComponent),
		canActivateChild: [authChildGuard],
		children: [
			{ path: '', pathMatch: 'full', redirectTo: 'registrar' },
			{ path: 'registrar', title: 'Registrar gasto', data: { crumb: 'Nuevo movimiento' }, loadComponent: () => import('./features/register/register-page/register-page.component').then(m => m.RegisterPageComponent) },
			{ path: 'gastos', title: 'Mis gastos', data: { crumb: 'Listado de movimientos' }, loadComponent: () => import('./features/expenses/expenses-page/expenses-page.component').then(m => m.ExpensesPageComponent) },
			{ path: 'dashboard', title: 'Dashboard', data: { crumb: 'Resumen general' }, loadComponent: () => import('./features/dashboard/dashboard-page/dashboard-page.component').then(m => m.DashboardPageComponent) },
			{ path: 'presupuestos', title: 'Presupuestos', data: { crumb: 'Metas por categoría' }, loadComponent: () => import('./features/budgets/budgets-page/budgets-page.component').then(m => m.BudgetsPageComponent) },
			{ path: 'recurrentes', title: 'Recurrentes', data: { crumb: 'Programación mensual' }, loadComponent: () => import('./features/recurring/recurring-page/recurring-page.component').then(m => m.RecurringPageComponent) },
			{ path: 'configuracion', title: 'Configuración', data: { crumb: 'Catálogos y preferencias' }, loadComponent: () => import('./features/settings/settings-page/settings-page.component').then(m => m.SettingsPageComponent) },
			{ path: 'metas', title: 'Metas de ahorro', data: { crumb: 'Progreso y aportes' }, loadComponent: () => import('./features/goals/goals-page/goals-page.component').then(m => m.GoalsPageComponent) },
			{ path: 'coach', title: 'Coach IA', data: { crumb: 'Asistente financiero' }, loadComponent: () => import('./features/money-coach/money-coach-page/money-coach-page.component').then(m => m.MoneyCoachPageComponent) },
			{ path: 'admin/usuarios', title: 'Administración', data: { crumb: 'Usuarios y permisos' }, loadComponent: () => import('./features/admin-users/admin-users-page/admin-users-page.component').then(m => m.AdminUsersPageComponent), canActivate: [adminGuard] }
		]
	},
	{ path: '**', redirectTo: 'login' }
];
