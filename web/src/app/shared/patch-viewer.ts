import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';

type Kind = 'add' | 'del' | 'hunk' | 'file' | 'ctx';

/** Hiển thị unified diff từng dòng bằng interpolation (Angular escape) — không bao giờ dựng HTML từ nội dung patch. */
@Component({
  selector: 'hrm-patch-viewer',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="patch" role="region" [attr.aria-label]="label()" tabindex="0">
      @for (line of lines(); track $index) {
        <div class="line" [class]="'line ' + line.kind"><span class="sign" aria-hidden="true">{{ line.sign }}</span>{{ line.text }}</div>
      }
    </div>
  `,
  styles: `
    .patch { font-family: ui-monospace, Consolas, monospace; font-size: 0.8rem; overflow: auto; max-height: 32rem;
      border: 1px solid var(--mat-sys-outline-variant); border-radius: 8px; padding: 0.5rem 0; }
    .line { white-space: pre; padding: 0 0.75rem; min-height: 1.2em; }
    .sign { display: inline-block; width: 1.2em; user-select: none; }
    .add { background: color-mix(in srgb, var(--hrm-tone-ok) 16%, transparent); }
    .del { background: color-mix(in srgb, var(--hrm-tone-bad) 16%, transparent); }
    .hunk { color: var(--hrm-tone-queued); }
    .file { font-weight: 700; }
  `,
})
export class PatchViewer {
  readonly patch = input.required<string>();
  readonly label = input('Patch');

  readonly lines = computed(() =>
    this.patch()
      .split(/\r?\n/)
      .map((raw) => {
        const kind: Kind = raw.startsWith('+++') || raw.startsWith('---') || raw.startsWith('diff ')
          ? 'file'
          : raw.startsWith('@@')
            ? 'hunk'
            : raw.startsWith('+')
              ? 'add'
              : raw.startsWith('-')
                ? 'del'
                : 'ctx';
        const signed = kind === 'add' || kind === 'del';
        return { kind, sign: signed ? raw[0] : '', text: signed ? raw.slice(1) : raw };
      }),
  );
}
