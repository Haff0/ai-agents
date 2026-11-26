# Connection and execution side of the read-only database standard (ai/rules/database-access.md). Dot-source to use.
# Order: head filter (SqlReadOnlyGuard) -> session guard + transaction -> run -> tail check -> always ROLLBACK -> output.

. (Join-Path $PSScriptRoot 'SqlReadOnlyGuard.ps1')

class DbBlockedException : Exception { DbBlockedException([string]$message) : base($message) {} }

# Reads the sqlcmd-style connect file: ":connect server -U user -P password -C", ":setvar Name value", "USE [db]".
# Everything else in the file is ignored; nothing in it is ever executed.
function Read-DbConnectFile {
    param([Parameter(Mandatory)][string]$Path)
    $connect = @{ Server = $null; User = $null; Password = $null; TrustServerCertificate = $false; Variables = @{}; UseDatabase = $null }
    foreach ($line in Get-Content -LiteralPath $Path) {
        $text = $line.Trim()
        if ($text -match '^(?i):connect\s+(.+)$') {
            if ($connect.Server) { throw 'The connect file has more than one :connect line.' }
            $parts = @([regex]::Matches($Matches[1], '"[^"]*"|\S+') | ForEach-Object { $_.Value -replace '^"(.*)"$', '$1' })
            $connect.Server = $parts[0]
            for ($i = 1; $i -lt $parts.Count; $i++) {
                switch -CaseSensitive ($parts[$i]) {
                    '-U' { $connect.User = $parts[++$i] }
                    '-P' { $connect.Password = $parts[++$i] }
                    '-C' { $connect.TrustServerCertificate = $true }
                    # The token is not echoed: it can be a piece of a password.
                    default { throw "The :connect line has an unsupported option at position $i (supported: -U, -P, -C)." }
                }
            }
        }
        elseif ($text -match '^(?i):setvar\s+([A-Za-z_]\w*)\s+"?([^"]*?)"?$') { $connect.Variables[$Matches[1]] = $Matches[2] }
        elseif ($text -match '^(?i)USE\s+\[?([^\]\s;]+)\]?\s*;?$') { $connect.UseDatabase = $Matches[1] }
    }
    if (-not $connect.Server) { throw 'The connect file has no :connect line.' }
    return $connect
}

# Environment names come from file NAMES only; no connect file is opened here. "<env>.ro" is the read-only login of <env>.
function Get-DbEnvironment {
    param([Parameter(Mandatory)][string]$ConnectDir)
    Get-ChildItem -LiteralPath $ConnectDir -File | Where-Object { $_.Extension -in '', '.ro' } |
        Group-Object BaseName | Sort-Object Name |
        ForEach-Object { [pscustomobject]@{ Name = $_.Name; HasReadOnlyLogin = @($_.Group.Extension) -contains '.ro' } }
}

# Removes everything that came from the connect file (server, login, password, database names) from a message.
function Hide-ConnectValue {
    param([string]$Text, $Connect)
    if (-not $Connect -or -not $Text) { return $Text }
    $values = @($Connect.Server, $Connect.User, $Connect.Password, $Connect.UseDatabase) + @($Connect.Variables.Values)
    foreach ($value in $values | Where-Object { $_ -and $_.Length -ge 3 } | Sort-Object Length -Descending) {
        $Text = [regex]::Replace($Text, [regex]::Escape($value), '<hidden>', 'IgnoreCase')
    }
    return $Text
}

# Initial database: -Database (a :setvar name) wins, then the USE line, then DbName, then DbStockName.
function Resolve-DbName {
    param($Connect, [string]$Variable)
    if ($Variable) {
        if (-not $Connect.Variables.ContainsKey($Variable)) {
            throw "Unknown -Database '$Variable'. Available: $(($Connect.Variables.Keys | Sort-Object) -join ', ')."
        }
        return $Connect.Variables[$Variable]
    }
    $candidates = @($Connect.UseDatabase, '$(DbName)', '$(DbStockName)') | Where-Object { $_ }
    foreach ($candidate in $candidates) {
        $result = Expand-SqlVariable -Sql $candidate -Variables $Connect.Variables
        if ($result.Errors.Count -eq 0) { return $result.Sql }
    }
    throw 'The connect file names no default database; pass -Database <setvar name>.'
}

