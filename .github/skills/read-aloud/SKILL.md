---
name: read-aloud
description: Use when the user asks to have something read aloud or spoken ("đọc lên", "đọc to", "đọc cho tôi nghe", "giải thích bằng giọng nói", "read it aloud", "speak it"), including explaining a file section by section with speech. Uses ai/tools/speak.ps1. Never use unless the user asked for speech.
---

<!-- Auto-synced from ai/skills/read-aloud/SKILL.md by ai/tools/Sync-SkillRedirects.ps1. Edit the canonical file only. -->
# Read aloud

Speech is opt-in. Only speak when the user explicitly asks for it in this request or earlier in the session.

## Source of truth

Read and follow [../../rules/voice.md](../../../ai/rules/voice.md). It defines the default voice, rate and voice options, the privacy limit and how to prepare the spoken text. Do not duplicate those rules here.

## Steps

1. Decide what to speak. If the user named a file, read it and split it by heading or paragraph. If they asked you to read your own answer, speak that answer.
2. Check sensitivity. Do not send credentials, tokens, personal data or confidential code to the cloud voice. If the content is sensitive, ask first and use an offline voice (`Microsoft An` through `System.Speech`, or Piper).
3. For each section, write the short explanation in chat, then speak the same text:
   `pwsh ai/tools/speak.ps1 -Text '<spoken text>'` (use `-Path <txt file>` for long text).
   The script blocks until playback ends, so run sections one after another.
4. Strip Markdown symbols, tables, code and URLs from the spoken text. Keep each call under about 1000 characters.
5. For long files, ask whether to continue after a few sections.
6. If the script fails (no internet, `edge-tts` missing), say so and report the error. Do not retry silently in a loop.
