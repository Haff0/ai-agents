import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { ActivatedRoute, Router } from '@angular/router';
import { ApiService } from '../../core/api.service';
import { describeError } from '../../core/api-error';
import { safeReturnUrl } from '../../core/auth.guard';
import { SessionService } from '../../core/session.service';

@Component({
  selector: 'hrm-login-page',
  imports: [FormsModule, MatButtonModule, MatCardModule, MatFormFieldModule, MatInputModule],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <mat-card class="login" appearance="outlined">
      <mat-card-header>
        <mat-card-title><h1>Đăng nhập dashboard</h1></mat-card-title>
        <mat-card-subtitle>Key chỉ giữ trong bộ nhớ của tab, tải lại trang phải nhập lại.</mat-card-subtitle>
      </mat-card-header>
      <mat-card-content>
        <form (ngSubmit)="submit()" #form="ngForm">
          <mat-form-field appearance="outline">
            <mat-label>API key</mat-label>
            <input
              matInput
              name="apiKey"
              type="password"
              autocomplete="off"
              required
              [(ngModel)]="apiKey"
              [disabled]="busy()"
            />
          </mat-form-field>
          @if (error()) {
            <p class="error" role="alert">{{ error() }}</p>
          }
          <button mat-flat-button type="submit" [disabled]="busy() || !apiKey.trim()">
            {{ busy() ? 'Đang kiểm tra…' : 'Đăng nhập' }}
          </button>
        </form>
      </mat-card-content>
    </mat-card>
  `,
  styles: `
    .login { max-width: 28rem; margin: 3rem auto; }
    h1 { font: inherit; margin: 0; }
    form { display: flex; flex-direction: column; gap: 0.5rem; margin-top: 1rem; }
    .error { color: var(--mat-sys-error); margin: 0; }
  `,
})
export class LoginPage {
  private readonly api = inject(ApiService);
  private readonly session = inject(SessionService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);

  apiKey = '';
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);

  async submit(): Promise<void> {
    if (this.busy() || !this.apiKey.trim()) return;
    this.busy.set(true);
    this.error.set(null);
    try {
      this.session.signIn(this.apiKey);
      const page = await this.api.request('GET /api/v1/projects', { path: {}, query: { limit: 100 } });
      this.session.projects.set(page.items);
      this.apiKey = '';
      await this.router.navigateByUrl(safeReturnUrl(this.route.snapshot.queryParamMap.get('returnUrl')));
    } catch (e) {
      this.session.signOut();
      this.error.set(describeError(e));
    } finally {
      this.busy.set(false);
    }
  }
}