# Full path of the script, only when it is a .sql file inside the scripts folder.
function Resolve-DbScriptPath {
    param([Parameter(Mandatory)][string]$File, [Parameter(Mandatory)][string]$ScriptsDir)
    if (-not (Test-Path -LiteralPath $File -PathType Leaf)) { throw [DbBlockedException]::new("Script not found: $File") }
    $item = Get-Item -LiteralPath $File
    $root = [IO.Path]::GetFullPath($ScriptsDir).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    if (-not $item.FullName.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) {
        throw [DbBlockedException]::new("Scripts must be saved under $root")
    }
    if ($item.Extension -ne '.sql') { throw [DbBlockedException]::new('Only .sql files can be run.') }
    for ($node = $item; $node -and $node.FullName.Length -ge $root.Length; $node = if ($node -is [IO.FileInfo]) { $node.Directory } else { $node.Parent }) {
        if ($node.LinkType) { throw [DbBlockedException]::new('Links inside the scripts folder are not allowed.') }
    }
    return $item.FullName
}

function Invoke-GuardQuery {
    param($Connection, $Transaction, [string]$Sql)
    $command = $Connection.CreateCommand()
    $command.Transaction = $Transaction
    $command.CommandText = $Sql
    $command.CommandTimeout = 30
    $reader = $command.ExecuteReader()
    try {
        if (-not $reader.Read()) { return $null }
        $row = @{}
        for ($i = 0; $i -lt $reader.FieldCount; $i++) { $row[$reader.GetName($i)] = $reader.GetValue($i) }
        return $row
    }
    finally { $reader.Dispose(); $command.Dispose() }
}

# Tail check: the guard transaction must still be ours and must not have written to a user database.
function Assert-NoWrite {
    param($Connection, $Transaction, [long]$TransactionId)
    $state = Invoke-GuardQuery $Connection $Transaction 'SELECT @@TRANCOUNT AS tc, XACT_STATE() AS xs, CURRENT_TRANSACTION_ID() AS tid'
    if ($state.tc -ne 1 -or $state.xs -ne 1 -or [long]$state.tid -ne $TransactionId) {
        throw [DbBlockedException]::new('Tail filter: the guard transaction was changed by the script.')
    }
    try {
        $log = Invoke-GuardQuery $Connection $Transaction @'
SELECT ISNULL(SUM(dt.database_transaction_log_record_count), 0) AS records
FROM sys.dm_tran_session_transactions AS st
JOIN sys.dm_tran_database_transactions AS dt ON dt.transaction_id = st.transaction_id
WHERE st.session_id = @@SPID AND dt.database_id NOT IN (2, 32767)
'@
    }
    catch {
        # Reading the DMV needs VIEW SERVER STATE, which a restricted login may not have. A doomed transaction fails below.
        if ("$($_.Exception.Message)" -notmatch 'permission') { throw }
        return 'unavailable'
    }
    if ([long]$log.records -gt 0) { throw [DbBlockedException]::new('Tail filter: the script wrote to the database. Everything was rolled back.') }
    return 'verified'
}

