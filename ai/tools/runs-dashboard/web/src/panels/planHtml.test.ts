import { describe, expect, it } from 'vitest';
import { sanitizePlanHtml } from './planHtml';

describe('sanitizePlanHtml', () => {
    it('removes scripts, event handlers, and javascript URLs', () => {
        const result = sanitizePlanHtml(
            '<script>alert(1)</script><a href="javascript:alert(1)" onclick="x()">x</a>',
        );
        expect(result).not.toMatch(/script|onclick|javascript:/i);
        expect(result).toContain('>x</a>');
    });

    it('removes embedding elements and dangerous attributes', () => {
        const result = sanitizePlanHtml(
            '<iframe srcdoc="<b>x</b>"></iframe><object data="x"></object><embed src="x">' +
                '<svg><a href="#">s</a></svg><form action="/x"><button formaction="/y">b</button></form>' +
                '<p style="color:red">kept</p>',
        );
        expect(result).not.toMatch(/iframe|object|embed|svg|form|button|srcdoc|style=/i);
        expect(result).toContain('kept');
    });

    it('drops obfuscated script URLs but keeps safe links', () => {
        const result = sanitizePlanHtml(
            '<a href="java&#x09;script:alert(1)">a</a><a href=" JaVaScRiPt:alert(1)">b</a>' +
                '<img src="data:text/html,x"><a href="https://example.com/x">c</a><a href="#step-2">d</a>' +
                '<a href="docs/plan.md">e</a>',
        );
        expect(result).not.toMatch(/javascript|data:/i);
        expect(result).toContain('href="https://example.com/x"');
        expect(result).toContain('href="#step-2"');
        expect(result).toContain('href="docs/plan.md"');
        expect(result).toContain('rel="noopener noreferrer"');
    });
});
