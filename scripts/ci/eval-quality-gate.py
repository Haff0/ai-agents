#!/usr/bin/env python3
"""Validate declared provider evidence against current sources and protected baseline policy. No AI calls."""
import argparse
import hashlib
import json
from pathlib import Path
import statistics
import subprocess
import sys


def digest(data):
    return hashlib.sha256(data).hexdigest()


def source_files(root):
    paths = ['director/roles.md', 'director/model-registry.md',
             'src/Hrm.Application/Features/Cost/CostCalculator.cs',
             'src/Hrm.Application/Abstractions/Cost/CostOptions.cs']
    for directory in ['src/Hrm.Application/Abstractions/Routing', 'src/Hrm.Infrastructure/Routing',
                      'src/Hrm.Application/Abstractions/Prompts', 'src/Hrm.Application/Features/Prompts', 'src/Hrm.Infrastructure/Prompts',
                      'src/Hrm.Application/Abstractions/Providers', 'src/Hrm.Infrastructure/Providers',
                      'libs/ConnectAI/Cli', 'libs/ConnectAI/Resilience',
                      'src/Hrm.Application/Abstractions/Memory', 'src/Hrm.Application/Features/Memory', 'src/Hrm.Infrastructure/Memory', 'src/Hrm.Domain/Memory', 'src/Hrm.Application/Abstractions/Preview', 'src/Hrm.Application/Features/Preview',
                      'src/Hrm.Infrastructure/Preview', 'src/Hrm.Domain/Preview']:
        paths += [str(p.relative_to(root)) for p in (root / directory).glob('*.cs')]
    for directory in ['src/Hrm.Application/Abstractions/Candidates', 'src/Hrm.Application/Features/Candidates']:
        paths += [str(p.relative_to(root)) for p in (root / directory).glob('*.cs')]
    for directory in ['src/Hrm.Application/Abstractions/Reviews', 'src/Hrm.Application/Features/Reviews',
                      'src/Hrm.Infrastructure/Reviews']:
        paths += [str(p.relative_to(root)) for p in (root / directory).glob('*.cs')]
    paths += ['src/Hrm.Domain/Tasks/ReviewRound.cs', 'src/Hrm.Domain/Tasks/ReviewReceipt.cs',
              'src/Hrm.Application/Features/Cost/BudgetGuard.cs', 'src/Hrm.Infrastructure/Cost/DispatchCostRunner.cs',
              'src/Hrm.Infrastructure/Cost/EfBudgetStore.cs', 'src/Hrm.Domain/Cost/Budget.cs',
              'src/Hrm.Application/Abstractions/Dispatch/DispatchContracts.cs',
              'src/Hrm.Infrastructure/GitHost/GitHubHost.Review.cs', 'src/Hrm.Infrastructure/GitHost/GitHubHost.ReviewPublish.cs']
    for directory in ['src/Hrm.Application/Abstractions/MultiRepo', 'src/Hrm.Application/Features/MultiRepo',
                      'src/Hrm.Infrastructure/MultiRepo', 'src/Hrm.Domain/Repositories']:
        paths += [str(p.relative_to(root)) for p in (root / directory).glob('*.cs')]
    paths += ['src/Hrm.Infrastructure/Workspace/GitRunner.cs', 'src/Hrm.Infrastructure/GitHost/GitHubHost.Linked.cs',
              'src/Hrm.Infrastructure/Sandbox/SandboxedAiCliRunner.cs', 'src/Hrm.Infrastructure/Dispatch/SandboxedIntegrationVerifier.cs',
              'src/Hrm.Application/Features/Approvals/IApprovalService.cs', 'src/Hrm.Infrastructure/Approvals/EfApprovalService.cs']
    paths += ['src/Hrm.Application/Features/Dispatch/PackageExecutor.cs', 'src/Hrm.Application/Features/Dispatch/PackageExecutor.Attempt.cs',
              'src/Hrm.Application/Features/Dispatch/PackageAttempt.cs', 'src/Hrm.Application/Features/Dispatch/PackageReviewGate.cs',
              'src/Hrm.Application/Features/Dispatch/PackageRouter.cs']
    paths += ['libs/ConnectAI/Resilience/default-policies.json']
    paths += ['src/Hrm.Application/Features/WorkRequests/Execution/RunPromptRenderer.cs',
              'src/Hrm.Application/Features/Dispatch/PackagePromptRenderer.cs',
              'src/Hrm.Application/Features/Dispatch/CliPackageReviewer.cs', 'src/Hrm.Worker/Agents/PlannerAgent.cs']
    paths += [str(p.relative_to(root)) for p in (root / 'prompts').rglob('*.md')]
    paths += [str(p.relative_to(root)) for p in (root / 'src/Hrm.Infrastructure/AiCli').glob('*CliAdapter.cs')]
    paths += [str(p.relative_to(root)) for p in (root / '.agents/skills').rglob('SKILL.md')]
    return sorted(set(paths))