function Read-DbResult {
    param($Reader, [int]$MaxRows)
    do {
        if ($Reader.FieldCount -eq 0) { continue }
        $names = @()
        for ($i = 0; $i -lt $Reader.FieldCount; $i++) {
            $base = if ($Reader.GetName($i)) { $Reader.GetName($i) } else { "column$($i + 1)" }
            $name = $base; $n = 2
            while ($names -contains $name) { $name = "${base}_$n"; $n++ }
            $names += $name
        }
        $rows = [Collections.Generic.List[object]]::new()
        $truncated = $false
        while ($Reader.Read()) {
            if ($rows.Count -ge $MaxRows) { $truncated = $true; continue }
            $row = [ordered]@{}
            for ($i = 0; $i -lt $names.Count; $i++) {
                $value = if ($Reader.IsDBNull($i)) { $null } else { $Reader.GetValue($i) }
                if ($value -is [byte[]]) { $value = '0x' + [BitConverter]::ToString($value).Replace('-', '') }
                $row[$names[$i]] = $value
            }
            $rows.Add([pscustomobject]$row)
        }
        [pscustomobject]@{ Columns = $names; Rows = $rows.ToArray(); Truncated = $truncated }
    } while ($Reader.NextResult())
}

# Runs batches that already passed Test-ReadOnlySql. Results are returned only when every tail check passed.
function Invoke-ReadOnlyBatch {
    param($Connect, [string]$Database, [string[]]$Batches, [int]$MaxRows = 1000, [int]$TimeoutSec = 60, [switch]$RequireReadOnlyLogin)
    $builder = [Data.SqlClient.SqlConnectionStringBuilder]::new()
    $builder['Data Source'] = $Connect.Server
    $builder['Initial Catalog'] = $Database
    $builder['Application Name'] = 'ai-db-readonly'
    $builder['ApplicationIntent'] = 'ReadOnly'
    $builder['Connect Timeout'] = 20
    $builder['Pooling'] = $false
    if ($Connect.User) { $builder['User ID'] = $Connect.User; $builder['Password'] = $Connect.Password }
    else { $builder['Integrated Security'] = $true }
    if ($Connect.TrustServerCertificate) { $builder['Encrypt'] = $true; $builder['TrustServerCertificate'] = $true }

    $connection = [Data.SqlClient.SqlConnection]::new($builder.ConnectionString)
    $transaction = $null
    try {
        $connection.Open()
        $rights = Invoke-GuardQuery $connection $null @'
SELECT CASE WHEN IS_SRVROLEMEMBER('sysadmin') = 1 OR IS_ROLEMEMBER('db_owner') = 1 OR IS_ROLEMEMBER('db_datawriter') = 1
         OR HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'INSERT') = 1 OR HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'UPDATE') = 1
         OR HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'DELETE') = 1 OR HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'ALTER') = 1
       THEN 1 ELSE 0 END AS can_write
'@
        $canWrite = $rights.can_write -eq 1
        if ($canWrite -and $RequireReadOnlyLogin) {
            throw [DbBlockedException]::new('Head filter: this login can write, and the workspace requires a read-only login.')
        }
        $null = Invoke-GuardQuery $connection $null 'SET XACT_ABORT ON; SET IMPLICIT_TRANSACTIONS OFF; SET LOCK_TIMEOUT 5000; SET DEADLOCK_PRIORITY LOW;'

        $transaction = $connection.BeginTransaction([Data.IsolationLevel]::ReadCommitted)
        $transactionId = [long](Invoke-GuardQuery $connection $transaction 'SELECT CURRENT_TRANSACTION_ID() AS tid').tid
        $results = [Collections.Generic.List[object]]::new()
        $tail = 'verified'
        foreach ($batch in $Batches) {
            $command = $connection.CreateCommand()
            $command.Transaction = $transaction
            $command.CommandText = $batch
            $command.CommandTimeout = $TimeoutSec
            $reader = $command.ExecuteReader()
            try { foreach ($result in Read-DbResult $reader $MaxRows) { $results.Add($result) } }
            finally { $reader.Dispose(); $command.Dispose() }
            if ((Assert-NoWrite $connection $transaction $transactionId) -ne 'verified') { $tail = 'unavailable' }
        }
        return @{ Results = $results.ToArray(); CanWrite = $canWrite; TailCheck = $tail }
    }
    finally {
        # Tail filter: nothing is ever committed.
        if ($transaction -and $transaction.Connection) { $transaction.Rollback() }
        $connection.Dispose()
    }
}
