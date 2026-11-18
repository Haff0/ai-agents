import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import type {
  Hrm_Contracts_WorkRequests_DispatchPackageInfo as PackageInfo,
  Hrm_Contracts_WorkRequests_DispatchReportInfo as DispatchReportInfo,
} from '@hrm/api';
import { StatusBadge } from '../../shared/status-badge';

const COL_W = 220;
const ROW_H = 84;
const NODE_W = 184;
const NODE_H = 60;
const PAD = 12;

export interface DagNode {
  readonly id: string;
  readonly label: string;
  readonly status: string;
  readonly detail: string;
  readonly x: number;
  readonly y: number;
}

export interface DagEdge {
  readonly from: string;
  readonly to: string;
  readonly path: string;
}

/**
 * Bố cục DAG: cột = tầng (`levels` của báo cáo, package nào thiếu tầng thì xếp theo độ sâu phụ thuộc), hàng = thứ tự
 * trong tầng; cạnh đi từ cạnh phải package phụ thuộc tới cạnh trái package dùng nó.
 */
export function layoutDag(report: Pick<DispatchReportInfo, 'levels' | 'packages'>): {
  nodes: DagNode[];
  edges: DagEdge[];
  width: number;
  height: number;
} {
  const packages = new Map((report.packages ?? []).map((p) => [p.id ?? '', p]));
  const levelOf = new Map<string, number>();
  (report.levels ?? []).forEach((level, i) => level.forEach((id) => levelOf.set(id, i)));
  const depth = (id: string, seen = new Set<string>()): number => {
    const known = levelOf.get(id);
    if (known !== undefined) return known;
    if (seen.has(id)) return 0; // vòng phụ thuộc (không nên xảy ra): tránh lặp vô hạn
    seen.add(id);
    const deps = packages.get(id)?.dependsOn ?? [];
    const d = deps.length === 0 ? 0 : Math.max(...deps.map((x) => depth(x, seen))) + 1;
    levelOf.set(id, d);
    return d;
  };
  for (const id of packages.keys()) depth(id);

  const columns: string[][] = [];
  for (const [id, level] of levelOf) (columns[level] ??= []).push(id);
  const nodes: DagNode[] = [];
  columns.forEach((ids, col) =>
    (ids ?? []).forEach((id, row) => {
      const p = packages.get(id);
      nodes.push({
        id,
        label: p?.title ? `${id} · ${p.title}` : id,
        status: p?.status ?? 'Unknown',
        detail: [p?.tier, p?.cli].filter(Boolean).join(' · '),
        x: PAD + col * COL_W,
        y: PAD + row * ROW_H,
      });
    }),
  );
  const at = new Map(nodes.map((n) => [n.id, n]));
  const edges: DagEdge[] = [];
  for (const node of nodes)
    for (const dep of packages.get(node.id)?.dependsOn ?? []) {
      const from = at.get(dep);
      if (!from) continue;
      const x1 = from.x + NODE_W;
      const y1 = from.y + NODE_H / 2;
      const x2 = node.x;
      const y2 = node.y + NODE_H / 2;
      const mid = (x1 + x2) / 2;
      edges.push({ from: dep, to: node.id, path: `M${x1},${y1} C${mid},${y1} ${mid},${y2} ${x2},${y2}` });
    }
  const width = PAD * 2 + Math.max(1, columns.length) * COL_W - (COL_W - NODE_W);
  const height = PAD * 2 + Math.max(1, ...columns.map((c) => c?.length ?? 0)) * ROW_H - (ROW_H - NODE_H);
  return { nodes, edges, width, height };
}

const TONE: Readonly<Record<string, string>> = {
  Accepted: 'ok',
  Completed: 'ok',
  Blocked: 'wait',
  Running: 'running',
  Pending: 'queued',
  Rejected: 'bad',
  Failed: 'bad',
  Cancelled: 'bad',
};

