import { DOCUMENT } from '@angular/common';
import { ChangeDetectionStrategy, Component, effect, inject, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatToolbarModule } from '@angular/material/toolbar';
import { Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { SessionService } from './core/session.service';

export type ThemeMode = 'system' | 'light' | 'dark';
const THEME_KEY = 'hrm-dashboard-theme';
const NEXT_THEME: Readonly<Record<ThemeMode, ThemeMode>> = { system: 'light', light: 'dark', dark: 'system' };
const THEME_LABEL: Readonly<Record<ThemeMode, string>> = { system: 'Giao diện: theo hệ thống', light: 'Giao diện: sáng', dark: 'Giao diện: tối' };

@Component({
  selector: 'hrm-root',
  imports: [MatButtonModule, MatToolbarModule, RouterLink, RouterLinkActive, RouterOutlet],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <a class="skip" href="#main">Bỏ qua tới nội dung</a>
    <mat-toolbar class="bar">
      <span class="brand">HRM AI</span>
      @if (session.signedIn()) {
        <nav class="nav" aria-label="Điều hướng chính">
          <a mat-button routerLink="/requests" routerLinkActive="active" ariaCurrentWhenActive="page">Yêu cầu</a>
          <a mat-button routerLink="/approvals" routerLinkActive="active" ariaCurrentWhenActive="page">Cần duyệt</a>
          <a mat-button routerLink="/cost" routerLinkActive="active" ariaCurrentWhenActive="page">Chi phí</a>
        </nav>
      }
      <span class="spacer"></span>
      <button mat-button type="button" (click)="cycleTheme()" [attr.aria-label]="themeLabel()">
        {{ themeLabel() }}
      </button>
      @if (session.signedIn()) {
        <button mat-stroked-button type="button" (click)="signOut()">Đăng xuất</button>
      }
    </mat-toolbar>
    <main id="main" class="content" tabindex="-1">
      <router-outlet />
    </main>
  `,
  styles: `
    .bar { position: sticky; top: 0; z-index: 2; gap: 0.5rem; flex-wrap: wrap; height: auto; min-height: 56px; }
    .brand { font-weight: 700; margin-right: 0.5rem; }
    .nav { display: flex; flex-wrap: wrap; gap: 0.25rem; }
    .nav .active { background: var(--mat-sys-secondary-container); color: var(--mat-sys-on-secondary-container); }
    .spacer { flex: 1 1 auto; }
    .content { display: block; max-width: 72rem; margin: 0 auto; padding: 1rem; outline: none; }
    .skip { position: absolute; left: -999px; top: 0; }
    .skip:focus { left: 0.5rem; z-index: 10; padding: 0.5rem; background: var(--mat-sys-surface); }
  `,
})
export class App {
  protected readonly session = inject(SessionService);
  private readonly router = inject(Router);
  private readonly doc = inject(DOCUMENT);

  readonly theme = signal<ThemeMode>(readTheme());
  readonly themeLabel = () => THEME_LABEL[this.theme()];

  constructor() {
    effect(() => {
      const mode = this.theme();
      // `color-scheme` điều khiển light-dark() trong theme Material; 'system' theo prefers-color-scheme.
      this.doc.documentElement.style.colorScheme = mode === 'system' ? 'light dark' : mode;
      try {
        localStorage.setItem(THEME_KEY, mode); // chỉ lưu lựa chọn giao diện, không lưu dữ liệu phiên
      } catch {
        /* storage bị chặn: giữ trong bộ nhớ */
      }
    });
  }

  cycleTheme(): void {
    this.theme.update((m) => NEXT_THEME[m]);
  }

  signOut(): void {
    this.session.signOut();
    void this.router.navigateByUrl('/login');
  }
}

function readTheme(): ThemeMode {
  try {
    const saved = localStorage.getItem(THEME_KEY);
    return saved === 'light' || saved === 'dark' ? saved : 'system';
  } catch {
    return 'system';
  }
}
