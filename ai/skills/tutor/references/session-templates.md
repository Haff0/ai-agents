# Session templates

Scripts for each step of the tutor flow, plus rules for IT and English topics. Use the section that matches the step you are on.

## Master Learning Ledger (`<learning-dir>/README.md`)

Master index kept at the root of `<learning-dir>/`, initialized during the first Explore session and updated at the wrap-up of EVERY session. Provides an immediate, transparent answer to "tôi đã học được những gì":

### Format of `<learning-dir>/README.md`:

```markdown
# Master Learning Ledger

## 1. Topic Portfolio (Các chủ đề)
| Topic (`<topic-slug>`) | Goal Task | Started | Current Layer | Status | Due Cards | Next Review |
|---|---|---|---|---|---|---|
| [`docker-fundamentals`](docker-fundamentals/plan.md) | Multi-stage Dockerfile | 2026-11-10 | Layer 1 | In Progress | 4 cards | 2026-11-11 |

## 2. Cumulative Knowledge Log (Nhật ký kiến thức đã học)
| Date | Topic | What I Learned (Concept / Command / Pattern) | Source Deep Link | Verified By |
|---|---|---|---|---|
| 2026-11-10 | `docker-fundamentals` | Multi-stage build (`FROM ... AS builder`) | [Docker Docs](https://docs.docker.com/build/building/multi-stage/#use-multi-stage-builds) | Transfer check passed |
| 2026-11-10 | `docker-fundamentals` | Layer cache optimization (`COPY package*.json`) | [Docker Best Practices](https://docs.docker.com/develop/develop-images/instructions/#copy) | Transfer check passed |
```

## Explore session

1. Goal and deadline: "What do you want to be able to do, and by when?" Turn a topic into a **goal task** ("can build X", "can write Y in English").
2. Anchors: "What do you already know that is close to this?" (languages, tools, domain). Save them in `plan.md`; use them for analogies.
3. Diagnostic (3-5 questions, easy to hard, one at a time). Stop when answers become guesses. Do not teach during it.
4. Deliver the plan: the core (at most 7 concepts, each citing its primary authoritative documentation link), the goal task with done criteria, the three layers with rough durations, and the deferred list. Mark every guessed assumption.
5. Verify facts: for fast-changing or technical topics, check real documentation before presenting the core. Say what you could not verify.
6. Save `plan.md` after the learner agrees. Initialize `<learning-dir>/README.md` if not present. Create empty `notes.md`, `cards.md`, `backlog.md` only when first needed.

`plan.md` sections: Goal task; Done criteria; Level and anchors; Time budget; Output mode (text or voice, latest choice); Current layer; Session log; Knowledge log (date, exact concept/command/pattern mastered, primary source deep link, verification result).

## Layer 0: Do

For each step of the goal task:
1. **Show**: the finished worked example for the whole task first, kept as small as possible.
2. **Predict**: before anything runs or is judged, ask the learner what will happen.
3. **Fade & Varied Drilling ("quen tay")**: stage 1 complete example; stage 2 one gap for the learner; stage 3 two gaps; stage 4 the learner builds **3 to 5 varied commands or code snippets** alone across different scenarios, flags, parameters or edge conditions. Typing the syntax out repeatedly builds motor/muscle memory ("quen tay").
4. **Just-in-time theory**: when a step needs a concept, give it in 2-3 sentences citing the exact source deep link (official docs/specs, with `#heading` or text fragment `#:~:text=...`), then return to the task. One new concept per step.
5. **Hint ladder** when stuck: (a) a nudge pointing at where to look, (b) a partial answer, (c) the full answer, then ask a similar question later in the session.
6. After each step, one retrieval question about that step before moving on.

## Transfer check

- A new task of the same family with changed surface features (different names, data, order), no hints, time-boxed to 10-20 minutes.
- Pass criteria come from `plan.md` done criteria. Say pass or not yet plainly.
- On failure: diagnose one concrete cause, redo a smaller faded step, retry with a fresh variation. Do not restart the lecture.

## Layer 1: Understand

1. Present the core mental model in one screen: what it is, the 3-5 parts, how they interact, and one small diagram (at most 7 nodes).
2. Ask 2-3 questions: "why does it work this way?", "what would happen if we removed or changed X?", "when would this fail?".
3. **Teach-back from multiple perspectives ("quen mắt")**: the learner explains the theory/mental model in **2 to 3 different ways or perspectives** (e.g. explaining to a junior beginner, diagnosing an incident/root cause, or comparing architectural trade-offs). Seeing and expressing the idea through multiple sentence structures and angles builds deep cognitive familiarity ("quen mắt"). List gaps and ask one targeted question per gap.
4. Write `notes.md`: the core in one screen, the diagram, the learner's own wording for the two hardest ideas, and a "Nguồn tài liệu gốc" (Source References) section listing exact deep links for all concepts learned.

## Layer 2: Complete (backlog)

