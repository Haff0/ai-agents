# Second layer of the git gateway (ai/rules/git-gateway.md), sourced by the git hooks in this folder.
# It refuses ref changes and pushes made by an AI session that did not come through the gateway.
# A person's own terminal has none of these variables, so it is not affected.
# The list matches "protectedEnvironmentVariables" in ai/rules/git-guard-policy.json (checked by the tests).

block_direct_ai_git() {
    [ -n "${AI_GIT_GATEWAY-}" ] && return 0
    for name in CLAUDECODE AI_AGENT CLAUDE_CODE_ENTRYPOINT \
        CODEX_THREAD_ID CODEX_SESSION_ID CODEX_SANDBOX CODEX_SANDBOX_NETWORK_DISABLED CODEX_CI \
        CURSOR_AGENT COPILOT_CLI COPILOT_AGENT_SESSION_ID OPENCODE OPENCODE_SESSION_ID GEMINI_CLI \
        ANTIGRAVITY_CONVERSATION_ID ANTIGRAVITY_TRAJECTORY_ID; do
        eval "value=\${$name-}"
        if [ -n "$value" ]; then
            echo "[git-guard] BLOCKED - $1 by an AI session ($name is set) outside the gateway." >&2
            echo "[git-guard] Use: pwsh -NoProfile -File <workspace>/ai/tools/git/Invoke-Git.ps1 -C <repo dir> <git command>" >&2
            exit 1
        fi
    done
    return 0
}
