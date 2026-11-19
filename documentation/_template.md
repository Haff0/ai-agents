# <Feature Or Flow Name>

## Purpose

Explain the business rule or workflow in 2-4 sentences.

## When To Read This

- Use this doc when investigating `<ticket type / feature area / symptom>`.
- Prefer `<related-rule-doc.md>` first when the question is about shared business rules.

## Last Verified From Code

- Date: `yyyy-mm-dd`
- Workspace: `<workspace root>` (resolve with `git rev-parse --show-toplevel`)
- Repos checked:
  - `Membership`
  - `Ticketing`

## Entry Points

- `src/Membership/BoApi/...` - `<method or class>`
- `src/Ticketing/BoApi/...` - `<method or class>`

## Inputs

- `<input model / entity / field>`

## Flow

1. `<step>`
2. `<step>`
3. `<step>`

## Business Rules

- `<rule>`

## Key Logic

- `<implementation detail that matters for behavior>`

## Side Effects

- `<database writes / external calls / background jobs / emails>`

## Edge Cases

- `<edge case>`

## Dependencies

- `<service / repository / helper / external API>`

## Related Docs

- [`<doc-name>.md`](<doc-name>.md)

## Not Determined From Code

- `<unknown or assumption that still needs verification>`
