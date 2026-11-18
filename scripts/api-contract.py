#!/usr/bin/env python3
"""Deterministic snapshot/client generation and conservative v1 compatibility policy. No network calls."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys

METHODS = {'get', 'put', 'post', 'delete', 'patch', 'options', 'head', 'trace'}
DOC_KEYS = {'description', 'summary', 'title', 'example', 'examples', 'externalDocs', 'deprecated'}


def load(path):
    value = json.loads(Path(path).read_text(encoding='utf-8-sig'))
    validate(value)
    return value


def resolve(document, value):
    seen = set()
    while isinstance(value, dict) and '$ref' in value:
        ref = value['$ref']
        if ref in seen or not ref.startswith('#/'):
            raise ValueError('Unsupported or cyclic non-schema reference: ' + ref)
        seen.add(ref)
        value = document
        for part in ref[2:].split('/'):
            value = value[part.replace('~1', '/').replace('~0', '~')]
    return value


def validate(document):
    if not str(document.get('openapi', '')).startswith('3.0.') or not document.get('info', {}).get('version'):
        raise ValueError('An OpenAPI 3.0 document with info.version is required.')
    if not document.get('paths'):
        raise ValueError('OpenAPI paths must not be empty.')
    ids = set()
    for path, item in document['paths'].items():
        if not path.startswith('/api/v1/'):
            raise ValueError('v1 snapshot contains a noncanonical path: ' + path)
        for method, operation in item.items():
            if method not in METHODS:
                continue
            opid = operation.get('operationId')
            if not opid or opid in ids:
                raise ValueError('Missing/duplicate operationId at ' + method + ' ' + path)
            ids.add(opid)
            parameter_keys = [(p['in'], p['name'].lower() if p['in'] == 'header' else p['name']) for p in operation.get('parameters', [])]
            if len(parameter_keys) != len(set(parameter_keys)):
                raise ValueError('Duplicate operation parameter: ' + path)
            names = {p['name'] for p in operation.get('parameters', []) if p.get('in') == 'path' and p.get('required')}
            if set(re.findall(r'\{([^}]+)\}', path)) != names:
                raise ValueError('Invalid path parameters: ' + path)
            for status in ('400', '401', '403', '404', '409', '422', '429', '500'):
                response = resolve(document, operation.get('responses', {}).get(status, {}))
                if 'application/problem+json' not in response.get('content', {}):
                    raise ValueError('Standard problem response missing: ' + path + ' ' + status)
    def refs(node):
        if isinstance(node, dict):
            if '$ref' in node:
                # Schema recursion is valid; only verify pointer existence here.
                target = document
                ref = node['$ref']
                if not ref.startswith('#/'):
                    raise ValueError('External references are not allowed in a self-contained snapshot.')
                for part in ref[2:].split('/'):
                    target = target[part.replace('~1', '/').replace('~0', '~')]
            for value in node.values():
                refs(value)
        elif isinstance(node, list):
            for value in node:
                refs(value)
    refs(document)


def breaking_changes(old, new):
    """Fail closed on existing wire shape changes except documented safe additions/required-input relaxation."""
    changes = []
    def fail(path, reason):
        changes.append(path + ': ' + reason)
    def schema(a, b, path, direction='both'):
        if not isinstance(a, dict) or not isinstance(b, dict):
            if a != b:
                fail(path, 'schema changed')
            return
        ap, bp = a.get('properties', {}), b.get('properties', {})
        for key, value in ap.items():
            if key not in bp:
                fail(path + '.' + key, 'property removed')
            else:
                schema(value, bp[key], path + '.' + key, direction)
        ar, br = set(a.get('required', [])), set(b.get('required', []))
        if direction != 'output' and br - ar:
            fail(path, 'new required input: ' + ', '.join(sorted(br - ar)))
        if direction != 'input' and ar - br:
            fail(path, 'required output removed: ' + ', '.join(sorted(ar - br)))
        if 'items' in a or 'items' in b:
            schema(a.get('items'), b.get('items'), path + '[]', direction)
        for key in sorted((set(a) | set(b)) - DOC_KEYS - {'properties', 'required', 'items'}):
            if key == 'x-error-codes':
                if not set(a.get(key, [])).issubset(b.get(key, [])):
                    fail(path, 'stable error codes removed or renamed')
                continue
            if a.get(key) != b.get(key):
                fail(path, key + ' changed')
    if old.get('info', {}).get('version') != new.get('info', {}).get('version'):
        fail('info.version', 'existing major contract renamed; preserve v1 and introduce a separate version')
    if old.get('servers', []) != new.get('servers', []):
        fail('servers', 'base URLs changed')
    if old.get('security', []) != new.get('security', []):
        fail('security', 'global authentication changed')
    def content(a, b, path, direction):
        for media, value in a.items():
            if media not in b:
                fail(path, 'media type removed: ' + media)
            else:
                schema(value.get('schema', {}), b[media].get('schema', {}), path + '/' + media, direction)
    def response(a, b, path):
        a, b = resolve(old, a), resolve(new, b)
        content(a.get('content', {}), b.get('content', {}), path, 'output')
        for name, header in a.get('headers', {}).items():
            if name not in b.get('headers', {}):
                fail(path, 'response header removed: ' + name)
            else:
                schema(resolve(old, header).get('schema', {}), resolve(new, b['headers'][name]).get('schema', {}), path + '/header/' + name, 'output')
    for path, item in old.get('paths', {}).items():
        if path not in new.get('paths', {}):
            fail(path, 'path removed')
            continue
        for method, operation in item.items():
            if method not in METHODS:
                continue
            where = method.upper() + ' ' + path
            newer = new['paths'][path].get(method)
            if newer is None:
                fail(where, 'operation removed')
                continue
            for key in ('operationId', 'security'):
                if operation.get(key) != newer.get(key):
                    fail(where, key + ' changed')
            params = {(p['in'], p['name']): p for p in operation.get('parameters', [])}
            newparams = {(p['in'], p['name']): p for p in newer.get('parameters', [])}
            for key, parameter in params.items():
                if key not in newparams:
                    fail(where, 'parameter removed: ' + '/'.join(key))
                    continue
                np = newparams[key]
                if not parameter.get('required', False) and np.get('required', False):
                    fail(where, 'parameter became required: ' + key[1])
                schema(parameter.get('schema', {}), np.get('schema', {}), where + '/parameter/' + key[1], 'input')
                for field in ('style', 'explode', 'allowReserved', 'allowEmptyValue'):
                    if parameter.get(field) != np.get(field):
                        fail(where, 'parameter encoding changed: ' + key[1])
            for key in newparams.keys() - params.keys():
                if newparams[key].get('required'):
                    fail(where, 'new required parameter: ' + key[1])
            body, nb = operation.get('requestBody'), newer.get('requestBody')
            if body is not None and nb is None:
                fail(where, 'request body removed')
            elif nb is not None:
                body = resolve(old, body) if body is not None else {}
                nb = resolve(new, nb)
                if nb.get('required') and not body.get('required'):
                    fail(where, 'request body became required')
                content(body.get('content', {}), nb.get('content', {}), where + '/body', 'input')
            for code, value in operation.get('responses', {}).items():
                if code not in newer.get('responses', {}):
                    fail(where, 'response removed: ' + code)
                else:
                    response(value, newer['responses'][code], where + '/response/' + code)
    # Components are exported SDK names too. Keeping operations but deleting/renaming a model still breaks clients.
    usage = {}
    def mark(node, direction, seen):
        if isinstance(node, dict):
            reference = node.get('$ref', '')
            if reference.startswith('#/components/schemas/'):
                name = reference.split('/')[-1].replace('~1', '/').replace('~0', '~')
                usage.setdefault(name, set()).add(direction)
                if name in seen:
                    return
                seen = seen | {name}
                mark(old['components']['schemas'][name], direction, seen)
            elif reference:
                mark(resolve(old, node), direction, seen)
            for key, value in node.items():
                if key != '$ref':
                    mark(value, direction, seen)
        elif isinstance(node, list):
            for value in node:
                mark(value, direction, seen)
    for item in old.get('paths', {}).values():
        for method, operation in item.items():
            if method in METHODS:
                mark(operation.get('parameters', []), 'input', set())
                mark(operation.get('requestBody', {}), 'input', set())
                mark(operation.get('responses', {}), 'output', set())
    for name, value in old.get('components', {}).get('schemas', {}).items():
        newer = new.get('components', {}).get('schemas', {}).get(name)
        if newer is None:
            fail('schema/' + name, 'schema removed')
        else:
            directions = usage.get(name, set())
            schema(value, newer, 'schema/' + name, next(iter(directions)) if len(directions) == 1 else 'both')
    for name, value in old.get('components', {}).get('securitySchemes', {}).items():
        newer = new.get('components', {}).get('securitySchemes', {}).get(name)
        clean = lambda v: {k: x for k, x in (v or {}).items() if k not in DOC_KEYS}
        if clean(value) != clean(newer):
            fail('securityScheme/' + name, 'authentication scheme changed')
    return sorted(set(changes))


def typescript(document):
    schemas = document.get('components', {}).get('schemas', {})
    names = {name: re.sub(r'\W', '_', name) for name in schemas}
    if len(set(names.values())) != len(names):
        raise ValueError('TypeScript schema identifier collision.')
    def ts(schema):
        if '$ref' in schema:
            value = names[schema['$ref'].split('/')[-1].replace('~1', '/').replace('~0', '~')]
        elif 'enum' in schema:
            value = ' | '.join(json.dumps(v, ensure_ascii=False) for v in schema['enum']) or 'never'
        elif any(k in schema for k in ('oneOf', 'anyOf', 'allOf')):
            kind = next(k for k in ('oneOf', 'anyOf', 'allOf') if k in schema)
            value = '(' + (' & ' if kind == 'allOf' else ' | ').join(ts(s) for s in schema[kind]) + ')'
        elif schema.get('type') == 'array':
            value = 'ReadonlyArray<' + ts(schema.get('items', {})) + '>'
        elif schema.get('type') in ('integer', 'number'):
            value = 'number'
        elif schema.get('type') == 'boolean':
            value = 'boolean'
        elif schema.get('type') == 'string':
            value = 'string'
        elif schema.get('type') == 'object' or 'properties' in schema:
            props = ['readonly ' + json.dumps(k) + ('' if k in schema.get('required', []) else '?') + ': ' + ts(v) + ';' for k, v in schema.get('properties', {}).items()]
            value = '{ ' + ' '.join(props) + ' }'
            extra = schema.get('additionalProperties', True)
            if extra is True or isinstance(extra, dict):
                value += ' & Readonly<Record<string, ' + (ts(extra) if isinstance(extra, dict) else 'unknown') + '>>'
        else:
            value = 'unknown'
        return value + ' | null' if schema.get('nullable') and value != 'unknown' else value
    fingerprint = hashlib.sha256(json.dumps(document, sort_keys=True, separators=(',', ':'), ensure_ascii=False).encode()).hexdigest()
    lines = ['// GENERATED by scripts/api-contract.py from documentation/api/openapi/v1.json. Do not edit.', '// Spec SHA-256: ' + fingerprint, '']
    for name in sorted(schemas):
        lines.append('export type ' + names[name] + ' = ' + ts(schemas[name]) + ';')
    lines += ['', 'export interface ApiOperations {']
    runtime = {}
    for path, item in document['paths'].items():
        for method, operation in item.items():
            if method not in METHODS:
                continue
            key = method.upper() + ' ' + path
            params = list(operation.get('parameters', []))
            for requirement in operation.get('security', []):
                for scheme_name in requirement:
                    if scheme_name == 'ApiKey':
                        continue
                    scheme = document['components']['securitySchemes'][scheme_name]
                    if scheme.get('type') == 'apiKey' and scheme.get('in') == 'header' and not any(p['in'] == 'header' and p['name'] == scheme['name'] for p in params):
                        params.append({'in': 'header', 'name': scheme['name'], 'required': True, 'schema': {'type': 'string'}})

            shape = lambda location: '{ ' + ' '.join('readonly ' + json.dumps(p['name']) + ('' if p.get('required') else '?') + ': ' + ts(p.get('schema', {})) + ';' for p in params if p['in'] == location) + ' }'
            body = resolve(document, operation.get('requestBody', {}))
            body_type = ts(body.get('content', {}).get('application/json', {}).get('schema', {})) if body else 'never'
            values, accept = [], None
            for status, response in operation['responses'].items():
                if not status.startswith('2'):
                    continue
                content = resolve(document, response).get('content', {})
                if not content:
                    values.append('void')
                for media, value in content.items():
                    if media == 'text/event-stream':
                        values.append('ReadableStream<Uint8Array> | null')
                    elif media == 'application/octet-stream':
                        values.append('Blob')
                    else:
                        values.append(ts(value.get('schema', {})))
                    if accept is None or media == 'application/json':
                        accept = media
            output = ' | '.join(dict.fromkeys(values)) or 'void'
            lines.append('  ' + json.dumps(key) + ': { path: ' + shape('path') + '; query: ' + shape('query') + '; headers: ' + shape('header') + '; body: ' + body_type + '; bodyRequired: ' + ('true' if body.get('required') else 'false') + '; response: ' + output + ' };')
            api_key = any('ApiKey' in requirement for requirement in operation.get('security', []))
            runtime[key] = {'method': method.upper(), 'path': path, 'apiKey': api_key, 'accept': accept or 'application/json'}
    lines += ['}', '', 'const operations = ' + json.dumps(runtime, ensure_ascii=False, indent=2, sort_keys=True) + ' as const;', '', RUNTIME]
    return '\n'.join(lines) + '\n'


RUNTIME = r'''export type ApiInput<K extends keyof ApiOperations> = { path: ApiOperations[K]['path'] } & ({} extends ApiOperations[K]['query'] ? { query?: ApiOperations[K]['query'] } : { query: ApiOperations[K]['query'] }) & ({} extends ApiOperations[K]['headers'] ? { headers?: ApiOperations[K]['headers'] & Readonly<Record<string, string>> } : { headers: ApiOperations[K]['headers'] & Readonly<Record<string, string>> }) & (ApiOperations[K]['bodyRequired'] extends true ? { body: ApiOperations[K]['body'] } : { body?: ApiOperations[K]['body'] });
export class HrmApiError extends Error {
  constructor(public readonly status: number, public readonly errorCode: string, public readonly traceId: string | undefined, message: string, public readonly retryAfterSeconds?: number) { super(message); this.name = 'HrmApiError'; }
}
/** Memory-only credential callback; this client never writes to storage or places credentials in URLs. */
export class HrmApiClient {
  private readonly base: URL;
  constructor(baseUrl: string, private readonly apiKey: () => string | null, private readonly transport: typeof fetch = globalThis.fetch.bind(globalThis)) {
    this.base = new URL(baseUrl.endsWith('/') ? baseUrl : baseUrl + '/');
    if (!['https:', 'http:'].includes(this.base.protocol) || this.base.username || this.base.password || this.base.search || this.base.hash) throw new Error('API base URL must be credential-free HTTP(S).');
  }
  async request<K extends keyof ApiOperations>(operation: K, input: ApiInput<K>, signal?: AbortSignal): Promise<ApiOperations[K]['response']> {
    const route = operations[operation];
    if (!route) throw new Error('Unknown API operation.');
    const path = route.path.replace(/\{([^}]+)\}/g, (_, name: string) => {
      const value = (input.path as Record<string, unknown>)[name];
      if (value === undefined || value === null) throw new Error('Missing path parameter: ' + name);
      return encodeURIComponent(String(value));
    });
    const url = new URL(path.replace(/^\//, ''), this.base);
    for (const [key, value] of Object.entries(input.query ?? {})) {
      if (value === undefined || value === null) continue;
      for (const part of Array.isArray(value) ? value : [value]) url.searchParams.append(key, String(part));
    }
    const headers = new Headers(input.headers);
    headers.set('Accept', route.accept); headers.set('X-Hrm-Contract-Version', '1');
    const key = route.apiKey ? this.apiKey() : null;
    if (key) headers.set('X-Api-Key', key); else headers.delete('X-Api-Key');
    if (input.body !== undefined) headers.set('Content-Type', 'application/json');
    const init: RequestInit = { method: route.method, headers, redirect: 'error' };
    if (input.body !== undefined) init.body = JSON.stringify(input.body);
    if (signal !== undefined) init.signal = signal;
    const response = await this.transport(url, init);
    if (!response.ok) {
      let problem: Record<string, unknown> = {};
      try { const parsed: unknown = await response.json(); if (parsed !== null && typeof parsed === 'object' && !Array.isArray(parsed)) problem = parsed as Record<string, unknown>; } catch { /* unstructured proxy/server error */ }
      const identifier = (value: unknown) => typeof value === 'string' && /^[a-zA-Z0-9._:-]{1,200}$/.test(value) ? value : undefined;
      const code = identifier(problem['errorCode']) ?? 'request.failed';
      const trace = identifier(problem['traceId']);
      let message = String(problem['detail'] ?? problem['title'] ?? `HTTP ${response.status}`).replace(/[\u0000-\u001f\u007f]/g, ' ').slice(0, 500);
      if (key) message = message.split(key).join('[REDACTED]');
      const rawRetry = response.headers.get('Retry-After');
      const retry = rawRetry === null ? undefined : /^\d+$/.test(rawRetry) ? Number(rawRetry) : Math.max(0, (Date.parse(rawRetry) - Date.now()) / 1000);
      throw new HrmApiError(response.status, code, trace, message, retry !== undefined && Number.isFinite(retry) ? retry : undefined);
    }
    const media = response.headers.get('Content-Type')?.split(';')[0];
    if (response.status === 204) return undefined as ApiOperations[K]['response'];
    if (media === 'text/event-stream') return response.body as ApiOperations[K]['response'];
    if (media === 'application/octet-stream') return await response.blob() as ApiOperations[K]['response'];
    return (media?.includes('json') ? await response.json() : await response.text()) as ApiOperations[K]['response'];
  }
}'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('command', choices=['check', 'snapshot', 'typescript', 'breaking'])
    parser.add_argument('--root', type=Path, default=Path.cwd())
    parser.add_argument('--generated', type=Path)
    parser.add_argument('--spec', type=Path)
    parser.add_argument('--output', type=Path)
    parser.add_argument('--base')
    parser.add_argument('--old', type=Path)
    parser.add_argument('--new', type=Path)
    args = parser.parse_args()
    root = args.root.resolve()
    spec = args.spec or root / 'documentation/api/openapi/v1.json'
    generated = args.generated or root / 'src/Hrm.Api/obj/openapi/v1.json'
    output = args.output or root / 'clients/typescript/api.ts'
    if args.command == 'breaking':
        if not args.old or not args.new:
            parser.error('breaking requires --old and --new')
        changes = breaking_changes(load(args.old), load(args.new))
        for change in changes:
            print(change)
        return 1 if changes else 0
    if args.command == 'snapshot':
        load(generated)
        spec.parent.mkdir(parents=True, exist_ok=True)
        spec.write_bytes(generated.read_bytes())
        print('Updated OpenAPI snapshot explicitly.')
        return 0
    document = load(spec)
    expected = typescript(document)
    if args.command == 'typescript':
        output.parent.mkdir(parents=True, exist_ok=True)
        output.write_text(expected, encoding='utf-8')
        print('Generated TypeScript API types/client from the snapshot.')
        return 0
    if load(generated) != document:
        raise ValueError('OpenAPI snapshot is stale. Review generated spec, then run snapshot and typescript commands.')
    if not output.exists() or output.read_text(encoding='utf-8') != expected:
        raise ValueError('Generated TypeScript contract/client is stale.')
    if args.base:
        if not re.fullmatch('[0-9a-fA-F]{40}', args.base):
            raise ValueError('Base must be an exact commit SHA.')
        if args.base != '0' * 40:
            subprocess.run(['git', 'cat-file', '-e', args.base + '^{commit}'], cwd=root, check=True, capture_output=True)
            # Base commits from before the docs/ -> documentation/ move still hold the snapshots under docs/openapi.
            listing = subprocess.check_output(['git', 'ls-tree', '-r', '--name-only', args.base, '--', 'documentation/api/openapi', 'documentation/openapi', 'docs/openapi'], cwd=root, text=True).splitlines()
            for path in listing:
                if not path.endswith('.json'):
                    continue
                current = root / 'documentation/api/openapi' / Path(path).name
                if not current.is_file():
                    raise ValueError('Protected API version snapshot removed: ' + path)
                previous = json.loads(subprocess.check_output(['git', 'show', args.base + ':' + path], cwd=root, text=True))
                changes = breaking_changes(previous, load(current))
                if changes:
                    raise ValueError('Breaking changes against protected base:\n' + '\n'.join(changes))
    print('API contract: generated snapshot/client current; compatibility checks passed.')
    return 0


if __name__ == '__main__':
    try:
        raise SystemExit(main())
    except (OSError, ValueError, KeyError, TypeError, subprocess.CalledProcessError) as error:
        print('API contract: FAIL. ' + str(error), file=sys.stderr)
        raise SystemExit(1)
