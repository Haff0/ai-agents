# Head filter of the read-only database standard (ai/rules/database-access.md).
# Test-ReadOnlySql parses T-SQL with Microsoft ScriptDom and allows only what the allow-lists below name.
# Anything unknown, unparsable or impossible to check is rejected (fail closed). Dot-source to use.

$script:MaxSqlChars = 200000

$script:AllowedStatements = @(
    'SelectStatement', 'DeclareVariableStatement', 'SetVariableStatement', 'IfStatement', 'BeginEndBlockStatement',
    'PrintStatement', 'UseStatement', 'SetTransactionIsolationLevelStatement', 'PredicateSetStatement', 'SetStatisticsStatement'
)

# Node types that can write, run remote text or move server state even when they sit inside a SELECT.
$script:BlockedNodePattern = '^(OpenQuery|OpenRowset|AdHoc|BulkOpenRowset|InternalOpenRowset|DataModification|NextValueFor|CursorDefinition)'

$script:BlockedTableHints = @('HoldLock', 'PagLock', 'RepeatableRead', 'Serializable', 'TabLock', 'TabLockX', 'UpdLock', 'XLock')
$script:AllowedSetOptions = @('NoCount', 'AnsiNulls', 'AnsiPadding', 'AnsiWarnings', 'ArithAbort', 'ConcatNullYieldsNull', 'XactAbort')
$script:AllowedIsolationLevels = @('ReadUncommitted', 'ReadCommitted', 'Snapshot')

# Second, independent layer: reserved words that have no place in a read-only script, checked on the token stream
# (comments, string literals and [quoted] names are different token types, so they do not match).
$script:BlockedTokens = @(
    'Insert', 'Update', 'Delete', 'Merge', 'Truncate', 'Create', 'Alter', 'Drop', 'Into', 'Grant', 'Revoke', 'Deny',
    'Exec', 'Execute', 'Backup', 'Restore', 'Dump', 'Load', 'Shutdown', 'Kill', 'Dbcc', 'Bulk', 'WriteText', 'UpdateText',
    'Reconfigure', 'Commit', 'Rollback', 'Save', 'SetUser', 'Checkpoint', 'WaitFor', 'OpenQuery', 'OpenRowSet', 'OpenDataSource'
)

function Get-ScriptDomPath {
    $name = 'Microsoft.SqlServer.TransactSql.ScriptDom.dll'
    $patterns = @(
        "$env:ProgramFiles\Microsoft SQL Server Management Studio *\*\Common7\IDE\Extensions\Application\$name"
        "$env:ProgramFiles\Microsoft Visual Studio\*\*\Common7\IDE\Extensions\Microsoft\SQLDB\DAC\$name"
        "${env:ProgramFiles(x86)}\Microsoft SQL Server Management Studio *\Common7\IDE\Extensions\Application\$name"
        "$env:ProgramFiles\Azure Data Studio\resources\app\extensions\mssql\sqltoolsservice\Windows\*\$name"
    )
    foreach ($pattern in $patterns) {
        $hit = Get-Item -Path $pattern -ErrorAction SilentlyContinue |
            Sort-Object { [version]($_.VersionInfo.FileVersion -replace '[^\d.].*$', '') } -Descending |
            Select-Object -First 1
        if ($hit) { return $hit.FullName }
    }
    throw "T-SQL parser $name not found (install SSMS or Visual Studio SQL tools). Nothing was run."
}

function Get-TSqlParser {
    if (-not ('Microsoft.SqlServer.TransactSql.ScriptDom.TSqlFragment' -as [type])) { Add-Type -Path (Get-ScriptDomPath) }
    foreach ($version in 170, 160, 150, 140) {
        $type = "Microsoft.SqlServer.TransactSql.ScriptDom.TSql${version}Parser" -as [type]
        if ($type) { return $type::new($true) }
    }
    throw 'No supported T-SQL parser version in ScriptDom. Nothing was run.'
}

# Every node of the syntax tree, found by walking all properties that hold fragments.
function Get-SqlNode {
    param($Root)
    $fragmentType = 'Microsoft.SqlServer.TransactSql.ScriptDom.TSqlFragment' -as [type]
    $seen = [Collections.Generic.HashSet[object]]::new()  # reference equality
    $stack = [Collections.Generic.Stack[object]]::new()
    $stack.Push($Root)
    while ($stack.Count -gt 0) {
        $node = $stack.Pop()
        if (-not $seen.Add($node)) { continue }
        Write-Output $node
        foreach ($property in $node.GetType().GetProperties()) {
            if ($property.GetIndexParameters().Count -gt 0 -or $property.Name -eq 'ScriptTokenStream') { continue }
            $value = $property.GetValue($node)
            if ($null -eq $value -or $value -is [string]) { continue }
            if ($fragmentType.IsInstanceOfType($value)) { $stack.Push($value); continue }
            if ($value -is [Collections.IEnumerable]) {
                foreach ($item in $value) { if ($null -ne $item -and $fragmentType.IsInstanceOfType($item)) { $stack.Push($item) } }
            }
        }
    }
}

