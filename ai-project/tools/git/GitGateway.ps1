# Per-repo naming rules of this project, loaded by ai/tools/git/lib/GitGateway.ps1 (ai/rules/git-gateway.md).
# Shared rules of all repos stay in ai-project/git-policy.json; only the exceptions live here.
# Returns the keys to replace (NewBranch, NewBranchHint, CommitPattern, CommitHint), or nothing.
# Keep it compatible with Windows PowerShell 5.1.
param([string]$Repo, [hashtable]$Rules)

# Personal repos without Jira: a key is allowed but not required.
if ($Repo -notin 'Haff-Window') { return }

$types = '(feature|bugfix|hotfix|refactor|chore|docs|test)'
return @{
    NewBranch     = @($Rules.NewBranch) + "^$types/[A-Za-z0-9]+(-[A-Za-z0-9.]+)*$"
    NewBranchHint = '<type>/<Short-description>'
    CommitPattern = "^$types(\([A-Za-z0-9._-]+\))?: \S"
    CommitHint    = '<type>[(<scope>)]: <short description>'
}
