# Tests of the read-only database standard. No remote database is used.
#   pwsh ai/tools/tests/Test-DbReadOnly.ps1              # filters and hook
#   pwsh ai/tools/tests/Test-DbReadOnly.ps1 -LocalDb     # also run SELECTs end to end on (localdb)\MSSQLLocalDB
[CmdletBinding()]
param([switch]$LocalDb)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\db\ReadOnlyRunner.ps1')
. (Join-Path $PSScriptRoot '..\..\hooks\db-guard-hook.ps1')

$script:Passed = 0; $script:Failed = 0
function Assert-That([bool]$Condition, [string]$Name) {
    if ($Condition) { $script:Passed++ } else { $script:Failed++; "FAIL: $Name" }
}

# --- head filter: allowed ---
$allowed = @(
    'SELECT 1',
    'SELECT TOP 10 * FROM dbo.Orders WITH (NOLOCK) WHERE Id = 1 ORDER BY Id DESC',
    ';WITH c AS (SELECT 1 AS a) SELECT a FROM c OPTION (MAXRECURSION 10)',
    "DECLARE @id int = 5; SET @id = 6; SELECT @id AS id",
    "SET NOCOUNT ON; SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED; SELECT name FROM sys.tables",
    "USE [Some-Db]; SELECT 1`r`nGO`r`nSELECT 2",
    "IF EXISTS (SELECT 1) BEGIN PRINT 'yes'; SELECT 2 END ELSE SELECT 3",
    "-- delete update drop`r`n/* EXEC x */ SELECT 'DROP TABLE x' AS [delete], 'a;b' AS [insert]",
    'SELECT a.x FROM a INNER MERGE JOIN b ON a.x = b.x',
    "SET STATISTICS IO ON; SELECT * FROM OPENJSON('[1]')",
    'SELECT * FROM [server].[db].dbo.t UNION ALL SELECT * FROM t2 FOR JSON PATH'
)
foreach ($sql in $allowed) {
    $r = Test-ReadOnlySql -Sql $sql
    Assert-That $r.Allowed "should allow: $sql -> $($r.Reasons -join ' | ')"
}

# --- head filter: blocked ---
$blocked = @(
    'DELETE FROM t', 'UPDATE t SET a = 1', 'INSERT INTO t VALUES (1)', 'TRUNCATE TABLE t', 'DROP TABLE t', 'DROP DATABASE d',
    'ALTER TABLE t ADD b int', 'CREATE TABLE #t (a int)', 'CREATE VIEW v AS SELECT 1 AS a', 'SELECT * INTO t2 FROM t',
    'SELECT * INTO #t FROM t', 'MERGE t USING s ON t.a = s.a WHEN MATCHED THEN DELETE;', 'EXEC sp_who', 'sp_who',
    "EXEC('DELETE FROM t')", "EXECUTE sp_executesql N'SELECT 1'", 'SELECT 1; DELETE FROM t', "SELECT 1`r`nGO`r`nDROP TABLE t",
    'SELECT 1 DELETE t', 'WITH c AS (SELECT * FROM t) DELETE FROM c', 'COMMIT', 'SELECT 1; COMMIT; BEGIN TRAN', 'ROLLBACK',
    'BEGIN TRAN', 'BEGIN TRY SELECT 1 END TRY BEGIN CATCH END CATCH', "WAITFOR DELAY '00:00:10'", 'WHILE 1 = 1 SELECT 1',
    'GRANT SELECT ON t TO u', 'BACKUP DATABASE d TO DISK = ''x''', 'DBCC CHECKDB', 'KILL 55', 'SHUTDOWN', 'RECONFIGURE',
    'SELECT NEXT VALUE FOR dbo.seq', "SELECT * FROM OPENQUERY(srv, 'DELETE FROM t')",
    "SELECT * FROM OPENROWSET('SQLNCLI', 'x', 'SELECT 1')", "SELECT * FROM OPENDATASOURCE('SQLNCLI', 'x').d.dbo.t",
    "SELECT * FROM OPENROWSET(BULK 'c:\x', SINGLE_CLOB) AS a", 'SELECT * FROM t WITH (UPDLOCK)', 'SELECT * FROM t WITH (TABLOCKX, HOLDLOCK)',
    'SET IMPLICIT_TRANSACTIONS ON; SELECT 1', 'SET XACT_ABORT OFF; SELECT 1', 'SET QUOTED_IDENTIFIER OFF; SELECT 1',
    'SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; SELECT 1', 'SET IDENTITY_INSERT t ON', 'DECLARE c CURSOR FOR SELECT 1',
    'DECLARE @c CURSOR; SET @c = CURSOR FOR SELECT 1', 'DECLARE @t TABLE (a int); SELECT * FROM @t', "EXECUTE AS USER = 'dbo'",
    ':connect server -U a -P b', "!! del x`r`nSELECT 1", "  :r other.sql", ':setvar a b', 'SELECT * FROM', '', '-- only a comment'
)
foreach ($sql in $blocked) {
    $r = Test-ReadOnlySql -Sql $sql
    Assert-That (-not $r.Allowed) "should block: $sql"
}