# Replaces $(Name) with the connect file's :setvar value BEFORE parsing, so the checked text is the executed text.
function Expand-SqlVariable {
    param([string]$Sql, [hashtable]$Variables)
    $errors = [Collections.Generic.List[string]]::new()
    $expanded = [regex]::Replace($Sql, '\$\(([A-Za-z_][A-Za-z0-9_]*)\)', [Text.RegularExpressions.MatchEvaluator] {
            param($match)
            $key = $match.Groups[1].Value
            if (-not $Variables.ContainsKey($key)) { $errors.Add("Unknown variable `$($key): it is not a :setvar of this environment."); return $match.Value }
            $value = [string]$Variables[$key]
            if ($value -notmatch '^[A-Za-z0-9_.\-]{1,128}$') { $errors.Add("Variable `$($key) has a value with characters that are not allowed."); return $match.Value }
            return $value
        })
    return @{ Sql = $expanded; Errors = @($errors) }
}

# Returns @{ Allowed; Reasons; Batches }. Batches holds the exact batch texts that passed and may be executed.
function Test-ReadOnlySql {
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Sql)
    $reasons = [Collections.Generic.List[string]]::new()
    $deny = { return @{ Allowed = $false; Reasons = @($reasons | Select-Object -Unique); Batches = @() } }

    if ([string]::IsNullOrWhiteSpace($Sql)) { $reasons.Add('The script is empty.'); return (& $deny) }
    if ($Sql.Length -gt $script:MaxSqlChars) { $reasons.Add("The script is longer than $script:MaxSqlChars characters."); return (& $deny) }
    if ($Sql -match '(?m)^[ \t]*(:[A-Za-z!]+|!!)') {
        $reasons.Add("sqlcmd directive '$($Matches[1])' is not allowed. Remove :connect, :setvar, :r, !! and similar; the runner connects through -Env.")
        return (& $deny)
    }

    $parser = Get-TSqlParser
    $parseErrors = $null
    $reader = [IO.StringReader]::new($Sql)
    try { $tree = $parser.Parse($reader, [ref]$parseErrors) } finally { $reader.Dispose() }
    if ($parseErrors.Count -gt 0) {
        foreach ($e in $parseErrors | Select-Object -First 5) { $reasons.Add("Parse error at line $($e.Line): $($e.Message)") }
        return (& $deny)
    }

    $tokens = @($tree.ScriptTokenStream | Where-Object { "$($_.TokenType)" -notmatch '^(WhiteSpace|SingleLineComment|MultilineComment)$' })
    for ($i = 0; $i -lt $tokens.Count; $i++) {
        $kind = "$($tokens[$i].TokenType)"
        if ($script:BlockedTokens -notcontains $kind) { continue }
        # MERGE JOIN / MERGE UNION are query hints, not the MERGE statement.
        if ($kind -eq 'Merge' -and $i + 1 -lt $tokens.Count -and "$($tokens[$i + 1].TokenType)" -match '^(Join|Union)$') { continue }
        $reasons.Add("Line $($tokens[$i].Line): keyword '$($tokens[$i].Text.ToUpperInvariant())' is not allowed (read-only access).")
    }

    foreach ($node in Get-SqlNode $tree) {
        $name = $node.GetType().Name
        $at = "Line $($node.StartLine)"
        if ($node -is [Microsoft.SqlServer.TransactSql.ScriptDom.TSqlStatement] -and $script:AllowedStatements -notcontains $name) {
            $reasons.Add("${at}: $name is not allowed. Only SELECT and the variable/flow statements around it are.")
        }
        if ($name -match $script:BlockedNodePattern) { $reasons.Add("${at}: $name is not allowed.") }
        switch ($name) {
            'SelectStatement' { if ($node.Into) { $reasons.Add("${at}: SELECT ... INTO creates a table.") } }
            'TableHint' { if ($script:BlockedTableHints -contains "$($node.HintKind)") { $reasons.Add("${at}: locking hint $($node.HintKind) is not allowed.") } }
            'IndexTableHint' { if ($script:BlockedTableHints -contains "$($node.HintKind)") { $reasons.Add("${at}: locking hint $($node.HintKind) is not allowed.") } }
            'PredicateSetStatement' {
                foreach ($option in ("$($node.Options)" -split ',\s*')) {
                    if ($script:AllowedSetOptions -notcontains $option) { $reasons.Add("${at}: SET $option is not allowed.") }
                }
                if ("$($node.Options)" -match 'XactAbort' -and -not $node.IsOn) { $reasons.Add("${at}: SET XACT_ABORT OFF is not allowed.") }
            }
            'SetTransactionIsolationLevelStatement' {
                if ($script:AllowedIsolationLevels -notcontains "$($node.Level)") { $reasons.Add("${at}: isolation level $($node.Level) is not allowed.") }
            }
        }
    }
    if ($reasons.Count -gt 0) { return (& $deny) }

    $batches = @(foreach ($batch in $tree.Batches) { $Sql.Substring($batch.StartOffset, $batch.FragmentLength) })
    if ($batches.Count -eq 0) { $reasons.Add('The script has no statement.'); return (& $deny) }
    return @{ Allowed = $true; Reasons = @(); Batches = $batches }
}
