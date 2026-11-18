import { TestBed } from '@angular/core/testing';
import type { Hrm_Contracts_WorkRequests_DispatchReportInfo as DispatchReportInfo } from '@hrm/api';
import { DispatchDagComponent, layoutDag } from './dispatch-dag.component';

const XSS = '<script>alert(1)</script>';

export const SAMPLE_REPORT: DispatchReportInfo = {
  workRequestId: 'w1',
  planId: '009',
  status: 'Incomplete',
  green: false,
  maxParallel: 2,
  peakParallel: 2,
  buildPassed: false,
  levels: [['A'], ['B', 'D'], ['C']],
  packages: [
    { id: 'A', title: 'Schema', status: 'Accepted', dependsOn: [], tier: 'T2', cli: 'claude', runs: 1, escalations: 0, merge: 'merged', findings: 0 },
    { id: 'B', title: 'API', status: 'Accepted', dependsOn: ['A'], runs: 1, escalations: 0, merge: 'merged', findings: 0 },
    { id: 'D', title: 'Docs', status: 'Rejected', dependsOn: ['A'], runs: 2, escalations: 1, merge: 'not-merged', findings: 2 },
    { id: 'C', title: 'UI ' + XSS, status: 'Blocked', dependsOn: ['B', 'D'], runs: 1, escalations: 0, merge: 'not-merged', findings: 0, reason: 'needs human ' + XSS },
  ],
};

describe('layoutDag', () => {
  it('places packages in level columns and draws one edge per dependency', () => {
    const { nodes, edges, width, height } = layoutDag(SAMPLE_REPORT);
    const x = (id: string) => nodes.find((n) => n.id === id)!.x;
    expect(x('A')).toBeLessThan(x('B'));
    expect(x('B')).toBe(x('D'));
    expect(x('D')).toBeLessThan(x('C'));
    expect(edges.map((e) => `${e.from}>${e.to}`).sort()).toEqual(['A>B', 'A>D', 'B>C', 'D>C']);
    expect(width).toBeGreaterThan(3 * 180);
    expect(height).toBeGreaterThan(2 * 60);
  });

  it('derives a level from dependencies when the report has none and survives cycles', () => {
    const { nodes } = layoutDag({
      levels: [],
      packages: [
        { id: 'X', dependsOn: ['Y'] },
        { id: 'Y', dependsOn: [] },
        { id: 'P', dependsOn: ['Q'] },
        { id: 'Q', dependsOn: ['P'] },
      ],
    });
    expect(nodes.find((n) => n.id === 'X')!.x).toBeGreaterThan(nodes.find((n) => n.id === 'Y')!.x);
    expect(nodes.length).toBe(4);
  });
});

describe('DispatchDagComponent', () => {
  it('highlights blocked packages and renders titles and reasons as text', () => {
    const fixture = TestBed.createComponent(DispatchDagComponent);
    fixture.componentRef.setInput('report', SAMPLE_REPORT);
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;

    expect(el.querySelector('.blocked')?.textContent).toContain('Package bị chặn: C');
    expect(el.querySelectorAll('svg .node').length).toBe(4);
    expect(el.querySelectorAll('svg .edge').length).toBe(4);
    expect(el.querySelector('svg .node.wait title')?.textContent).toContain('C · UI ' + XSS);
    expect(el.querySelector('.reason')?.textContent).toBe('needs human ' + XSS);
    expect(el.querySelector('script')).toBeNull();
    expect(el.textContent).toContain('2 finding');
  });
});
