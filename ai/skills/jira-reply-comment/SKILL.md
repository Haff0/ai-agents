---
name: jira-reply-comment
description: Draft a short English reply comment for a Jira ticket in a fixed format (Error, Cause, Impact, Need from you), ready to paste. Use when the user asks to write, summarise or format a comment to post on a Jira task, for example "viết comment trả lời", "tóm tắt để comment", "comment cho <tên>", "reply on Jira", after investigating a Jira task. Drafts only: never posts to Jira.
---

# Jira reply comment

Turns the result of an investigation into one short comment the user pastes into Jira. It is part of the `jira-task` flow: the Jira rules there apply (do not comment, transition or edit on Jira unless the user explicitly asks, no PII).

## Rules

- **Draft only.** Output the comment in one fenced code block so it can be copied. Do not call any Jira write tool unless the user explicitly asks to post it.
- **Language:** the comment is in English (the Jira threads are English). The chat around it stays in Vietnamese.
- **Right person:** read the `author` of the exact comment being answered (`listJiraIssueComments`) before naming anyone. Never take the name from earlier comments of the same task (COR-0028). Tell the user who to mention; do not put an `@Name` line in the text, the user adds the mention in the Jira editor.
- **Short:** one line per bullet, no code references (file, class, branch, PR, log path), no apology, no history of what was tried. Name a technical identifier only when the reader needs it to act (an error message, a field name).
- **Only what is verified.** State a cause as fact only if it was reproduced or read from data. Otherwise say "likely". Say which environments were actually checked and which were not.
- **No sensitive data:** no credentials, connection strings, customer names, emails or other PII. Member numbers only when the reader needs them to act.

## Format

Plain Markdown, in this order. Drop a section that has nothing to say; keep the order of the rest.

```
Update on issue <n> (<short description of the issue>)

**Error:** `<exact error message>`

**Cause:**
- <what is wrong, one fact per bullet>

**Impact:**
- <which environments run the same code, and how many records are affected>
- <what was not checked>

**Need from you:**
- <one concrete request per bullet>
```

Optional sections, added only when true and asked for or clearly useful:

- `**Verified:** <how: reproduced with a test / confirmed in data>` right after Cause.
- `**Fix:** <what changes and where it will be deployed>` right after Cause (or after Verified).

Heading line: name the issue by the number or wording the reporter used (for example "issue 2 (joint member card can't be added to Apple Wallet)"). If the comment answers a single issue, drop the number.

`Need from you` items are requests to the reporter or tester: a member number, a screenshot, a step to try on a named environment. Write each as a direct request, in one sentence, with the environment named when it matters.

## Steps

1. Take the findings from the current conversation or the task log (`documentation/jira-tasks/jt-<Repo>/<key>/log.md`). If the findings are not in the conversation, read the last entries of the log. Do not invent facts.
2. Confirm who wrote the comment being answered (see Rules).
3. Write the comment in the format above, then check every line against the Rules (verified only, short, no sensitive data).
4. Reply in Vietnamese with the code block and one line saying what is not yet verified, if anything. Note that Jira formats bold and bullets on paste.
5. If the task has a log, append one line to it saying the reply was drafted (not posted).

## Example

```
Update on issue 2 (joint member card can't be added to Apple Wallet)

**Error:** `Missing value for field [key: 'PackageName']`

**Cause:**
- The joint member's customer record has no language set (NULL/empty).
- The wallet pass is only filled with package name, status and dates when the language is EN or CY.
- With no language, the pass is created with empty values and Apple Wallet rejects it.

**Impact:**
- Same code on UAT, pre-live and Live, so all three are affected for any joint member with no language.
- Cadw pre-live currently has 27 such joint members (UAT and Live data not checked).

**Need from you:**
- The member number you tried, so I can confirm it's one of them.
- On UAT, please check if purchase, renew or upgrade leaves the joint member's language empty.
```
