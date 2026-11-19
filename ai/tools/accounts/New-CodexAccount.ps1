<# Sets up an extra Codex account. Usage: pwsh New-CodexAccount.ps1 -Name work [-Login] [-Remove] #>
param([Parameter(Mandatory)][string]$Name, [switch]$Login, [switch]$Remove)
& "$PSScriptRoot\New-AiAccount.ps1" -Tool codex -Name $Name -Login:$Login -Remove:$Remove