def source_fingerprint(root):
    return digest('\n'.join(p + ':' + digest((root / p).read_bytes()) for p in source_files(root)).encode())


def case_hash(directory):
    files = sorted(p for p in directory.rglob('*') if p.is_file()
                   and not any(part in {'bin', 'obj', '.git', '__pycache__'} for part in p.relative_to(directory).parts))
    # Match File.ReadAllText used by EvalLiveApp.CaseHash (UTF-8 BOM is omitted).
    return digest('\n'.join(str(p.relative_to(directory)) + ':' + digest(p.read_bytes().decode('utf-8-sig').encode())
                            for p in files).encode())


def validate(report, root, policy, baseline=None):
    if report.get('SchemaVersion') != 1 or report.get('IsFixture') is not False or report.get('State') != 'completed':
        raise ValueError('A completed provider experiment is required; synthetic/incomplete evidence is rejected.')
    manifest = report['Manifest']
    if manifest.get('SourceFingerprint') != source_fingerprint(root):
        raise ValueError('Evidence source fingerprint is stale for the actual role/router/pricing/adapter files.')
    prompt_sources = manifest.get('PromptSources', [])
    for variant in manifest['Variants']:
        for path in ['director/roles.md', '.agents/skills/work-package-executor/SKILL.md']:
            expected = digest((root / path).read_bytes().decode('utf-8-sig').encode())
            if not any(s['Variant'] == variant['Name'] and s['Path'] == path and s['Hash'] == expected for s in prompt_sources):
                raise ValueError('Evidence must actually load the current role/implementer prompt sources.')
        template_id, version = variant.get('PromptTemplateId'), variant.get('PromptTemplateVersion')
        if template_id != 'executor/run' or type(version) is not int or version < 1:
            raise ValueError('Evidence must execute a selected production executor template (--prompt-version).')
        path = f'prompts/{template_id}.v{version}.md'
        if not (root / path).is_file() or not any(s['Variant'] == variant['Name'] and s['Path'] == path
                and s['Hash'] == digest((root / path).read_bytes().decode('utf-8-sig').encode()) for s in prompt_sources):
            raise ValueError('Evidence omits the actual production template or its current hash.')
    budget = report['Budget']
    if (budget.get('StopReason') is not None or not 0 <= budget['Calls'] <= budget['MaxCalls'] <= 1000
            or budget['LimitUsd'] <= 0 or not 0 <= budget['AccountedUsd'] <= budget['LimitUsd']):
        raise ValueError('Evidence experiment stopped or exceeded its budget.')
    cases = {p.parent.name: case_hash(p.parent) for p in (root / 'evals/golden').glob('*/case.yaml')}
    if len(cases) < policy['minimumCases']:
        raise ValueError('Golden suite is too small.')
    recorded = {c['Id']: c['Hash'] for c in manifest['Cases']}
    if recorded != cases or len(recorded) != len(manifest['Cases']):
        raise ValueError('Evidence does not cover the current complete golden suite and hashes.')
    repeat_count = manifest.get('Repetitions')
    if not isinstance(repeat_count, int) or not policy['minimumRepetitions'] <= repeat_count <= 5:
        raise ValueError('Invalid or insufficient declared repetitions.')
    variants = [v['Name'] for v in manifest['Variants']]
    if len(set(variants)) != len(variants) or len(variants) < policy['minimumVariants']:
        raise ValueError('Two distinct configurations are required.')
    groups = {}
    repetitions = set()
    for sample in report['Samples']:
        result = sample['Result']
        variant = next((v for v in manifest['Variants'] if v['Name'] == sample['Variant']), None)
        if variant is None or (result.get('PromptTemplateId'), result.get('PromptTemplateVersion')) != (variant['PromptTemplateId'], variant['PromptTemplateVersion']):
            raise ValueError('Sample template provenance does not match its declared variant.')
        key = (sample['Variant'], result['CaseId'])
        identity = key + (sample['Repetition'],)
        if identity in repetitions or key[0] not in variants or key[1] not in cases:
            raise ValueError('Duplicate or unexpected sample.')
        if sample['Repetition'] not in range(1, repeat_count + 1):
            raise ValueError('Unexpected repetition number.')
        repetitions.add(identity)
        if result.get('ContractPassed') is not True or result.get('ExitCode') != 0 or result.get('TimedOut'):
            raise ValueError('Provider output contract/exit status failed.')
        if result.get('Judge') and not result['Judge'].get('Valid'):
            raise ValueError('Invalid judge result.')
        groups.setdefault(key, []).append(result)
    if set(groups) != {(v, c) for v in variants for c in cases}:
        raise ValueError('Evidence omits a case/configuration.')
    if len(report['Samples']) != len(variants) * len(cases) * repeat_count or budget['Calls'] < len(report['Samples']):
        raise ValueError('Incomplete run matrix or inconsistent call accounting.')
    if baseline and (baseline.get('IsFixture') is not False or baseline.get('State') != 'completed'):
        raise ValueError('Protected provider baseline is synthetic or incomplete.')
    for key, results in groups.items():
        median = statistics.median(r['Score'] for r in results)
        pass_rate = sum(r['Passed'] is True for r in results) / len(results)
        if len(results) < policy['minimumRepetitions'] or median < policy['minimumMedianScore'] or pass_rate < policy['minimumPassRate']:
            raise ValueError('Quality baseline failed for ' + '/'.join(key))
        if baseline:
            old = [s['Result'] for s in baseline['Samples'] if (s['Variant'], s['Result']['CaseId']) == key]
            if not old:
                raise ValueError('Protected provider baseline omits ' + '/'.join(key))
            if median + policy['allowedScoreDrop'] < statistics.median(r['Score'] for r in old):
                raise ValueError('Score regressed against protected provider baseline.')
            if pass_rate + policy['allowedPassRateDrop'] < sum(r['Passed'] is True for r in old) / len(old):
                raise ValueError('Pass rate regressed against protected provider baseline.')
    return len(report['Samples'])


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--root', type=Path, default=Path('.'))
    parser.add_argument('--base', required=True)
    parser.add_argument('--report', type=Path, default=Path('evals/evidence/current.json'))
    args = parser.parse_args()
    root = args.root.resolve()
    changed = subprocess.check_output(['git', 'diff', '--name-only', args.base, 'HEAD', '--'], cwd=root, text=True).splitlines()
    # Include deleted watched files too, so deletion cannot bypass the gate.
    watched = set(source_files(root))
    relevant = any(p in watched or p.startswith(('src/Hrm.Infrastructure/Routing/', 'src/Hrm.Application/Abstractions/Routing/',
                                               'prompts/', 'src/Hrm.Application/Abstractions/Prompts/',
                                               'src/Hrm.Application/Features/Prompts/', 'src/Hrm.Infrastructure/Prompts/',
                                               'src/Hrm.Application/Abstractions/Memory/', 'src/Hrm.Application/Features/Memory/', 'src/Hrm.Infrastructure/Memory/', 'src/Hrm.Domain/Memory/',
                                               'src/Hrm.Application/Abstractions/Preview/', 'src/Hrm.Application/Features/Preview/',
                                               'src/Hrm.Infrastructure/Preview/', 'src/Hrm.Domain/Preview/',
                                               'src/Hrm.Application/Abstractions/Providers/', 'src/Hrm.Infrastructure/Providers/',
                                               'src/Hrm.Application/Abstractions/Reviews/', 'src/Hrm.Application/Features/Reviews/',
                                               'src/Hrm.Infrastructure/Reviews/',
                                               'src/Hrm.Application/Abstractions/MultiRepo/', 'src/Hrm.Application/Features/MultiRepo/',
                                               'src/Hrm.Infrastructure/MultiRepo/', 'src/Hrm.Domain/Repositories/',
                                               'libs/ConnectAI/Cli/', 'libs/ConnectAI/Resilience/'))
                   or (p.startswith('.agents/skills/') and p.endswith('/SKILL.md')) or
                   (p.startswith('src/Hrm.Infrastructure/AiCli/') and p.endswith('CliAdapter.cs')) for p in changed)
    if not relevant:
        print('Eval quality evidence: no role/router/pricing/adapter changes; gate not required.')
        return 0
    defaults = {'schemaVersion': 1, 'minimumCases': 20, 'minimumVariants': 2, 'minimumRepetitions': 2,
                'minimumMedianScore': 100, 'minimumPassRate': 1, 'allowedScoreDrop': 0, 'allowedPassRateDrop': 0}
    protected = subprocess.run(['git', 'show', args.base + ':evals/quality-policy.json'], cwd=root, capture_output=True, text=True)
    policy = json.loads(protected.stdout) if protected.returncode == 0 else defaults
    previous = subprocess.run(['git', 'show', args.base + ':evals/evidence/baseline.json'], cwd=root, capture_output=True, text=True)
    baseline = json.loads(previous.stdout) if previous.returncode == 0 else None
    try:
        report = json.loads((root / args.report).read_text())
        count = validate(report, root, policy, baseline)
        print(f'Eval quality evidence: PASS ({count} runs); protected provider baseline {"present" if baseline else "not established; minimum policy applied"}.')
        return 0
    except (OSError, ValueError, KeyError, TypeError) as exc:
        print('Eval quality evidence: FAIL. ' + str(exc), file=sys.stderr)
        print('Run live eval on these sources and commit the metrics-only experiment.json as evals/evidence/current.json.', file=sys.stderr)
        return 1


if __name__ == '__main__':
    raise SystemExit(main())
