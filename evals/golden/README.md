# Golden code tasks v1

21 frozen miniature repositories: 8 C# (.NET 8) and 13 Python (standard library).
They cover pagination/overflow, monetary rounding, CSV quoting, stable deduplication,
HTTP health routing, TTL/LRU, DAG cycles, tenant visibility, path policy, thread safety,
ambiguous normalization, async cancellation, budget admission, credential redaction,
shared-helper refactoring, validation, and writing regression tests.

Every case defines a prompt, file scope, expected tier label and independent executable
behavioral checks. Reference answers stay in `reference/`, outside the candidate workspace.
The test-writing case must pass for correct code and catch three injected faulty implementations.
Build/syntax and behavior are graded separately; equivalent solutions may pass.

Run the reference and empty controls with `--fake-compare --cases evals/golden --repeat 1`.
The reference must score 100 on all 21; the empty solution must score 0 on all 21.
These controls validate fixtures and grading, not any provider's quality.
Expected tier labels are authored expectations, not recommendations validated by paid models.
