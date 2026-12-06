import { useEffect, useState } from 'react';
import { DiffEditor } from '@monaco-editor/react';
import { api } from '../api/client';
import type { DiffFile, DiffFileResponse } from '../api/types';

function languageFor(path: string): string {
    const extension = path.split('.').at(-1)?.toLowerCase();
    const languages: Record<string, string> = {
        cs: 'csharp',
        css: 'css',
        html: 'html',
        js: 'javascript',
        json: 'json',
        md: 'markdown',
        ps1: 'powershell',
        ts: 'typescript',
        tsx: 'typescript',
        xml: 'xml',
        yml: 'yaml',
        yaml: 'yaml',
    };
    return extension ? (languages[extension] ?? 'plaintext') : 'plaintext';
}

export function DiffPanel({ runId, refreshKey }: { runId: string | null; refreshKey: number }) {
    const [files, setFiles] = useState<DiffFile[]>([]);
    const [selected, setSelected] = useState('');
    const [detail, setDetail] = useState<DiffFileResponse | null>(null);
    const [error, setError] = useState('');
    const [noWorktree, setNoWorktree] = useState(false);
    useEffect(() => {
        setFiles([]);
        setSelected('');
        setDetail(null);
        setNoWorktree(false);
        setError('');
    }, [runId]);
    useEffect(() => {
        if (!runId) return;
        const timer = window.setTimeout(() => {
            void api
                .diff(runId)
                .then((result) => {
                    setFiles(result.files);
                    setNoWorktree(false);
                    setError('');
                    setSelected((current) =>
                        result.files.some((file) => file.path === current)
                            ? current
                            : (result.files[0]?.path ?? ''),
                    );
                })
                .catch((reason: unknown) => {
                    const message = reason instanceof Error ? reason.message : 'Could not load diff';
                    setNoWorktree(message.includes('(404)'));
                    setFiles([]);
                    setError(message.includes('(404)') ? '' : message);
                });
        }, 1000);
        return () => window.clearTimeout(timer);
    }, [runId, refreshKey]);
    useEffect(() => {
        if (!runId || !selected) {
            setDetail(null);
            return;
        }
        void api
            .diffFile(runId, selected)
            .then(setDetail)
            .catch((reason: unknown) =>
                setError(reason instanceof Error ? reason.message : 'Could not load file diff'),
            );
    }, [runId, selected, refreshKey]);
    if (!runId) return <p>Select a run to view its diff.</p>;
    if (noWorktree) return <p>This run has no worktree.</p>;
    return (
        <div className="diff-panel">
            {error && <p role="alert">{error}</p>}
            <div className="diff-files">
                {files.map((file) => (
                    <button
                        key={file.path}
                        className={selected === file.path ? 'active' : ''}
                        onClick={() => setSelected(file.path)}
                    >
                        <span>{file.path}</span>
                        <small>{file.status}</small>
                    </button>
                ))}
                {!files.length && !error && <p>No changed files.</p>}
            </div>
            {detail && (
                <DiffEditor
                    height="100%"
                    language={languageFor(detail.path)}
                    original={detail.original}
                    modified={detail.modified}
                    options={{ readOnly: true, renderSideBySide: true, minimap: { enabled: false } }}
                />
            )}
        </div>
    );
}
