using System.Text.Json;
using Hrm.Evals;

namespace Hrm.Tests.Evals;

public sealed class EvalCalibrationTests
{
    [Fact]
    public void Calibration_command_reports_insufficient_evidence_and_never_accepts_fixture_reports()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "eval-calibrate-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(directory);
        try
        {
            var experiment = Path.Combine(directory, "experiment.json");
            var labels = Path.Combine(directory, "labels.json");
            var sample = new EvalSample(
                "v",
                1,
                new EvalResult(
                    "c",
                    "cli",
                    "model",
                    "T2",
                    "p",
                    true,
                    100,
                    1,
                    1,
                    1,
                    0.1m,
                    1,
                    new(true, true, true, true),
                    null
                )
                {
                    Judge = new(
                        "judge",
                        "code-review-v1",
                        true,
                        true,
                        100,
                        100,
                        100,
                        1,
                        1,
                        1,
                        0.1m,
                        null
                    ),
                }
            );
            File.WriteAllText(
                experiment,
                JsonSerializer.Serialize(
                    new
                    {
                        ExperimentId = Guid.NewGuid(),
                        IsFixture = false,
                        State = "completed",
                        Samples = new[] { sample },
                    }
                )
            );
            File.WriteAllText(
                labels,
                JsonSerializer.Serialize(
                    new { SchemaVersion = 1, Labels = new[] { new HumanEvalLabel("c", "v", true) } }
                )
            );
            Assert.Equal(1, EvalCalibrationCommand.Run(experiment, labels, directory));
            Assert.Contains(
                "\"Sufficient\": false",
                File.ReadAllText(Path.Combine(directory, "judge-calibration.json"))
            );
            File.WriteAllText(
                experiment,
                JsonSerializer.Serialize(
                    new
                    {
                        ExperimentId = Guid.NewGuid(),
                        IsFixture = true,
                        State = "completed",
                        Samples = new[] { sample },
                    }
                )
            );
            Assert.Throws<FormatException>(() =>
                EvalCalibrationCommand.Run(experiment, labels, directory)
            );
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
