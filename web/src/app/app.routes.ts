import { Routes } from '@angular/router';

export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'documents' },
  { path: 'documents', pathMatch: 'full', loadComponent: () => import('./features/documents/recent-page').then((m) => m.RecentPage) },
  { path: 'documents/search', loadComponent: () => import('./features/documents/search-page').then((m) => m.SearchPage) },
  { path: 'mail', loadComponent: () => import('./features/mail/mail-page').then((m) => m.MailPage) },
  { path: 'templates', loadComponent: () => import('./features/templates/templates-page').then((m) => m.TemplatesPage) },
  { path: 'portals', loadComponent: () => import('./features/portals/portals-page').then((m) => m.PortalsPage) },
  { path: 'rules', loadComponent: () => import('./features/rules/rules-page').then((m) => m.RulesPage) },
  { path: '**', redirectTo: 'documents' },
];
