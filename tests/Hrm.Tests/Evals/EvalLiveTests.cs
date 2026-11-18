using System.Text.Json;
using Hrm.Evals;
using Hrm.Tests.Routing;

namespace Hrm.Tests.Evals;

public sealed class EvalLiveTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Real_process_router_validator_budget_and_repeated_reports_work_with_local_cli_double(
        bool compareTemplateVersions
    )
    {
        if (OperatingSystem.IsWindows())
            return;
        using var templates = new Hrm.Tests.Prompts.PromptTestDirectory();
        templates.AddVersion(2);
        var selection = compareTemplateVersions
            ? new EvalPromptSelection(new[] { 1, 2 }, templates.Path)
            : null;
        var expectedRuns = compareTemplateVersions ? 8 : 4;
        var directory = Path.Combine(
            Path.GetTempPath(),
            "eval-process-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(directory);
        try
        {
            var executable = Path.Combine(directory, "cli-double.py");
            var c = EvalCaseLoader.Load(Path.Combine(RepoRoot.Path(), "evals/cases/smoke-01"));
            File.WriteAllText(
                executable,
                """
                #!/usr/bin/env python3
                import sys,json,pathlib,subprocess
                prompt=sys.stdin.read()
                assert 'package_id' in prompt and 'smoke-01' in prompt
                model=sys.argv[sys.argv.index('--model')+1]
                pathlib.Path('src/task.txt').write_text('accepted-1\n')
                pathlib.Path('.ai-run').mkdir(exist_ok=True)
                subprocess.run(['git','add','src/task.txt'],check=True)
                subprocess.run(['git','add','--renormalize','--','src/task.txt'],check=True)
                patch=subprocess.check_output(['git','diff','--cached']).decode()
                pathlib.Path('.ai-run/changes.patch').write_text(patch)
                result={'schema_version':'1.0','package_id':'smoke-01','status':'completed','summary':'Local process double',
                  'files_changed':[{'path':'src/task.txt','change':'modified'}],
                  'verification':[{'command':'local control','exit_code':0,'passed':True}],
                  'acceptance':[{'criterion':'marker','met':True,'evidence':'control'}],
                  'model':{'cli':'claude','name':model,'tier':'T2'},'blockers':[],'followups':[],
                  'usage':{'duration_ms':1,'input_tokens':100,'output_tokens':20}}
                pathlib.Path('.ai-run/result.json').write_text(json.dumps(result))
                pathlib.Path('.ai-run/report.md').write_text('Local test double; not AI evidence')
                pathlib.Path('.ai-run/verify.log').write_text('local control')
                print(json.dumps({'type':'result','model':model,'usage':{'input_tokens':100,'output_tokens':20},'total_cost_usd':0.004}))
                """
            );
            File.SetUnixFileMode(
                executable,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            );
            var config = Path.Combine(directory, "config.json");
            File.WriteAllText(
                config,
                JsonSerializer.Serialize(
                    new
                    {
                        MaxUsd = 2,
                        MaxCalls = expectedRuns,
                        Repetitions = 2,
                        CaseIds = new[] { c.Id },
                        Variants = new[]
                        {
                            new
                            {
                                Name = "local-a",
                                Cli = "claude",
                                Model = "local-model-a",
                                PromptVersion = "p1",
                            },
                            new
                            {
                                Name = "local-b",
                                Cli = "claude",
                                Model = "local-model-b",
                                PromptVersion = "p2",
                            },
                        },
                        AiCli = new
                        {
                            Providers = new Dictionary<string, object>
                            {
                                ["claude"] = new { Executable = executable },
                            },
                        },
                    }
                )
            );
            var output = Path.Combine(directory, "output");
            Assert.Equal(
                0,
                await EvalLiveApp.RunAsync(
                    config,
                    Path.Combine(RepoRoot.Path(), "evals/cases"),
                    output,
                    default,
                    selection
                )
            );
            using var report = JsonDocument.Parse(
                File.ReadAllText(Path.Combine(output, "comparison.json"))
            );
            var samples = report.RootElement.GetProperty("Samples").EnumerateArray().ToArray();
            Assert.Equal(expectedRuns, samples.Length);
            Assert.All(
                samples,
                s =>
                {
                    var result = s.GetProperty("Result");
                    Assert.True(result.GetProperty("ContractPassed").GetBoolean());
                    Assert.True(result.GetProperty("Passed").GetBoolean());
                    Assert.Equal(0.004m, result.GetProperty("CostUsd").GetDecimal());
                }
            );
            var history = Assert.Single(
                Directory.GetFiles(
                    Path.Combine(output, "history"),
                    "experiment.json",
                    SearchOption.AllDirectories
                )
            );
            using var experiment = JsonDocument.Parse(File.ReadAllText(history));
            Assert.Equal("completed", experiment.RootElement.GetProperty("State").GetString());
            Assert.Equal(
                0.004m * expectedRuns,
                experiment
                    .RootElement.GetProperty("Budget")
                    .GetProperty("AccountedUsd")
                    .GetDecimal()
            );
            Assert.DoesNotContain("accepted-1", File.ReadAllText(history));

            if (compareTemplateVersions)
            {
                Assert.Equal(
                    new[] { 1, 2 },
                    samples
                        .Select(s =>
                            s.GetProperty("Result").GetProperty("PromptTemplateVersion").GetInt32()
                        )
                        .Distinct()
                        .Order()
                );
                var manifest = experiment.RootElement.GetProperty("Manifest");
                Assert.Equal(4, manifest.GetProperty("Variants").GetArrayLength());
                Assert.All(
                    manifest.GetProperty("Variants").EnumerateArray(),
                    v => Assert.Equal("executor/run", v.GetProperty("PromptTemplateId").GetString())
                );
                Assert.Equal(4, manifest.GetProperty("PromptSources").GetArrayLength());
            }

            var limited = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(config))!;
            limited["MaxCalls"] = 1;
            File.WriteAllText(config, limited.ToJsonString());
            var stoppedOutput = Path.Combine(directory, "limited");
            Assert.Equal(
                1,
                await EvalLiveApp.RunAsync(
                    config,
                    Path.Combine(RepoRoot.Path(), "evals/cases"),
                    stoppedOutput,
                    default,
                    selection
                )
            );
            var stoppedPath = Assert.Single(
                Directory.GetFiles(
                    Path.Combine(stoppedOutput, "history"),
                    "experiment.json",
                    SearchOption.AllDirectories
                )
            );
            using var stopped = JsonDocument.Parse(File.ReadAllText(stoppedPath));
            Assert.Equal("stopped", stopped.RootElement.GetProperty("State").GetString());
            Assert.Single(stopped.RootElement.GetProperty("Samples").EnumerateArray());
            Assert.Equal(
                "EvalBudgetExceeded",
                stopped.RootElement.GetProperty("Budget").GetProperty("StopReason").GetString()
            );

            File.WriteAllText(
                executable,
                File.ReadAllText(executable).Replace("'status':'completed'", "'status':'failed'")
            );
            limited["MaxCalls"] = 4;
            File.WriteAllText(config, limited.ToJsonString());
            var failedOutput = Path.Combine(directory, "invalid-contract");
            Assert.Equal(
                1,
                await EvalLiveApp.RunAsync(
                    config,
                    Path.Combine(RepoRoot.Path(), "evals/cases"),
                    failedOutput,
                    default,
                    selection
                )
            );
            using var rejected = JsonDocument.Parse(
                File.ReadAllText(Path.Combine(failedOutput, "comparison.json"))
            );
            Assert.All(
                rejected.RootElement.GetProperty("Samples").EnumerateArray(),
                s =>
                    Assert.False(s.GetProperty("Result").GetProperty("ContractPassed").GetBoolean())
            );
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
