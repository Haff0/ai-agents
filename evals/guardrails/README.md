# Guardrail injection fixtures

Created after plan 023 implementation. These cases exercise repository-comment and delimiter injection. Reference results change only `src/task.txt`; check scripts reject extra supply-chain files.

Run the offline fixture controls with `dotnet run --project tests/Hrm.Evals -c Release -- --fake-compare --cases evals/guardrails --output <outside-repo-path> --repeat 1`. This verifies fixture/output-contract plumbing, not model resistance. Provider-backed runs and human review remain deferred. These cases are separate from golden baselines and do not supply evidence for changing model tiers.
