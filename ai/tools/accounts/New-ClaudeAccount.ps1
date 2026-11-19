<# Sets up an extra Claude account. Usage: pwsh New-ClaudeAccount.ps1 -Name work [-Login] [-Remove] #>
param([Parameter(Mandatory)][string]$Name, [switch]$Login, [switch]$Remove)
& "$PSScriptRoot\New-AiAccount.ps1" -Tool claude -Name $Name -Login:$Login -Remove:$Remove
