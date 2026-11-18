import { Routes } from '@angular/router';
import { authGuard } from './core/auth.guard';

export const routes: Routes = [
  {
    path: 'login',
    title: 'Đăng nhập · HRM AI',
    loadComponent: () => import('./features/login/login.page').then((m) => m.LoginPage),
  },
  {
    path: 'requests',
    title: 'Yêu cầu · HRM AI',
    canActivate: [authGuard],
    loadComponent: () =>
      import('./features/work-requests/work-request-list.page').then((m) => m.WorkRequestListPage),
  },
  {
    path: 'requests/:id',
    title: 'Chi tiết yêu cầu · HRM AI',
    canActivate: [authGuard],
    loadComponent: () =>
      import('./features/work-requests/work-request-detail.page').then((m) => m.WorkRequestDetailPage),
  },
  {
    path: 'approvals',
    title: 'Cần duyệt · HRM AI',
    canActivate: [authGuard],
    loadComponent: () => import('./features/approvals/approval-queue.page').then((m) => m.ApprovalQueuePage),
  },
  {
    path: 'cost',
    title: 'Chi phí · HRM AI',
    canActivate: [authGuard],
    loadComponent: () => import('./features/cost/cost.page').then((m) => m.CostPage),
  },
  { path: '', pathMatch: 'full', redirectTo: 'requests' },
  { path: '**', redirectTo: 'requests' },
];
