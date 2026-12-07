import { Component, inject } from '@angular/core';
import { RouterOutlet, Routes } from '@angular/router';
import { requireMode } from './core';
import { AuthPage, Landing, PublicInfo } from './public';
import { Pwa } from './pwa';
import { Analytics } from './analytics';
import { AppUpdatePrompt } from './app-update-prompt';

@Component({
  selector: 'fcm-root',
  imports: [RouterOutlet, AppUpdatePrompt],
  template: `
    <a class="skip-link" href="#main-content">Skip to content</a>
    <router-outlet />
    <fcm-app-update-prompt />
  `,
})
export class App {
  constructor() {
    inject(Pwa);
    inject(Analytics);
  }
}

export const routes: Routes = [
  { path: '', pathMatch: 'full', component: Landing },
  { path: 'login', component: AuthPage, data: { kind: 'login' } },
  { path: 'register', component: AuthPage, data: { kind: 'register' } },
  { path: 'verify', component: AuthPage, data: { kind: 'verify' } },
  { path: 'resend-verification', component: AuthPage, data: { kind: 'resend' } },
  { path: 'forgot-password', component: AuthPage, data: { kind: 'forgot' } },
  { path: 'reset-password', component: AuthPage, data: { kind: 'reset' } },
  { path: 'password-help', loadComponent: () => import('./password-help').then(m => m.PasswordHelp) },
  { path: 'use-temporary-password', data: { temporary: true }, loadComponent: () => import('./password-form').then(m => m.PasswordForm) },
  { path: 'privacy', component: PublicInfo, data: { kind: 'privacy' } },
  { path: 'help', component: PublicInfo, data: { kind: 'help' } },
  { path: 'admin/login', component: AuthPage, data: { kind: 'admin' } },
  { path: 'account/status', canActivate: [requireMode('limited', 'main')], loadComponent: () => import('./account-status').then(m => m.AccountStatus) },
  { path: 'account/support', canActivate: [requireMode('limited', 'main')], loadComponent: () => import('./support-portal').then(m => m.SupportPortal) },
  { path: 'account/password', canActivate: [requireMode('limited', 'main')], loadComponent: () => import('./password-form').then(m => m.PasswordForm) },
  {
    path: 'app', canActivate: [requireMode('main')], canActivateChild: [requireMode('main')],
    loadComponent: () => import('./shell').then(m => m.Shell),
    children: [
      { path: '', pathMatch: 'full', data: { page: 'overview' }, loadComponent: () => import('./workspace').then(m => m.Workspace) },
      { path: 'friends', data: { page: 'friends' }, loadComponent: () => import('./workspace').then(m => m.Workspace) },
      { path: 'requests', data: { page: 'friends' }, loadComponent: () => import('./workspace').then(m => m.Workspace) },
      { path: 'search', data: { page: 'search' }, loadComponent: () => import('./workspace').then(m => m.Workspace) },
      { path: 'chats', data: { page: 'chats' }, loadComponent: () => import('./chat').then(m => m.Chat) },
      { path: 'chats/:id', data: { page: 'chats' }, loadComponent: () => import('./chat').then(m => m.Chat) },
      { path: 'groups', data: { page: 'groups' }, loadComponent: () => import('./chat').then(m => m.Chat) },
      { path: 'games', loadComponent: () => import('./games').then(m => m.Games) },
      { path: 'games/:id', loadComponent: () => import('./games').then(m => m.Games) },
      { path: 'join/:code', loadComponent: () => import('./games').then(m => m.Games) },
      { path: 'game-stats', data: { page: 'stats' }, loadComponent: () => import('./games').then(m => m.Games) },
      { path: 'invitations', data: { page: 'invitations' }, loadComponent: () => import('./games').then(m => m.Games) },
      { path: 'wallet', loadComponent: () => import('./wallet').then(m => m.WalletPage) },
      { path: 'shop', loadComponent: () => import('./wallet-shop').then(m => m.WalletShopPage) },
      { path: 'challenges', loadComponent: () => import('./daily-challenges').then(m => m.DailyChallengesPage) },
      { path: 'support', loadComponent: () => import('./support-portal').then(m => m.SupportPortal) },
      { path: 'peace', loadComponent: () => import('./peace-zone').then(m => m.PeaceZone) },
      { path: 'studio', loadComponent: () => import('./creative-studio').then(m => m.CreativeStudio) },
      { path: 'explore', loadComponent: () => import('./explore').then(m => m.Explore) },
      { path: 'planner', loadComponent: () => import('./planner').then(m => m.Planner) },
      { path: 'roadmap', loadComponent: () => import('./roadmap').then(m => m.Roadmap) },
      ...['notifications', 'activity', 'privacy', 'devices', 'profile', 'appearance', 'notification-settings', 'blocked', 'help']
        .map(page => ({ path: page, data: { page }, loadComponent: () => import('./workspace').then(m => m.Workspace) })),
    ],
  },
  {
    path: 'demo', canActivate: [requireMode('demo')], canActivateChild: [requireMode('demo')],
    loadComponent: () => import('./shell').then(m => m.Shell),
    children: [
      { path: '', pathMatch: 'full', loadComponent: () => import('./games').then(m => m.Games) },
      { path: 'games/:id', loadComponent: () => import('./games').then(m => m.Games) },
      { path: 'join/:code', loadComponent: () => import('./games').then(m => m.Games) },
      { path: 'game-stats', data: { page: 'stats' }, loadComponent: () => import('./games').then(m => m.Games) },
      { path: 'invitations', data: { page: 'invitations' }, loadComponent: () => import('./games').then(m => m.Games) },
      { path: 'wallet', loadComponent: () => import('./wallet').then(m => m.WalletPage) },
    ],
  },
  {
    path: 'join/:code', canActivate: [requireMode('main', 'demo')],
    loadComponent: () => import('./games').then(m => m.RoomRedirect),
  },
  {
    path: 'admin', canActivate: [requireMode('admin')], canActivateChild: [requireMode('admin')],
    loadComponent: () => import('./shell').then(m => m.Shell),
    children: [
      { path: '', pathMatch: 'full', data: { page: 'overview' }, loadComponent: () => import('./admin').then(m => m.Admin) },
      { path: 'tickets', data: { staff: true }, loadComponent: () => import('./support-portal').then(m => m.SupportPortal) },
      { path: 'password-recovery', loadComponent: () => import('./password-recovery-admin').then(m => m.PasswordRecoveryAdmin) },
      ...['users', 'support', 'health', 'profile', 'elevate', 'games'].map(page => ({
        path: page, data: { page }, loadComponent: () => import('./admin').then(m => m.Admin),
      })),
    ],
  },
  {
    path: 'super-admin', canActivate: [requireMode('super')], canActivateChild: [requireMode('super')],
    loadComponent: () => import('./shell').then(m => m.Shell),
    children: [
      { path: '', pathMatch: 'full', data: { page: 'overview' }, loadComponent: () => import('./admin').then(m => m.Admin) },
      { path: 'users/:id', data: { page: 'investigation' }, loadComponent: () => import('./admin').then(m => m.Admin) },
      { path: 'tickets', data: { staff: true }, loadComponent: () => import('./support-portal').then(m => m.SupportPortal) },
      { path: 'password-recovery', loadComponent: () => import('./password-recovery-admin').then(m => m.PasswordRecoveryAdmin) },
      { path: 'privacy-requests', loadComponent: () => import('./erasure-review').then(m => m.ErasureReview) },
      { path: 'wallet', loadComponent: () => import('./wallet-admin').then(m => m.WalletAdminPage) },
      { path: 'roadmap', data: { staff: true }, loadComponent: () => import('./roadmap').then(m => m.Roadmap) },
      { path: 'groups', loadComponent: () => import('./super-operations').then(m => m.GroupModeration) },
      { path: 'settings', loadComponent: () => import('./super-operations').then(m => m.PlatformSettings) },
      ...['users', 'support', 'health', 'profile', 'audit', 'games', 'admins'].map(page => ({
        path: page, data: { page }, loadComponent: () => import('./admin').then(m => m.Admin),
      })),
    ],
  },
  { path: '**', component: PublicInfo, data: { kind: 'not-found' } },
];
