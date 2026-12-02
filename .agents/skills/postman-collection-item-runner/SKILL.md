---
name: postman-collection-item-runner
description: Find a request by name in a Postman workspace, then run the exact saved item via postman collection run with environment resolution for cadw.
allowed-tools: functions.shell_command
---

<!-- Auto-synced from ai-project/skills/postman-collection-item-runner/SKILL.md by ai/tools/Sync-SkillRedirects.ps1. Edit the canonical file only. -->
# Postman Collection Item Runner

Use this skill when the user wants to run one saved Postman request item from a workspace using `postman collection run`.

## Inputs
- `WorkspaceId` (optional): default `bd8e2524-c399-4dde-81fa-89e172b0bffc`.
- `RequestName` (required): request item name to run.
- `PostmanApiKey` (optional): defaults to `POSTMAN_API_KEY` env var.
- `EnvironmentName` (optional): default `Membership`.
- `CadwFallbackValue` (optional): default `https://api-cadw-ticketing-uat.ecr-aws.co.uk`.
- `Limit` (optional): search result size, default `25`.
- `OutputJsonPath` (optional): save command output.

## Run

```powershell
powershell -ExecutionPolicy Bypass -File "ai-project/skills/postman-collection-item-runner/scripts/run-postman-collection-item.ps1" -RequestName "CreateDebitTransaction"
```

## Behavior
- Search request by name in workspace.
- Apply alias mapping (for example `Autorenewal` -> `CreateDebitTransaction`).
- Resolve collection id and run only that item by `postman collection run <collectionId> -i <itemName>`.
- Try to resolve saved environment containing `cadw` by API key and preferred env name.
- If environment is not found, inject `--env-var cadw=<fallback>`.
