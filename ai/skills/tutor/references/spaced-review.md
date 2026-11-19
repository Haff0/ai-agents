# Cards and spaced review

Cards live in `<learning-dir>/<topic-slug>/cards.md`. The format is plain markdown so it can be read in a notes app and found with a text search for `due:`.

## Card format

```markdown
### <topic-slug>-<number>
- type: concept | procedure | vocab | pattern
- q: <question or pattern drill prompt, answerable only by recalling/generating>
- a: <short answer or example sentences>
- source: <exact URL with #anchor or #:~:text=...>
- learned: 2026-11-04
- due: 2026-11-05
- box: 1
- streak: 0
- lapses: 0
```

`box` is the interval level (1-6). `streak` counts consecutive successful recalls, `lapses` counts how many times the card was missed.

## Writing good cards
- **Atomic**: one fact, one step, or one target pattern per card. Split a card that needs "and" in its answer.
- **Source-backed**: every card must carry a valid `- source: <URL>` pointing directly to the exact documentation section or line (with `#heading` or text fragment `#:~:text=...`), enabling the learner to jump straight to the authoritative reference when reviewing.
- **Recall, not recognition**: avoid yes/no and obvious multiple choice. Prefer "What does X do and why?", "What is the next step after Y?", "Write 2 different sentences using pattern Z".
- **Four types**:
  - `concept`: why, how it works, rules of the mental model.
  - `procedure`: steps to do the goal task, or the next step after step N.
  - `vocab`: cloze sentence with the target word blanked, from the learner's own context.
  - `pattern`: prompt requiring the learner to generate 2-3 distinct new sentences, commands, code variations, or multi-perspective explanations using the target pattern across varied contexts ("quen tay, quen mắt").
- **Context-bearing**: write the question so it makes sense a month later, without the session open.
- **Few and good**: at most 8 new cards per session. Drop low-value cards instead of reviewing them forever.

## Schedule

| box | interval after a successful recall |
|---|---|
| 1 | 1 day |
| 2 | 3 days |
| 3 | 7 days |
| 4 | 14 days |
| 5 | 30 days |
| 6 | 60 days |

New cards start at `box: 1` with `due` = learned date + 1 day.

## Grading and rescheduling
Judge the learner's answer yourself and tell them the grade. The learner may override.

| Grade | Meaning | Update |
|---|---|---|
| **Got it** | Correct without a hint, reasonably fast (or valid sentences generated) | `box` + 1 (cap 6), `streak` + 1, `due` = today + interval of the new box |
| **Hesitated** | Correct only with a hint, or partly correct / minor grammar slip | `box` unchanged, `streak` = 0, `due` = today + interval of the current box |
| **Missed** | Wrong, blank, or pattern misused | `box` = max(1, `box` - 2), `streak` = 0, `lapses` + 1, `due` = tomorrow |

A card with `lapses` of 3 or more is a sign the card is badly written or the concept is not understood: rewrite the card, or go back and re-teach the concept in a smaller step.

## Running a review session
1. Collect cards with `due` on or before today from all topics.
2. Order by most overdue first, then interleave topics. Cap at 10-15 cards.
3. For each card: ask `q` only, wait for the answer, grade, give specific feedback, show `a` and provide `source` link if needed. For key concept cards ask a confidence guess first.
4. After the last card, update every reviewed card in `cards.md` in one edit.
5. Report: cards reviewed, grades, next due date, any card with repeated lapses.

If nothing is due, say so and give the next due date. If the learner is far behind (many overdue), do not punish the backlog: review the 10 most overdue and reset the rest gently by spreading them over the coming days.

## Scripted scheduling

`python ai/tools/Get-DueCards.py list` returns today's due cards (questions only, most overdue first, topics interleaved, capped). After grading, apply all grades at once: `python ai/tools/Get-DueCards.py grade <card-id>=got <card-id>=missed ...`. The script updates `box`, `streak`, `lapses` and `due` exactly as the table above; the grading judgement stays yours.