@Component({
  selector: 'hrm-dispatch-dag',
  imports: [StatusBadge],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="summary">
      <span>Plan <strong>{{ report().planId }}</strong></span>
      <hrm-status-badge [status]="report().status ?? 'Unknown'" />
      <span>{{ report().packages?.length ?? 0 }} package · song song tối đa {{ report().peakParallel }}/{{ report().maxParallel }}</span>
      @if (report().buildPassed !== null && report().buildPassed !== undefined) {
        <span>Build/test nhánh tích hợp: {{ report().buildPassed ? 'đạt' : 'không đạt' }}</span>
      }
      @if (blocked().length) {
        <span class="blocked" role="note">Package bị chặn: {{ blocked().join(', ') }}</span>
      }
    </div>
    <div class="canvas" tabindex="0" role="group" aria-label="Sơ đồ phụ thuộc package (cuộn ngang nếu rộng)">
      <svg [attr.width]="layout().width" [attr.height]="layout().height" [attr.viewBox]="viewBox()" aria-hidden="true">
        <defs>
          <marker id="hrm-dag-arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="7" markerHeight="7" orient="auto-start-reverse">
            <path d="M0,0 L10,5 L0,10 z" class="arrow" />
          </marker>
        </defs>
        @for (e of layout().edges; track e.from + '>' + e.to) {
          <path class="edge" [attr.d]="e.path" marker-end="url(#hrm-dag-arrow)" />
        }
        @for (n of layout().nodes; track n.id) {
          <g [attr.transform]="'translate(' + n.x + ',' + n.y + ')'" [attr.class]="'node ' + tone(n.status)">
            <rect [attr.width]="nodeW" [attr.height]="nodeH" rx="10" />
            <text x="10" y="22" class="label">{{ clip(n.label, 24) }}</text>
            <text x="10" y="44" class="sub">{{ n.status }}@if (n.detail) { · {{ n.detail }} }</text>
            <title>{{ n.label }} — {{ n.status }}</title>
          </g>
        }
      </svg>
    </div>
    <ul class="list" aria-label="Danh sách package">
      @for (p of report().packages ?? []; track p.id) {
        <li>
          <strong>{{ p.id }}</strong> {{ p.title }} · <hrm-status-badge [status]="p.status ?? 'Unknown'" />
          @if (p.dependsOn?.length) { · phụ thuộc {{ p.dependsOn?.join(', ') }} }
          · {{ p.runs }} lần chạy, {{ p.escalations }} lần leo thang, merge {{ p.merge }}
          @if (p.findings) { · {{ p.findings }} finding }
          @if (p.reason) { <div class="reason">{{ p.reason }}</div> }
        </li>
      }
    </ul>
  `,
  styles: `
    :host { display: block; }
    .summary { display: flex; flex-wrap: wrap; gap: 0.5rem 1rem; align-items: center; margin-bottom: 0.5rem; }
    .blocked { color: var(--hrm-tone-wait); font-weight: 600; }
    .canvas { overflow: auto; max-width: 100%; border: 1px solid var(--mat-sys-outline-variant); border-radius: 12px;
      background: var(--mat-sys-surface-container-low); }
    svg { display: block; }
    .edge { fill: none; stroke: var(--mat-sys-outline); stroke-width: 1.5; }
    .arrow { fill: var(--mat-sys-outline); }
    .node rect { fill: var(--mat-sys-surface); stroke: currentColor; stroke-width: 2; }
    .node text { fill: var(--mat-sys-on-surface); font-size: 12px; }
    .node .label { font-weight: 600; }
    .node .sub { fill: currentColor; }
    .node.ok { color: var(--hrm-tone-ok); }
    .node.wait { color: var(--hrm-tone-wait); }
    .node.wait rect { stroke-width: 3; stroke-dasharray: 6 3; }
    .node.running { color: var(--hrm-tone-running); }
    .node.queued { color: var(--hrm-tone-queued); }
    .node.bad { color: var(--hrm-tone-bad); }
    .node.neutral { color: var(--mat-sys-outline); }
    .list { padding-left: 1.2rem; font-size: 0.9rem; }
    .list li { margin: 0.35rem 0; }
    .reason { white-space: pre-wrap; overflow-wrap: anywhere; color: var(--mat-sys-on-surface-variant); }
  `,
})
export class DispatchDagComponent {
  readonly report = input.required<DispatchReportInfo>();
  readonly nodeW = NODE_W;
  readonly nodeH = NODE_H;

  readonly layout = computed(() => layoutDag(this.report()));
  readonly viewBox = computed(() => `0 0 ${this.layout().width} ${this.layout().height}`);
  readonly blocked = computed(() =>
    (this.report().packages ?? []).filter((p: PackageInfo) => p.status === 'Blocked').map((p) => p.id ?? ''),
  );

  tone(status: string): string {
    return TONE[status] ?? 'neutral';
  }

  clip(text: string, max: number): string {
    return text.length > max ? text.slice(0, max - 1) + '…' : text;
  }
}
