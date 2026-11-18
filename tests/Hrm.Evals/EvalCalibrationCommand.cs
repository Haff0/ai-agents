using System.Text.Json;

namespace Hrm.Evals;

public static class EvalCalibrationCommand
{
    private sealed class LabelsFile
    {
        public int SchemaVersion { get; set; }
        public int MinimumSamples { get; set; } = 10;
        public decimal MinimumAgreement { get; set; } = 0.8m;
        public List<HumanEvalLabel> Labels { get; set; } = new();
    }

    public static int Run(string experiment, string labelsPath, string output)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(experiment));
        var root = doc.RootElement;
        if (
            root.GetProperty("IsFixture").GetBoolean()
            || root.GetProperty("State").GetString() != "completed"
        )
            throw new FormatException("Calibration requires a completed provider experiment.");
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var labels =
            JsonSerializer.Deserialize<LabelsFile>(File.ReadAllText(labelsPath), options)
            ?? throw new FormatException("Missing human labels.");
        if (labels.SchemaVersion != 1 || labels.Labels.Count == 0)
            throw new FormatException("Missing/version-invalid human labels.");
        var samples = JsonSerializer.Deserialize<List<EvalSample>>(
            root.GetProperty("Samples").GetRawText(),
            options
        )!;
        var report = EvalEvidence.Calibrate(
            samples,
            labels.Labels,
            labels.MinimumSamples,
            labels.MinimumAgreement
        );
        Directory.CreateDirectory(output);
        File.WriteAllText(
            Path.Combine(output, "judge-calibration.json"),
            JsonSerializer.Serialize(
                new
                {
                    SchemaVersion = 1,
                    ExperimentId = root.GetProperty("ExperimentId").GetString(),
                    labels.MinimumSamples,
                    labels.MinimumAgreement,
                    Result = report,
                },
                new JsonSerializerOptions { WriteIndented = true }
            ) + "\n"
        );
        File.WriteAllText(
            Path.Combine(output, "judge-calibration.md"),
            $"# Judge-human calibration\n\nCompared {report.ComparedCases}/{report.LabeledCases} labeled case/configurations; agreements {report.Agreements}.\n\nSufficient: {report.Sufficient}. Gate passed: {report.Passed}. See judge-calibration.json for thresholds and source experiment.\n"
        );
        return report.Passed ? 0 : 1;
    }
}