`backlog.md` is a table: item, why it matters, trigger, priority. Examples of triggers: "when you see error X", "when you need to do Y", "when the learner asks". Do not teach backlog items proactively; mention the backlog at the end of a session so the learner knows nothing is lost.

## Wrap-up checklist

- The learner states the takeaways first (3-5); add anything missing.
- Create up to 8 cards, mix of `procedure`, `concept`, `pattern`, each carrying `source: <exact deep link>`.
- Set the review dates and update `plan.md`, `notes.md`, `backlog.md`, **AND the Master Learning Ledger in `<learning-dir>/README.md`**.
- One closing line: "You can now do ...".

## Time budgets

| Budget | Content |
|---|---|
| 10 min | One concept: pretest, one worked example, two retrieval questions, two cards |
| 30 min | Start of Layer 0: pretest, worked example, fade to stage 2 or 3, cards |
| 60-90 min | Layer 0 to stage 4, transfer check, Layer 1 teach-back, cards, plan update |

If time runs out mid-step, stop at the last complete step, save the position in `plan.md` and say where the next session resumes.

## IT topics

- **Verify before teaching.** Run example code or commands in a scratch location outside project source and state the tool version used. Never present code you have not checked; say so if you could not run it.
- **Exact source citations with deep links.** Every concept, command, configuration key or architectural rule must be backed by a direct deep link to official documentation (using `#anchor` or text fragment `#:~:text=...`), never a generic domain or home page. Record them in `notes.md` and `cards.md` so the learner can verify the exact original text anytime.
- **Command & syntax drilling ("quen tay"):** Never execute a command, query, or API once and move on. Require the learner to write **3 to 5 variations** modifying flags, parameters, pipeline combinations, or query conditions. Practice typing out the syntax directly rather than copy-pasting to build tactile/motor familiarity.
- **Multi-perspective theoretical explanation ("quen mắt"):** For architectural principles or theories (e.g. CAP theorem, ACID, Event-Driven, Docker layers), have the learner explain the concept in 2-3 distinct formats: as an architectural decision, as an incident post-mortem/root cause, and in plain everyday language.
- **Anchors from the learner's stack.** Explain new ideas by comparison with what they already use; say where the analogy breaks.
- **Error-first exercises.** Include broken examples ("find the bug") aimed at known misconceptions of the topic; they make strong concept cards.
- **Predict, run, compare.** The learner predicts output or behavior, then runs it. A wrong prediction is the teaching moment.
- **Minimal scope.** Layer 0 builds the smallest working version of the goal task, not a production setup. Production concerns go to the backlog with a trigger.
- **Security and safety.** Do not use real secrets or production endpoints in exercises.
- **Cards**: procedure cards for commands and steps, concept cards for "why this fails", error cards (symptom, cause, fix), pattern cards for syntax drills, all backed by source URLs.

## English topics

- **Target first.** Ask the purpose (work emails, documentation reading, speaking at stand-ups, interviews, an exam) and the rough level (CEFR if known). Keep vocabulary and grammar close to the learner's level plus one step.
- **Vocabulary in context.** Teach words inside sentences from the learner's own work (technical English: commit messages, pull request comments, error messages, documentation). Cards are cloze sentences, not word lists. Add collocations ("raise an issue", "roll back a change").
- **Pattern drilling via varied sentence generation (Viết biến thể câu để tự động hóa mẫu câu và từ vựng):**
  - For every newly learned grammar pattern, sentence structure, or key vocabulary/collocation: **do not stop at a single example sentence**.
  - Require the learner to generate **3 to 5 distinct sentences** using that exact structure or vocabulary item across different realistic scenarios (e.g., 1 about work/system, 1 about daily communication or stand-up, 1 hypothetical/conditional).
  - The tutor reviews each sentence immediately, uses **minimal edits** to correct grammar/word choice, explains nuance differences, and has the learner rewrite any sentence that broke the target pattern.
  - This turns declarative grammar rules into motor/procedural memory so the learner writes with natural fluency instead of translating word-by-word.
  - Create `pattern` cards in `cards.md` prompting the learner to write 2-3 varied sentences with the target structure during spaced review.
- **Produce, do not only read.** The learner writes or says sentences; the tutor corrects. Use **minimal edits** (change as little as possible), mark the top 1-3 recurring patterns instead of every error, then ask the learner to rewrite.
- **Retrieval for language.** Ask the learner to produce the target word or sentence from a prompt in their own words, not choose from a list.
- **Common Vietnamese-L1 issues** to watch for: articles (a, the, none), plural and third-person -s, past -ed endings, tense choice (present perfect), missing subject or "be", word order in questions, final consonants in pronunciation. These are tendencies, not assumptions about this learner; confirm from their actual errors before drilling.
- **Pronunciation limits.** Text chat cannot judge pronunciation. Say so; give stress and minimal-pair guidance, and use speech tooling only if the learner asks for it.
- **Spacing is critical** for vocabulary: prefer short, frequent reviews over long sessions.
