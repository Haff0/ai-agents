#!/usr/bin/env python3
"""Infrastructure tests use generated declarations, never provider quality evidence."""
import copy
import importlib.util
import json
from pathlib import Path
import unittest
import shutil
import subprocess
import tempfile

spec = importlib.util.spec_from_file_location('quality_gate', Path(__file__).with_name('eval-quality-gate.py'))
gate = importlib.util.module_from_spec(spec)
spec.loader.exec_module(gate)

class QualityGateTests(unittest.TestCase):
    def setUp(self):
        self.root = Path(__file__).resolve().parents[2]
        self.policy = json.loads((self.root / 'evals/quality-policy.json').read_text())
        cases = [{'Id': p.parent.name, 'Hash': gate.case_hash(p.parent)} for p in (self.root / 'evals/golden').glob('*/case.yaml')]
        samples = [{'Variant': variant, 'Repetition': n, 'Result': {'CaseId': c['Id'], 'Score':100, 'Passed':True,
                    'PromptTemplateId':'executor/run','PromptTemplateVersion':1,'ContractPassed':True, 'ExitCode':0, 'TimedOut':False, 'Judge':None}}
                   for variant in ['test-declaration-a', 'test-declaration-b'] for c in cases for n in [1,2]]
        self.report = {'SchemaVersion':1, 'IsFixture':False, 'State':'completed',
                       'Manifest':{'Repetitions':2, 'SourceFingerprint':gate.source_fingerprint(self.root), 'Cases':cases,
                                   'Variants':[{'Name':v,'PromptTemplateId':'executor/run','PromptTemplateVersion':1} for v in ['test-declaration-a','test-declaration-b']],
                                   'PromptSources':[{'Variant':v,'Path':p,'Hash':gate.digest((self.root/p).read_bytes().decode('utf-8-sig').encode())}
                                                    for v in ['test-declaration-a','test-declaration-b']
                                                    for p in ['director/roles.md','.agents/skills/work-package-executor/SKILL.md','prompts/executor/run.v1.md']]},
                       'Budget':{'StopReason':None,'Calls':len(samples),'MaxCalls':100,'AccountedUsd':1,'LimitUsd':2}, 'Samples':samples}

    def test_valid_declaration_meets_minimum_policy(self):
        self.assertEqual(gate.validate(self.report, self.root, self.policy),84)

    def test_actual_quality_drop_fails(self):
        self.report['Samples'][0]['Result']['Passed']=False
        with self.assertRaisesRegex(ValueError, 'Quality baseline failed'):
            gate.validate(self.report,self.root,self.policy)

    def test_stale_prompt_or_router_fingerprint_fails(self):
        self.report['Manifest']['SourceFingerprint']='stale'
        with self.assertRaisesRegex(ValueError,'fingerprint is stale'):
            gate.validate(self.report,self.root,self.policy)

    def test_synthetic_control_never_satisfies_provider_gate(self):
        self.report['IsFixture']=True
        with self.assertRaisesRegex(ValueError,'provider experiment'):
            gate.validate(self.report,self.root,self.policy)

    def test_duplicate_and_missing_case_are_rejected(self):
        self.report['Samples'].append(copy.deepcopy(self.report['Samples'][0]))
        with self.assertRaisesRegex(ValueError,'Duplicate'):
            gate.validate(self.report,self.root,self.policy)
        self.report['Samples']=self.report['Samples'][2:-1]
        with self.assertRaisesRegex(ValueError,'omits'):
            gate.validate(self.report,self.root,self.policy)

    def test_protected_provider_baseline_detects_drop_even_if_minimum_policy_is_lower(self):
        previous=copy.deepcopy(self.report)
        self.policy['minimumMedianScore']=75
        for s in self.report['Samples']: s['Result']['Score']=75
        with self.assertRaisesRegex(ValueError,'regressed'):
            gate.validate(self.report,self.root,self.policy,previous)

    def test_budget_stop_and_missing_contract_do_not_qualify(self):
        self.report['Budget']['StopReason']='UnknownCallCost'
        with self.assertRaisesRegex(ValueError,'budget'):
            gate.validate(self.report,self.root,self.policy)

        self.report['Budget']['StopReason']=None
        self.report['Samples'][0]['Result']['ContractPassed']=False
        with self.assertRaisesRegex(ValueError,'contract'):
            gate.validate(self.report,self.root,self.policy)

    def test_missing_template_execution_cannot_qualify_as_prompt_evidence(self):
        del self.report['Manifest']['Variants'][0]['PromptTemplateVersion']
        with self.assertRaisesRegex(ValueError, 'selected production'):
            gate.validate(self.report,self.root,self.policy)

    def test_mislabelled_sample_version_is_rejected(self):
        self.report['Samples'][0]['Result']['PromptTemplateVersion']=2
        with self.assertRaisesRegex(ValueError, 'provenance'):
            gate.validate(self.report,self.root,self.policy)

    def test_template_files_and_renderers_are_watched(self):
        files=gate.source_files(self.root)
        self.assertIn('prompts/executor/run.v1.md', files)
        self.assertIn('src/Hrm.Application/Features/WorkRequests/Execution/RunPromptRenderer.cs',files)

    def test_provider_fallback_and_policy_sources_are_watched(self):
        files=gate.source_files(self.root)
        self.assertIn('libs/ConnectAI/Resilience/default-policies.json',files)
        self.assertIn('libs/ConnectAI/Cli/CodexCliAdapter.cs',files)
        self.assertIn('src/Hrm.Infrastructure/Providers/ProviderFallbackRouter.cs',files)

    def test_memory_context_sources_are_watched_and_change_fingerprint(self):
        files=gate.source_files(self.root)
        target='src/Hrm.Infrastructure/Memory/PromptContextBuilder.cs'
        self.assertIn(target,files)
        self.assertIn('src/Hrm.Application/Features/Memory/ProjectMemory.cs',files)
        with tempfile.TemporaryDirectory() as temp:
            root=Path(temp)
            for path in files:
                destination=root/path
                destination.parent.mkdir(parents=True,exist_ok=True)
                shutil.copyfile(self.root/path,destination)
            before=gate.source_fingerprint(root)
            (root/target).write_text((root/target).read_text()+'\n// changed context assembly\n')
            self.assertNotEqual(before,gate.source_fingerprint(root))

    def test_preview_planning_and_routing_sources_are_watched(self):
        files=gate.source_files(self.root)
        for path in ['prompts/preview/plan.v1.md',
                     'src/Hrm.Infrastructure/Preview/PreviewPlanner.cs',
                     'src/Hrm.Application/Features/Preview/CostEstimator.cs',
                     'src/Hrm.Application/Features/Preview/PlanPreviewService.cs']:
            self.assertIn(path,files)

    def test_cli_detects_actual_role_changes_and_requires_fresh_evidence(self):
        with tempfile.TemporaryDirectory(prefix='eval-gate-') as temp:
            root = Path(temp)
            for path in gate.source_files(self.root):
                target = root / path
                target.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(self.root / path, target)
            shutil.copytree(self.root / 'evals/golden', root / 'evals/golden')
            def git(*args):
                return subprocess.check_output(['git', *args], cwd=root, stderr=subprocess.PIPE, text=True).strip()
            git('init', '-q'); git('config', 'user.name', 'Eval gate test'); git('config', 'user.email', 'eval@localhost.invalid')
            git('add', '-A'); git('-c', 'commit.gpgsign=false', 'commit', '-qm', 'baseline')
            base = git('rev-parse', 'HEAD')
            role = root / 'director/roles.md'
            role.write_bytes(role.read_bytes() + b'\nChanged test prompt\n')
            git('add', 'director/roles.md'); git('-c', 'commit.gpgsign=false', 'commit', '-qm', 'change role')
            report = root / 'evidence.json'
            command = ['python3', '-B', str(Path(__file__).with_name('eval-quality-gate.py')),
                       '--root', str(root), '--base', base, '--report', 'evidence.json']
            missing = subprocess.run(command, capture_output=True, text=True)
            self.assertEqual(missing.returncode, 1)
            report.write_text(json.dumps(self.report))
            stale = subprocess.run(command, capture_output=True, text=True)
            self.assertEqual(stale.returncode, 1)
            self.assertIn('stale', stale.stderr)
            self.report['Manifest']['SourceFingerprint'] = gate.source_fingerprint(root)
            for source in self.report['Manifest']['PromptSources']:
                source['Hash'] = gate.digest((root / source['Path']).read_bytes().decode('utf-8-sig').encode())
            report.write_text(json.dumps(self.report))
            current = subprocess.run(command, capture_output=True, text=True)
            self.assertEqual(current.returncode, 0, current.stderr)

if __name__ == '__main__':
    unittest.main()
