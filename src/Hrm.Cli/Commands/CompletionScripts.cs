using System.CommandLine;
using System.CommandLine.Completions;
using System.Text;

namespace Hrm.Cli.Commands;

/// <summary>Thông tin một lệnh con cần cho shell completion.</summary>
internal sealed record CompletionCommandInfo(
    string Name,
    string Description,
    IReadOnlyList<string> Options,
    IReadOnlyDictionary<string, IReadOnlyList<string>> OptionChoices,
    IReadOnlyList<string> ArgumentChoices
);

/// <summary>
/// Sinh script completion (bash, zsh, PowerShell) trực tiếp từ cây lệnh của System.CommandLine,
/// nên luôn đúng với các lệnh/tuỳ chọn/giá trị hiện có mà không phải bảo trì tay.
/// </summary>
internal static class CompletionScripts
{
    public static readonly string[] Shells = { "bash", "zsh", "powershell" };

    public static IReadOnlyList<CompletionCommandInfo> Describe(Command root)
    {
        // Tuỳ chọn đệ quy của root (--url, --api-key, --json, --help) dùng được trong mọi lệnh con.
        var inherited = root.Options.Where(o => o.Recursive).ToList();
        var global = inherited.Where(o => !o.Hidden).SelectMany(Names).Distinct().ToList();

        return root
            .Subcommands.Where(c => !c.Hidden)
            .Select(c =>
            {
                var options = c
                    .Options.Where(o => !o.Hidden)
                    .SelectMany(Names)
                    .Concat(global)
                    .Distinct()
                    .ToList();
                var choices = c
                    .Options.Concat(inherited)
                    .Where(o => !o.Hidden && o.ValueType != typeof(bool)) // cờ bool không có giá trị để gợi ý
                    .Select(o =>
                        (
                            Option: o,
                            Values: o.GetCompletions(CompletionContext.Empty)
                                .Select(i => i.Label)
                                .ToList()
                        )
                    )
                    .Where(x => x.Values.Count > 0)
                    .SelectMany(x => Names(x.Option).Select(n => (Name: n, x.Values)))
                    .ToDictionary(x => x.Name, x => (IReadOnlyList<string>)x.Values);
                var arguments = c
                    .Arguments.SelectMany(a =>
                        a.GetCompletions(CompletionContext.Empty).Select(i => i.Label)
                    )
                    .Distinct()
                    .ToList();
                return new CompletionCommandInfo(
                    c.Name,
                    c.Description ?? string.Empty,
                    options,
                    choices,
                    arguments
                );
            })
            .ToList();
    }

    /// <summary>Tên và alias dạng gõ trong shell; bỏ cú pháp <c>/x</c> kiểu Windows của System.CommandLine.</summary>
    private static IEnumerable<string> Names(Option option) =>
        new[] { option.Name }.Concat(option.Aliases).Where(n => n.StartsWith('-'));

    public static string? Generate(string shell, Command root) =>
        shell switch
        {
            "bash" => Bash(Describe(root), RootOptions),
            "zsh" => Zsh(Describe(root), RootOptions),
            "powershell" => PowerShell(Describe(root), RootOptions),
            _ => null,
        };

    private static readonly IReadOnlyList<string> RootOptions = new[] { "--help", "--version" };

    private static string Bash(
        IReadOnlyList<CompletionCommandInfo> commands,
        IReadOnlyList<string> rootOptions
    )
    {
        var sb = new StringBuilder();
        sb.Append(
            "# bash completion for aitask. Load it with:  source <(aitask completion bash)\n"
        );
        sb.Append("_aitask_complete() {\n");
        sb.Append("  local cur prev cmd\n");
        sb.Append("  cur=\"${COMP_WORDS[COMP_CWORD]}\"\n");
        sb.Append("  prev=\"${COMP_WORDS[COMP_CWORD-1]}\"\n");
        sb.Append("  if [ \"$COMP_CWORD\" -eq 1 ]; then\n");
        sb.Append(
            $"    COMPREPLY=( $(compgen -W \"{string.Join(' ', commands.Select(c => c.Name).Concat(rootOptions))}\" -- \"$cur\") )\n"
        );
        sb.Append("    return 0\n");
        sb.Append("  fi\n");
        sb.Append("  cmd=\"${COMP_WORDS[1]}\"\n");
        sb.Append("  case \"$cmd:$prev\" in\n");
        foreach (var c in commands)
            foreach (var (option, values) in c.OptionChoices)
                sb.Append(
                    $"    {c.Name}:{option}) COMPREPLY=( $(compgen -W \"{string.Join(' ', values)}\" -- \"$cur\") ); return 0 ;;\n"
                );
        sb.Append("  esac\n");
        sb.Append("  case \"$cmd\" in\n");
        foreach (var c in commands)
        {
            sb.Append($"    {c.Name})\n");
            if (c.ArgumentChoices.Count > 0)
                sb.Append(
                    $"      if [[ \"$cur\" != -* ]]; then COMPREPLY=( $(compgen -W \"{string.Join(' ', c.ArgumentChoices)}\" -- \"$cur\") ); return 0; fi\n"
                );
            sb.Append(
                $"      COMPREPLY=( $(compgen -W \"{string.Join(' ', c.Options)}\" -- \"$cur\") ) ;;\n"
            );
        }
        sb.Append("  esac\n");
        sb.Append("}\n");
        sb.Append("complete -F _aitask_complete aitask\n");
        return sb.ToString();
    }

