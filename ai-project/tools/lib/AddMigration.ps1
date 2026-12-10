# Shared helpers of Start-AddMigration.ps1 and Finish-AddMigration.ps1 (the `add-migration` skill). Dot-source only.
. (Join-Path $PSScriptRoot 'FastBuild.ps1')

# The three folders an Entities-only migration worktree keeps on disk (skill add-migration, step 3).
$script:MigrationSparseFolders = @('BoApi/Entities', 'BoApi/Common', 'BoApi/Infrastructure')
$script:MigrationDesignRel = 'BoApi/MigrationDesign'

function Register-VsCodeIgnore {
    # VS Code does not close a repository it has already opened, so a new worktree is registered BEFORE it exists.
    param([Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][string]$Path)
    $sync = Join-Path $PSScriptRoot '../Sync-VsCodeIgnoredRepos.ps1'
    if (Test-Path -LiteralPath $sync) { & $sync -Add $Path -Root $Root | Out-Null }
}

function Get-CsFiles {
    # *.cs under $Dir without walking into Migrations, bin, obj or hidden folders (Stock holds about 500 MB of migrations).
    param([Parameter(Mandatory)][string]$Dir)
    $out = [System.Collections.Generic.List[string]]::new()
    $stack = [System.Collections.Generic.Stack[string]]::new()
    $stack.Push($Dir)
    while ($stack.Count -gt 0) {
        $d = $stack.Pop()
        foreach ($f in [IO.Directory]::EnumerateFiles($d, '*.cs')) { $out.Add($f) }
        foreach ($s in [IO.Directory]::EnumerateDirectories($d)) {
            $n = Split-Path -Leaf $s
            if (($n -in 'Migrations', 'bin', 'obj') -or $n.StartsWith('.')) { continue }
            $stack.Push($s)
        }
    }
    return $out
}

function Split-TopLevel {
    # Splits a parameter list on commas that are not inside <>, () or [].
    param([AllowEmptyString()][string]$Text)
    $parts = @(); $depth = 0; $cur = [System.Text.StringBuilder]::new()
    foreach ($ch in $Text.ToCharArray()) {
        if ($ch -in '<', '(', '[') { $depth++ }
        elseif ($ch -in '>', ')', ']') { $depth-- }
        if ($ch -eq ',' -and $depth -eq 0) { $parts += $cur.ToString(); [void]$cur.Clear() }
        else { [void]$cur.Append($ch) }
    }
    if ($cur.ToString().Trim()) { $parts += $cur.ToString() }
    return $parts
}

function Get-DbContexts {
    # Every DbContext class of the Entities project: name, namespace, usings of its file and the parameter types of the
    # constructor that takes DbContextOptions (null when there is none). Read from source, nothing is compiled.
    param([Parameter(Mandatory)][string]$Worktree)
    $entities = Join-Path $Worktree 'BoApi/Entities'
    if (-not (Test-Path -LiteralPath $entities)) { throw "No BoApi/Entities folder in $Worktree" }
    $found = @()
    foreach ($file in Get-CsFiles $entities) {
        $text = [IO.File]::ReadAllText($file)
        if ($text -notmatch 'DbContext') { continue }
        $ns = if ($text -match '(?m)^\s*namespace\s+([\w.]+)') { $Matches[1] } else { '' }
        $usings = @([regex]::Matches($text, '(?m)^\s*((?:global\s+)?using\s+[^;=(]+(?:=[^;]+)?;)') | ForEach-Object { $_.Groups[1].Value.Trim() -replace '^global\s+', '' })
        foreach ($m in [regex]::Matches($text, '\bclass\s+(\w+)\s*(?:<[^>]*>)?\s*:\s*(?:[\w.]+\.)?\w*DbContext\b')) {
            $name = $m.Groups[1].Value
            $ctorParams = $null
            foreach ($c in [regex]::Matches($text, "(?:public|internal)\s+$name\s*\(([^)]*)\)")) {
                $types = @(Split-TopLevel $c.Groups[1].Value | ForEach-Object {
                        $p = (($_ -replace '\s+', ' ') -replace '=.*$', '').Trim()
                        $p = $p -replace '^(this|params|in|ref|out)\s+', ''
                        ($p -replace '\s+\w+$', '').Trim()
                    })
                if (@($types | Where-Object { $_ -match 'DbContextOptions' }).Count -gt 0) { $ctorParams = $types; break }
            }
            $found += [pscustomobject]@{ Name = $name; Namespace = $ns; File = $file; Usings = $usings; CtorTypes = $ctorParams }
        }
    }
    return $found
}

