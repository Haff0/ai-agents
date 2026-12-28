# Extra handover steps per project

Read by step 6 of `task-workflow`. A repo not listed here has no extra step.

## ecr-tms-api: check CodeRabbit comments

When the task has an open PR, after it is created or pushed to:

1. Run skill `pr-comments` on the PR and handle the CodeRabbit threads (read-only: nothing is posted or resolved on the PR).
2. Report which comments are valid and ask before fixing them.
3. CodeRabbit not finished yet (no comment from it): do not wait or poll; record "CodeRabbit: pending" in the task log and say so in the reply.