    private static string Zsh(
        IReadOnlyList<CompletionCommandInfo> commands,
        IReadOnlyList<string> rootOptions
    )
    {
        static string Quote(string text) => "'" + text.Replace("'", "'\\''") + "'";

        var sb = new StringBuilder();
        sb.Append("#compdef aitask\n");
        sb.Append(
            "# zsh completion for aitask. Load it with:  source <(aitask completion zsh)   (after compinit)\n"
        );
        sb.Append("_aitask() {\n");
        sb.Append("  local -a commands\n");
        sb.Append("  commands=(\n");
        foreach (var c in commands)
            sb.Append($"    {Quote(c.Name + ":" + c.Description.Replace(":", "\\:"))}\n");
        sb.Append("  )\n");
        sb.Append("  if (( CURRENT == 2 )); then\n");
        sb.Append("    _describe -t commands 'aitask command' commands\n");
        sb.Append($"    compadd -- {string.Join(' ', rootOptions)}\n");
        sb.Append("    return\n");
        sb.Append("  fi\n");
        sb.Append("  local cmd=\"${words[2]}\"\n");
        sb.Append("  case \"$cmd:${words[CURRENT-1]}\" in\n");
        foreach (var c in commands)
            foreach (var (option, values) in c.OptionChoices)
                sb.Append($"    {c.Name}:{option}) compadd -- {string.Join(' ', values)}; return ;;\n");
        sb.Append("  esac\n");
        sb.Append("  case \"$cmd\" in\n");
        foreach (var c in commands)
        {
            sb.Append($"    {c.Name})\n");
            if (c.ArgumentChoices.Count > 0)
                sb.Append(
                    $"      if [[ \"$PREFIX\" != -* ]]; then compadd -- {string.Join(' ', c.ArgumentChoices)}; return; fi\n"
                );
            sb.Append($"      compadd -- {string.Join(' ', c.Options)} ;;\n");
        }
        sb.Append("  esac\n");
        sb.Append("}\n");
        sb.Append("compdef _aitask aitask\n");
        return sb.ToString();
    }

    private static string PowerShell(
        IReadOnlyList<CompletionCommandInfo> commands,
        IReadOnlyList<string> rootOptions
    )
    {
        static string List(IEnumerable<string> items) =>
            string.Join(", ", items.Select(i => "'" + i.Replace("'", "''") + "'"));

        var sb = new StringBuilder();
        sb.Append(
            "# PowerShell completion for aitask. Load it with:  aitask completion powershell | Out-String | Invoke-Expression\n"
        );
        sb.Append("Register-ArgumentCompleter -Native -CommandName 'aitask' -ScriptBlock {\n");
        sb.Append("    param($wordToComplete, $commandAst, $cursorPosition)\n");
        sb.Append($"    $commands = @({List(commands.Select(c => c.Name))})\n");
        sb.Append($"    $rootOptions = @({List(rootOptions)})\n");
        sb.Append("    $options = @{\n");
        foreach (var c in commands)
            sb.Append($"        '{c.Name}' = @({List(c.Options)})\n");
        sb.Append("    }\n");
        sb.Append("    $choices = @{\n");
        foreach (var c in commands)
            foreach (var (option, values) in c.OptionChoices)
                sb.Append($"        '{c.Name}:{option}' = @({List(values)})\n");
        sb.Append("    }\n");
        sb.Append("    $positional = @{\n");
        foreach (var c in commands.Where(c => c.ArgumentChoices.Count > 0))
            sb.Append($"        '{c.Name}' = @({List(c.ArgumentChoices)})\n");
        sb.Append("    }\n");
        sb.Append(
            "    $words = @($commandAst.CommandElements | Select-Object -Skip 1 | ForEach-Object { $_.ToString() })\n"
        );
        sb.Append(
            "    if ($wordToComplete -ne '' -and $words.Count -gt 0) { $words = @($words | Select-Object -SkipLast 1) }\n"
        );
        sb.Append("    if ($words.Count -eq 0) {\n");
        sb.Append("        $candidates = $commands + $rootOptions\n");
        sb.Append("    } else {\n");
        sb.Append("        $cmd = $words[0]\n");
        sb.Append("        $prev = $words[$words.Count - 1]\n");
        sb.Append(
            "        if ($choices.ContainsKey(\"${cmd}:${prev}\")) { $candidates = $choices[\"${cmd}:${prev}\"] }\n"
        );
        sb.Append(
            "        elseif ($wordToComplete -notlike '-*' -and $positional.ContainsKey($cmd)) { $candidates = $positional[$cmd] }\n"
        );
        sb.Append("        elseif ($options.ContainsKey($cmd)) { $candidates = $options[$cmd] }\n");
        sb.Append("        else { $candidates = @() }\n");
        sb.Append("    }\n");
        sb.Append(
            "    $candidates | Where-Object { $_ -like \"$wordToComplete*\" } | ForEach-Object {\n"
        );
        sb.Append(
            "        [System.Management.Automation.CompletionResult]::new($_, $_, 'ParameterValue', $_)\n"
        );
        sb.Append("    }\n");
        sb.Append("}\n");
        return sb.ToString();
    }
}
