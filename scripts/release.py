#!/usr/bin/env python3
"""Release metadata helpers; no provider calls or registry writes."""
import argparse
import re
import subprocess


SEMVER = re.compile(r"v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?", re.ASCII)


def version(tag):
    match = SEMVER.fullmatch(tag)
    if not match or len(tag) > 100:
        raise ValueError("Expected vMAJOR.MINOR.PATCH[-prerelease] (no build metadata)")
    if match[4] and any(part.isdigit() and len(part) > 1 and part[0] == '0' for part in match[4].split('.')):
        raise ValueError("Numeric prerelease identifiers cannot have leading zeroes")
    return tag[1:]


def rollback_policy(policy, release_version):
    if not isinstance(policy, dict) or set(policy) != {'rollbackCompatibleFrom'}:
        raise ValueError('Expected rollbackCompatibleFrom release policy')
    compatible = policy['rollbackCompatibleFrom']
    if not isinstance(compatible, list) or any(not isinstance(item, str) for item in compatible):
        raise ValueError('Rollback compatibility must be a list of version strings')
    for item in compatible:
        version('v' + item)
        if item == release_version:
            raise ValueError('Rollback version must differ from current version')
    return compatible


def changelog(tag, previous=None):
    version(tag)
    if previous:
        version(previous)
    # Verify references separately, then use resolved hashes in the revision range.
    def resolve(ref):
        return subprocess.check_output(['git', 'rev-parse', '--verify', ref + '^{commit}'], text=True).strip()
    end = resolve(tag)
    revision_range = resolve(previous) + '..' + end if previous else end
    rows = subprocess.check_output(['git', 'log', '--format=%h%x09%s', revision_range], text=True)
    groups = {'Breaking changes': [], 'Features': [], 'Fixes': [], 'Other changes': []}
    for row in rows.splitlines():
        sha, subject = row.split('\t', 1)
        match = re.match(r'(\w+)(?:\([^)]*\))?(!)?:\s*(.*)', subject)
        group = 'Breaking changes' if match and match[2] else 'Features' if match and match[1] == 'feat' else 'Fixes' if match and match[1] == 'fix' else 'Other changes'
        # Escape HTML/Markdown in commit subjects before publishing release notes.
        subject = subject.replace('&', '&amp;').replace('<', '&lt;').replace('>', '&gt;')
        for char in ('\\', '`', '*', '_', '[', ']'):
            subject = subject.replace(char, '\\' + char)
        groups[group].append(f'- {subject} ({sha})')
    return '\n'.join([f'# {tag}', ''] + [f'## {name}\n\n' + '\n'.join(items) + '\n' for name, items in groups.items() if items])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('command', choices=['version', 'changelog'])
    parser.add_argument('tag')
    parser.add_argument('--previous')
    args = parser.parse_args()
    try:
        print(version(args.tag) if args.command == 'version' else changelog(args.tag, args.previous))
    except (ValueError, subprocess.CalledProcessError) as exc:
        parser.exit(1, f'Release metadata error: {exc}\n')
