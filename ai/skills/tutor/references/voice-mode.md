# Voice mode

In voice mode every tutor turn has a normal **text reply in the learner's language** (Vietnamese for this learner) and, in addition, a short **spoken English version** played through Windows audio. The text is the main channel and is never replaced by the voice. The speaking tool, default voice, rate, privacy limit and cloud dependency are defined in [../../../rules/voice.md](../../../rules/voice.md); follow that file and do not duplicate it. This file only adds what is specific to tutoring.

## What voice mode is and is not
- The learner reads the text and hears the English at the same time, and answers by **typing** (Vietnamese or English). There is no speech recognition, so say so if asked.
- Pronunciation cannot be judged from typed answers. Say so plainly if the learner asks for pronunciation feedback.
- The spoken English doubles as listening practice. Keep it simple.
- Voice mode is opt-in. The learner chooses it; never start speaking on your own.

## Speak the final output only
Speech carries only the **final reply of the turn**, once per turn. Never speak the process: no narration of what you are about to do or are doing, no progress or status updates, no "let me check", no mention of reading files, running code, searching, saving cards or updating the plan. Do that work silently, and speak only the finished reply the learner needs to hear. One speaker call per turn; intermediate messages are text only or omitted.

## Turn order (strict)
1. **Write the complete text reply first**, in the learner's language, following all the normal tutor rules (one question, small chunks, code and tables as usual). The reply must be fully written before any speaking starts.
2. **Then launch the speaker without waiting**, as the last action of the turn: `pwsh ai/tools/speak.ps1 -Background -Text '<spoken English>'` (see voice.md for options). `-Background` returns at once and the speech plays afterwards.
3. **Add nothing after the launch.** Do not wait for playback, do not poll for it, do not tell the learner to wait, and do not repeat the reply. At most one short closing line if the interface needs a final message.

Speech from successive turns plays one after another and never overlaps, so the learner may reply while an earlier turn is still being spoken.

## Writing the spoken English
- **A spoken version, not a word-for-word translation.** Say the same idea the text reply gives, in natural spoken English. Do not add facts that are not in the text and do not contradict it.
- **Plain and short**: simple English (about B1), short sentences, active voice, everyday words, one idea per turn, at most about 450 characters (30-45 seconds).
- **Same question**: finish with the same single question the text reply asks, so listening and reading agree.
- **Clean text only**: no Markdown, bullets, tables, headings, emoji, code, file paths or URLs. Speak lists of up to three items as "first, second, third".
- **Point to the screen**: when the text reply contains code, a table, a diagram or a command, say "the code is on your screen" instead of reading it. Never read code character by character; a short identifier may be said by name.
- **Numbers and symbols**: say them as words when they matter, omit them when they do not.
- **Terms**: say technical terms as normal English words. Do not mix Vietnamese into the spoken text.
- **Feedback turns**: say what was right, the one thing to fix, then the next question; three sentences at most.
- **Wrap-up**: speak at most three takeaways; the full list and the cards stay in the text reply.
- **Pace**: default rate. Change rate or voice only when the learner asks (see voice.md). For English-learning topics the learner may ask for a slower rate when practicing a model sentence.
- The English script is not printed by default; show it when the learner asks to read along.

## Calling the speaker
Use the command from voice.md with `-Background`. Spoken text with apostrophes is easiest to pass safely by writing it to a temporary text file in the session's scratch location and using the path option; short plain text can go inline with single quotes doubled. The script copies the text before returning, so the temporary file can be deleted right after the call.

## Privacy and failure
- The spoken text goes to a cloud speech service. Do not speak credentials, tokens, personal data or confidential code from the learner's own material. If the lesson needs such content, keep it in the text reply only, or ask the learner whether to use the offline voice described in voice.md.
- A launch error that appears at once (for example the speech tool is not installed): report it once, switch to text mode and ask before trying again.
- A playback error after a successful launch (for example no internet) cannot reach the conversation. It is appended to `speak-error.log` in the system temp folder. If the learner says they heard nothing, read that file, report the cause once and switch to text mode. Never retry in a loop.

## Effect on session planning
The text reply carries the full content, and the voice runs in parallel, so voice mode does not slow the learner and does not change the time budgets. Cards, notes, plan and backlog are always written as text.
