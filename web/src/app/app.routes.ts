import { Routes } from '@angular/router';

export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'documents' },
  { path: 'documents', loadComponent: () => import('./features/documents/documents-page').then((m) => m.DocumentsPage) },
  { path: 'templates', loadComponent: () => import('./features/templates/templates-page').then((m) => m.TemplatesPage) },
  { path: '**', redirectTo: 'documents' },
];
