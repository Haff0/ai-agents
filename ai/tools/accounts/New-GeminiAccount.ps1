<# Sets up an extra Gemini account. Usage: pwsh New-GeminiAccount.ps1 -Name work [-Login] [-Remove] #>
param([Parameter(Mandatory)][string]$Name, [switch]$Login, [switch]$Remove)
& "$PSScriptRoot\New-AiAccount.ps1" -Tool gemini -Name $Name -Login:$Login -Remove:$Remove
