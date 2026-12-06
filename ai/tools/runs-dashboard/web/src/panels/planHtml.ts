import { marked } from 'marked';

// Plans are written by AIs from repository content, so treat the rendered HTML as untrusted.
const BLOCKED_ELEMENTS =
    'script, style, iframe, frame, frameset, object, embed, link, meta, base, form, input, button, textarea, select, svg, math, template';
const BLOCKED_ATTRIBUTES = /^(on|srcdoc$|formaction$|style$|action$)/i;
const URL_ATTRIBUTES = /^(href|src|xlink:href|poster|background|cite)$/i;
const SAFE_URL = /^(https?:|mailto:|#|\/|\.{0,2}\/|[^:]*$)/i;

/** True when a URL attribute value may stay: http(s), mailto, anchors and relative links only. */
export function isSafeUrl(value: string): boolean {
    // Browsers ignore control characters and whitespace inside a scheme ("java\tscript:"), so drop them first.
    // eslint-disable-next-line no-control-regex
    const compact = value.replace(/[\u0000- \u007f-\u009f]/g, '');
    return SAFE_URL.test(compact);
}

export function sanitizePlanHtml(html: string): string {
    const document = new DOMParser().parseFromString(html, 'text/html');
    document.querySelectorAll(BLOCKED_ELEMENTS).forEach((element) => element.remove());
    document.querySelectorAll('*').forEach((element) => {
        for (const attribute of [...element.attributes]) {
            if (BLOCKED_ATTRIBUTES.test(attribute.name)) element.removeAttribute(attribute.name);
            else if (URL_ATTRIBUTES.test(attribute.name) && !isSafeUrl(attribute.value))
                element.removeAttribute(attribute.name);
        }
        if (element.tagName === 'A') {
            element.setAttribute('rel', 'noopener noreferrer');
            element.setAttribute('target', '_blank');
        }
    });
    return document.body.innerHTML;
}

export async function renderPlan(markdown: string): Promise<string> {
    return sanitizePlanHtml(await marked.parse(markdown));
}