function Get-BaselineInfo {
    # For each DbContext: folder (relative to the Entities project, the --output-dir) and namespace of its *_Baseline migration.
    param([Parameter(Mandatory)][string]$Worktree)
    $entities = (Join-Path $Worktree 'BoApi/Entities').TrimEnd('\', '/')
    $map = @{}
    $migrations = Join-Path $entities 'Migrations'
    if (-not (Test-Path -LiteralPath $migrations)) { return $map }
    foreach ($f in Get-ChildItem -LiteralPath $migrations -Recurse -File -Filter '*_Baseline.Designer.cs') {
        $text = [IO.File]::ReadAllText($f.FullName)
        if ($text -notmatch '\[DbContext\(typeof\((\w+)\)\)\]') { continue }
        $ctx = $Matches[1]
        $ns = if ($text -match '(?m)^\s*namespace\s+([\w.]+)') { $Matches[1] } else { '' }
        $dir = $f.DirectoryName.Substring($entities.Length).TrimStart('\', '/').Replace('\', '/')
        $map[$ctx] = [pscustomobject]@{ OutputDir = $dir; Namespace = $ns }
    }
    return $map
}

function Get-EntitiesProjectFacts {
    # Target framework and EF Core SqlServer version of Entities.csproj (the design-time project must match both).
    param([Parameter(Mandatory)][string]$Worktree)
    $csproj = Join-Path $Worktree 'BoApi/Entities/Entities.csproj'
    if (-not (Test-Path -LiteralPath $csproj)) { throw "Missing $csproj" }
    $xml = [IO.File]::ReadAllText($csproj)
    $tfm = $null
    if ($xml -match '<TargetFramework>\s*([^<;\s]+)') { $tfm = $Matches[1] }
    elseif ($xml -match '<TargetFrameworks>\s*([^<;\s]+)') { $tfm = $Matches[1] }
    else { throw "No <TargetFramework> in $csproj" }
    $ver = $null
    $sql = 'Microsoft\.EntityFrameworkCore\.SqlServer'
    if ($xml -match "<PackageReference\s+Include=`"$sql`"[^>]*?\bVersion=`"([^`"]+)`"") { $ver = $Matches[1] }
    elseif ($xml -match "<PackageReference\s+[^>]*\bVersion=`"([^`"]+)`"[^>]*Include=`"$sql`"") { $ver = $Matches[1] }
    elseif ($xml -match "<PackageReference\s+Include=`"$sql`"[^>]*>\s*<Version>([^<]+)</Version>") { $ver = $Matches[1] }
    if (-not $ver) { throw "Cannot read the Microsoft.EntityFrameworkCore.SqlServer version from $csproj. Add the design-time project by hand (skill add-migration, step 5)." }
    return [pscustomobject]@{ TargetFramework = $tfm; EfVersion = $ver }
}

function ConvertTo-CsLiteral {
    param([AllowEmptyString()][string]$Text)
    return '"' + ($Text.Replace('\', '\\').Replace('"', '\"')) + '"'
}

function New-MigrationDesignProject {
    # Writes BoApi/MigrationDesign (untracked, never committed): one IDesignTimeDbContextFactory per DbContext, because the
    # EF tools cannot create the contexts the way BoApi/BoApi does with AddDbContext. Returns the project folder.
    param(
        [Parameter(Mandatory)][string]$Worktree,
        [Parameter(Mandatory)][object[]]$Contexts,
        [hashtable]$Settings = @{}
    )
    $facts = Get-EntitiesProjectFacts $Worktree
    $dir = Join-Path $Worktree $script:MigrationDesignRel
    if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
    [void](New-Item -ItemType Directory -Path $dir)

    $needsConfig = $false
    $usings = [System.Collections.Generic.SortedSet[string]]::new()
    foreach ($u in 'using System;', 'using System.Collections.Generic;', 'using System.Threading;', 'using Microsoft.EntityFrameworkCore;',
        'using Microsoft.EntityFrameworkCore.Design;', 'using Microsoft.Extensions.Configuration;', 'using Microsoft.Extensions.Primitives;') { [void]$usings.Add($u) }
    $factories = [System.Text.StringBuilder]::new()
    foreach ($c in $Contexts) {
        if (-not $c.CtorTypes) { throw "DbContext $($c.Name) has no constructor that takes DbContextOptions. Write its factory by hand (skill add-migration, step 5)." }
        foreach ($u in $c.Usings) { if ($u -notmatch '^using\s+static\s') { [void]$usings.Add($u) } }
        $ctorArgs = @($c.CtorTypes | ForEach-Object {
                if ($_ -match 'DbContextOptions') { 'options' }
                elseif ($_ -match '^(Microsoft\.Extensions\.Configuration\.)?IConfiguration(Root)?$') { $needsConfig = $true; 'new DesignConfiguration(Program.Settings)' }
                else { "default($_)" }
            })
        $full = if ($c.Namespace) { "$($c.Namespace).$($c.Name)" } else { $c.Name }
        [void]$factories.AppendLine(@"

    public class $($c.Name)DesignFactory : IDesignTimeDbContextFactory<$full>
    {
        public $full CreateDbContext(string[] args)
        {
            var options = new DbContextOptionsBuilder<$full>()
                .UseSqlServer("Server=.;Database=design-time-only;Trusted_Connection=True")
                .Options;
            return new $full($($ctorArgs -join ', '));
        }
    }
"@)
    }

    $settingLines = @($Settings.GetEnumerator() | Sort-Object Name | ForEach-Object { "            [$(ConvertTo-CsLiteral $_.Key)] = $(ConvertTo-CsLiteral $_.Value)," })
    $settingsBlock = if ($settingLines.Count -gt 0) { "`n        {`n$($settingLines -join "`n")`n        }" } else { '()' }
    $configClass = ''
    if ($needsConfig) {
        $configClass = @"

    // Stands in for the app's configuration: every key is empty unless it is listed in Program.Settings.
    public sealed class DesignConfiguration : IConfiguration, IConfigurationSection
    {
        private readonly Dictionary<string, string> values;
        private readonly string path;

        public DesignConfiguration(Dictionary<string, string> values, string path = "")
        {
            this.values = values;
            this.path = path;
        }

        private string Combine(string key) => path.Length == 0 ? key : path + ":" + key;

        public string this[string key]
        {
            get { string v; return values.TryGetValue(Combine(key), out v) ? v : null; }
            set { values[Combine(key)] = value; }
        }

        public string Key => path.Contains(":") ? path.Substring(path.LastIndexOf(':') + 1) : path;
        public string Path => path;
        public string Value
        {
            get { string v; return values.TryGetValue(path, out v) ? v : null; }
            set { values[path] = value; }
        }

        public IConfigurationSection GetSection(string key) => new DesignConfiguration(values, Combine(key));
        public IEnumerable<IConfigurationSection> GetChildren() => new IConfigurationSection[0];
        public IChangeToken GetReloadToken() => new CancellationChangeToken(CancellationToken.None);
    }
"@
    }

    $source = @"
// Local design-time project for `dotnet ef migrations add` (skill add-migration). Untracked: never commit it.
$(($usings | ForEach-Object { $_ }) -join "`n")

namespace MigrationDesign
{
    public static class Program
    {
        public static readonly Dictionary<string, string> Settings = new Dictionary<string, string>$settingsBlock;

        public static void Main() { }
    }
$configClass
$($factories.ToString().TrimEnd())
}
"@
    [IO.File]::WriteAllText((Join-Path $dir 'Design.cs'), $source, $script:Utf8NoBom)

    $csprojText = @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>$($facts.TargetFramework)</TargetFramework>
    <LangVersion>latest</LangVersion>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.EntityFrameworkCore.Design" Version="$($facts.EfVersion)">
      <PrivateAssets>all</PrivateAssets>
    </PackageReference>
    <ProjectReference Include="..\Entities\Entities.csproj" />
  </ItemGroup>
</Project>
"@
    [IO.File]::WriteAllText((Join-Path $dir 'MigrationDesign.csproj'), $csprojText, $script:Utf8NoBom)
    return $dir
}

function Get-MigrationWorktreeDirty {
    # Dirty lines of a migration worktree, without the untracked design-time project (it is expected there).
    param([Parameter(Mandatory)][string]$Path)
    return @((Invoke-Git -Root $Path -GitArgs @('status', '--short', '--untracked-files=all')).Lines |
            Where-Object { $_ -and $_ -notmatch '^\?\?\s+"?BoApi/MigrationDesign/' })
}
