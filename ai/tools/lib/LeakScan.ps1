# Secret checks shared by the publish, delivery and review-diff scripts. Pure functions: callers run git.
# Findings name the file and the rule only; a matched value is never returned or printed.

$script:SecretPathRules = @(
    '(?i)(^|/)secrets/'
    '(?i)(^|/)\.env(\.(?!example$|sample$)[^/]*)?$'
    '(?i)\.(pem|key|pfx|p12)$'
    '(?i)(^|/)(credentials?|secrets?)[^/]*\.(json|txt|ya?ml|env|ini)$'
    '(?i)(^|/)[^/]*token[^/]*\.(json|txt|key)$'
    '(?i)(^|/)id_(rsa|ed25519)'
)

$script:SecretLineRules = [ordered]@{
    'private-key'       = '-----BEGIN [A-Z ]*PRIVATE KEY-----'
    'aws-access-key'    = '\bAKIA[0-9A-Z]{16}\b'
    'github-token'      = '\b(gh[pousr]_[A-Za-z0-9]{36}|github_pat_[A-Za-z0-9_]{40,})'
    'atlassian-token'   = '\bAT(ATT|CTT)[A-Za-z0-9_\-=]{30,}'
    'anthropic-api-key' = '\bsk-ant-[A-Za-z0-9_\-]{20,}'
    'slack-token'       = '\bxox[baprs]-[A-Za-z0-9\-]{20,}'
    'connection-string' = '(?i)(server|data source)=[^"'']*;[^"'']*(password|pwd)=(?![<{$*%])[^;"'']{6,}'
}

function Find-SecretPaths {
    param([string[]]$Paths)
    foreach ($p in @($Paths)) {
        if (-not $p) { continue }
        $n = $p.Trim().Trim('"') -replace '\\', '/'
        foreach ($rule in $script:SecretPathRules) {
            if ($n -match $rule) { "$n (secret-like path)"; break }
        }
    }
}

# $DiffLines: output of 'git diff' or 'git log -p'. Only added lines are checked.
function Find-SecretLines {
    param([string[]]$DiffLines)
    $file = '?'
    foreach ($l in @($DiffLines)) {
        if ($l -cmatch '^\+\+\+ (b/)?(.+)$') { $file = $Matches[2]; continue }
        if (-not $l -or $l[0] -ne '+') { continue }
        foreach ($name in $script:SecretLineRules.Keys) {
            if ($l -cmatch $script:SecretLineRules[$name]) { "$file ($name)" }
        }
    }
}