# --- variables and connect file ---
$temp = Join-Path ([IO.Path]::GetTempPath()) ("dbro-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path "$temp\scripts" | Out-Null
try {
    Set-Content "$temp\env" "PRINT 'x'`r`n:connect (localdb)\MSSQLLocalDB`r`n:setvar DbName master`r`n:setvar DbStockName `"msdb`"`r`nUSE [`$(DbStockName)];"
    $c = Read-DbConnectFile "$temp\env"
    Assert-That ($c.Server -eq '(localdb)\MSSQLLocalDB' -and -not $c.User) 'connect file: server without user'
    Assert-That ((Resolve-DbName $c $null) -eq 'msdb') 'default database comes from USE'
    Assert-That ((Resolve-DbName $c 'DbName') -eq 'master') '-Database picks a setvar'
    Set-Content "$temp\env2" ':connect srv -U someone -P "fake value" -C'
    $c2 = Read-DbConnectFile "$temp\env2"
    Assert-That ($c2.User -eq 'someone' -and $c2.Password -eq 'fake value' -and $c2.TrustServerCertificate) 'connect file: user, password, -C'
    $x = Expand-SqlVariable 'SELECT * FROM [$(DbName)].sys.tables' $c.Variables
    Assert-That ($x.Sql -eq 'SELECT * FROM [master].sys.tables' -and $x.Errors.Count -eq 0) 'variable expands'
    Assert-That ((Expand-SqlVariable '$(Nope)' $c.Variables).Errors.Count -eq 1) 'unknown variable is rejected'
    Assert-That ((Expand-SqlVariable '$(a)' @{ a = 'x]; DROP TABLE t --' }).Errors.Count -eq 1) 'unsafe variable value is rejected'

    $hidden = Hide-ConnectValue "Cannot open database `"master`". Login failed for user 'someone' on srv-host." @{
        Server = 'srv-host'; User = 'someone'; Password = 'fake value'; UseDatabase = $null; Variables = @{ DbName = 'master' }
    }
    Assert-That ($hidden -notmatch 'master|someone|srv-host' -and $hidden -match '<hidden>') 'connect values are removed from messages'
    New-Item -ItemType Directory -Path "$temp\envs" | Out-Null
    foreach ($n in 'alpha', 'alpha.ro', 'beta', 'query.sql') { New-Item -ItemType File -Path "$temp\envs\$n" | Out-Null }
    $envs = @(Get-DbEnvironment "$temp\envs")
    Assert-That (($envs.Name -join ',') -eq 'alpha,beta' -and $envs[0].HasReadOnlyLogin -and -not $envs[1].HasReadOnlyLogin) 'environment list comes from file names'

    Set-Content "$temp\scripts\ok.sql" 'SELECT 1'
    Set-Content "$temp\outside.sql" 'SELECT 1'
    Assert-That ((Resolve-DbScriptPath "$temp\scripts\ok.sql" "$temp\scripts") -like '*ok.sql') 'script inside folder'
    foreach ($bad in "$temp\outside.sql", "$temp\scripts\..\outside.sql", "$temp\scripts\missing.sql") {
        $threw = $false; try { Resolve-DbScriptPath $bad "$temp\scripts" | Out-Null } catch { $threw = $true }
        Assert-That $threw "script path rejected: $bad"
    }

    if ($LocalDb) {
        $run = Invoke-ReadOnlyBatch -Connect $c -Database 'master' -Batches @('SELECT DB_NAME() AS db, 1 AS a, 2 AS a', 'SELECT name FROM sys.databases') -MaxRows 2
        Assert-That ($run.Results.Count -eq 2 -and $run.Results[0].Rows[0].db -eq 'master' -and $run.Results[0].Rows[0].a_2 -eq 2) 'LocalDB: results'
        Assert-That ($run.Results[1].Rows.Count -eq 2 -and $run.Results[1].Truncated) 'LocalDB: row cap'
        Assert-That ($run.TailCheck -eq 'verified') 'LocalDB: tail check verified'
        $refused = $false
        try { Invoke-ReadOnlyBatch -Connect $c -Database 'master' -Batches @('SELECT 1') -RequireReadOnlyLogin | Out-Null }
        catch { $refused = $_.Exception -is [DbBlockedException] }
        Assert-That $refused 'LocalDB: a writing login is refused when a read-only login is required'
    }
}
finally { Remove-Item -LiteralPath $temp -Recurse -Force }

# --- hook ---
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..'))
$config = Get-DbGuardConfig -Root $root
$connect = $config.Connect
$sqlTop = ($connect -split '/')[0]
$leaf = ($connect -split '/')[-1]
$parent = $connect.Substring(0, $connect.Length - $leaf.Length - 1)

function Get-Verdict([string]$Tool, [hashtable]$ToolInput, [string]$Cwd = $root) {
    $r = Invoke-DbGuard -RawJson (@{ tool_name = $Tool; tool_input = $ToolInput; cwd = $Cwd } | ConvertTo-Json -Depth 5) -Root $root
    if ($r.ExitCode -eq 2) { return 'block' }
    if ($r.StdOut -match '"ask"') { return 'ask' }
    if ($r.ExitCode -ne 0) { return 'error' }
    return 'allow'
}
function Assert-Hook([string]$Expected, [string]$Tool, [hashtable]$ToolInput, [string]$Cwd = $root) {
    $got = Get-Verdict $Tool $ToolInput $Cwd
    Assert-That ($got -eq $Expected) "hook $Tool expected $Expected got ${got}: $($ToolInput.Values -join ' ') (cwd $Cwd)"
}

foreach ($cmd in @(
        'sqlcmd -S x -Q "DELETE t"', '& "C:\Tools\SQLCMD.EXE" -i a.sql', 'cmd /c sqlcmd -?', 'Invoke-Sqlcmd -Query "select 1"', 'bcp t in file',
        'sqlpackage /Action:Publish', '[System.Data.SqlClient.SqlConnection]::new($s)', 'python -c "import pyodbc"',
        'dotnet ef database update', 'dotnet-ef database drop -f', 'dotnet ef --project X database update', '.\ef-fast.ps1 database update', 'Update-Database',
        "cat $connect/anything", "Get-Content $($connect -replace '/', '\')\x", "cd $parent; ls", '. ai/tools/db/ReadOnlyRunner.ps1')) {
    if ($cmd -eq "cd $parent; ls") { continue }
    Assert-Hook 'block' 'PowerShell' @{ command = $cmd }
}
Assert-Hook 'block' 'Bash' @{ command = "cat $leaf/anything" } "$root/$parent"
Assert-Hook 'block' 'Bash' @{ command = 'ls' } "$root/$connect"
Assert-Hook 'block' 'mcp__terminal__run_in_terminal' @{ command = 'sqlcmd -?' }
Assert-Hook 'block' 'Bash' @{ command = "cd $parent && cat $leaf/anything" }
Assert-Hook 'allow' 'Bash' @{ command = "git -C $parent log --oneline" }
Assert-Hook 'block' 'Grep' @{ pattern = 'x'; glob = "$parent/**" }
Assert-Hook 'block' 'Read' @{ file_path = "$root/$connect/some-query.sql" }
foreach ($cmd in @(
        "grep -rn secret $sqlTop", "grep -r secret $parent/", 'grep -rn secret .', "Get-ChildItem $sqlTop -Recurse | Select-String secret",
        'rg --no-ignore secret', "findstr /s secret $sqlTop\*", "cat $sqlTop/*/$leaf/x", "Get-Content $parent/*/x")) {
    Assert-Hook 'block' 'PowerShell' @{ command = $cmd }
}
Assert-Hook 'block' 'Bash' @{ command = 'grep -r secret' } "$root/$parent"
foreach ($cmd in @('grep -rn secret src', 'grep -rn secret ai/rules', 'rg secret', 'Get-ChildItem -Recurse -Filter *.cs',
        'Get-ChildItem ai -Recurse | Select-String secret', "cat $sqlTop/ai/*.sql", 'grep -n secret AGENTS.md')) {
    Assert-Hook 'allow' 'PowerShell' @{ command = $cmd }
}
foreach ($cmd in @('pwsh ai/tools/db/Invoke-DbQuery.ps1 -Env test -File x.sql 2>&1', 'git status --short', 'dotnet ef migrations add X',
        'dotnet build', 'Get-ChildItem src', 'git add ai/tools/db/ReadOnlyRunner.ps1')) {
    Assert-Hook 'allow' 'PowerShell' @{ command = $cmd }
}
Assert-Hook 'ask' 'PowerShell' @{ command = 'Set-Content ai/hooks/db-guard-hook.ps1 ""' }
Assert-Hook 'ask' 'Bash' @{ command = 'echo x > ai/tools/db/SqlReadOnlyGuard.ps1' }
Assert-Hook 'ask' 'PowerShell' @{ command = 'Get-ChildItem ai/tools/db | Remove-Item' }
# Writing a query in one statement and calling the runner in the next does not change the guard.
$generated = "$($config.Scripts)/generated.sql"
Assert-Hook 'allow' 'PowerShell' @{ command = "`$q | Set-Content '$generated'`npwsh ai/tools/db/Invoke-DbQuery.ps1 -Env test -File $generated" }
Assert-Hook 'allow' 'PowerShell' @{ command = "Set-Content '$generated' 'SELECT 1'; pwsh ai/tools/db/Invoke-DbQuery.ps1 -Env test -File $generated" }

Assert-Hook 'block' 'Read' @{ file_path = "$root/$connect/someenv" }
Assert-Hook 'block' 'Write' @{ file_path = "$root/$connect/someenv"; content = 'x' }
Assert-Hook 'block' 'Grep' @{ pattern = 'x'; path = "$root/$connect" }
Assert-Hook 'block' 'Grep' @{ pattern = 'x'; path = "$root/$sqlTop" }
Assert-Hook 'block' 'Grep' @{ pattern = 'x' } "$root/$parent"
Assert-Hook 'allow' 'Grep' @{ pattern = 'x' }
Assert-Hook 'allow' 'Read' @{ file_path = "$root/AGENTS.md" }
Assert-Hook 'allow' 'Write' @{ file_path = "$root/$sqlTop/ai/q.sql"; content = 'SELECT 1' }
Assert-Hook 'ask' 'Edit' @{ file_path = "$root/ai/tools/db/SqlReadOnlyGuard.ps1" }
Assert-Hook 'ask' 'Write' @{ file_path = '.claude/settings.json' }
Assert-That ((Invoke-DbGuard -RawJson 'not json' -Root $root).ExitCode -eq 2) 'hook fails closed on bad input'

# --- running script files ---
$probeName = "_hooktest-$([guid]::NewGuid().ToString('N'))"
$probe = "$($config.Scripts)/$probeName"
$probeDir = Join-Path $root $probe
$outside = (Join-Path ([IO.Path]::GetTempPath()) $probeName) -replace '\\', '/'
New-Item -ItemType Directory -Force -Path $probeDir, $outside | Out-Null
try {
    Set-Content -LiteralPath "$probeDir/a.ps1" -Value '"hi"'
    Set-Content -LiteralPath "$probeDir/q.sql" -Value 'SELECT 1'
    Set-Content -LiteralPath "$outside/clean.ps1" -Value '"hi"'
    Set-Content -LiteralPath "$outside/direct.ps1" -Value '$c = [System.Data.SqlClient.SqlConnection]::new()'
    Set-Content -LiteralPath "$outside/client.sh" -Value 'sqlcmd -S x -Q "select 1"'
    Set-Content -LiteralPath "$outside/lib.ps1" -Value '. ./ai/tools/db/ReadOnlyRunner.ps1'
    Set-Content -LiteralPath "$outside/folder.py" -Value "open(r'$($connect -replace '/', '\')\x').read()"

    foreach ($cmd in @(
            "pwsh $probe/a.ps1", "& .\$($probe -replace '/', '\')\a.ps1", "cd $probe; ./a.ps1", "cd $probe && bash a.ps1",
            "Start-Process $probe/q.sql", "Get-Content $probe/a.ps1 -Raw | iex", "cat $probe/a.ps1 | pwsh -", "pwsh $probe/not-yet.py",
            "pwsh -File `"$outside/direct.ps1`"", "`$x = & '$outside/direct.ps1'", "bash $outside/client.sh", "bash < $outside/client.sh",
            "pwsh $outside/lib.ps1", "python $outside/folder.py", "git status; pwsh $outside/direct.ps1")) {
        Assert-Hook 'block' 'PowerShell' @{ command = $cmd }
    }
    Assert-Hook 'block' 'Bash' @{ command = './a.ps1' } $probeDir
    Assert-Hook 'block' 'mcp__terminal__run_in_terminal' @{ command = "pwsh $outside/direct.ps1" }
    foreach ($cmd in @(
            "pwsh ai/tools/db/Invoke-DbQuery.ps1 -Env test -File $probe/q.sql",
            "pwsh ai/tools/db/Invoke-DbQuery.ps1 -Env test ``\n -File $probe/q.sql".Replace('\n', "`n"),
            "cat $probe/a.ps1", "Get-Content $probe/q.sql", "git add $outside/direct.ps1", "rg hi $outside/direct.ps1",
            "pwsh $outside/clean.ps1", 'pwsh ai/tools/db/Update-DbConnectionList.ps1', 'pwsh ai/tools/tests/Test-DbReadOnly.ps1 -LocalDb')) {
        Assert-Hook 'allow' 'PowerShell' @{ command = $cmd }
    }
}
finally { Remove-Item -LiteralPath $probeDir, $outside -Recurse -Force }

"db read-only tests: $script:Passed passed, $script:Failed failed"
if ($script:Failed -gt 0) { exit 1 }
