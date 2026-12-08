---
name: csharp-coding-standards
description: C# coding standards and best practices for this project - naming, formatting, async, null safety, DI, business-logic specifics (seat/price calculation, error handling) and commenting. Use when writing or reviewing C# code. Vietnamese triggers - quy tắc code C#.
---

<!-- Auto-synced from ai-project/skills/csharp-coding-standards/SKILL.md by ai/tools/Sync-SkillRedirects.ps1. Edit the canonical file only. -->
# C# Coding Standards & Best Practices

These rules keep the C# code clean, consistent and maintainable. All code changes must follow them. Formatting itself is enforced by CSharpier (`ai/rules/csharpier.md`). Structure and readability (SOLID, function length, nesting, self-review checklist) are governed by `ai/rules/clean-code-solid.md`.

## 1. Naming conventions

- **PascalCase**: Class, Method, Property, Interface, Struct, Enum.
  - Interfaces start with `I` (for example `ITicketingService`).
- **camelCase**: local variables and method parameters.
- **_camelCase** (private fields): every private field starts with an underscore (for example `_dbContext`, `_encryptionService`).
- **Constants**: PascalCase (common in .NET) or ALL_CAPS.

## 2. Code formatting

- **Braces**: Allman style (opening brace on its own line).

    ```csharp
    public void MyMethod()
    {
        if (condition)
        {
            // Do something
        }
    }
    ```

- **Indentation**: 4 spaces, no tabs.
- **Spaces**:
  - A space after a comma (`,`).
  - Spaces around operators (`+`, `-`, `==`, `&&`, etc.).
  - No space between a method name and its opening parenthesis.

## 3. Best practices

- **Async/Await**: use asynchronous programming for all I/O (database, API calls). Always suffix async methods with `Async`.
- **Var**: use `var` when the type is obvious from the right-hand side (for example `var list = new List<string>();`). Avoid it when the type is not obvious.
- **Null safety**:
  - Use `?` for nullable types.
  - Use pattern matching for null checks: `if (variable is null)`.
- **LINQ**: prefer method syntax for simple queries and query syntax when the query is too complex.
- **Dependency injection**: always inject dependencies through the constructor. Avoid the Service Locator pattern.

## 4. Business logic specifics

- **Seat calculation**: when computing seats or tickets, always multiply `PassengerType.Number` by `Quantity`.
  - Formula: `TotalSeats = Quantity * (PassengerType.Number ?? 1)`
- **Price calculation**: always handle prices as `decimal` to avoid rounding errors.
- **Error handling**: use `ErrorModel` or the project's standard result types to return error messages instead of throwing exceptions for ordinary business errors.

## 5. Commenting

- Write comments in Vietnamese, short and concise (project convention).
- Explain "why" rather than "what" when the code does not explain itself.
- Use XML documentation (`///`) for public API methods.

## 6. Workflow and build

Whether `dotnet build` or `dotnet test` may run is decided only by `ai/rules/build-test.md`.

- **Self-check the code**: after writing a block of code, reread the whole function for anything that would break the build (wrong types, missing `using`, missing semicolons, and so on).
- **Rely on reading and IDE feedback while editing** instead of repeated builds after every single edit; run build and relevant unit tests once after all edits of the task are done per `ai/rules/build-test.md`.
- For `Membership`, `Ticketing` and `Stock`, run verification via the `fast-build` skill / `ai-project/tools/Deliver-JiraTask.ps1 -NoPush` in a `fast-build-<task>` worktree — never directly in `src/<Repo>` or the task worktree. New EF migrations follow the `add-migration` skill.
