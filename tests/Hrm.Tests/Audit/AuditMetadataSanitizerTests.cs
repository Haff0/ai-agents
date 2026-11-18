using System.Text.Json;
using Hrm.Application.Features.Audit;
using Hrm.Domain.Audit;

namespace Hrm.Tests.Audit;

public class AuditMetadataSanitizerTests
{
    private static JsonElement Parse(string? json)
    {
        Assert.NotNull(json);
        return JsonDocument.Parse(json!).RootElement.Clone();
    }

    [Theory]
    [InlineData("apiKey")]
    [InlineData("API_KEY")]
    [InlineData("x-api-key")]
    [InlineData("accessToken")]
    [InlineData("clientSecret")]
    [InlineData("Password")]
    [InlineData("Authorization")]
    [InlineData("connectionString")]
    [InlineData("KeyHash")]
    public void Khoa_nghe_giong_secret_luon_bi_che_bat_ke_noi_dung(string key)
    {
        var json = AuditMetadataSanitizer.ToJson(
            new Dictionary<string, object?> { [key] = "harmless-looking" }
        );

        Assert.DoesNotContain("harmless-looking", json);
        Assert.Contains(AuditMetadataSanitizer.Mask, json);
    }

    [Theory]
    [InlineData("sk-abcdefghijklmnopqrstuvwxyz")]
    [InlineData("ghp_abcdefghijklmnopqrstuvwxyz0123")]
    [InlineData("xoxb-1234567890-abcdefghij")]
    [InlineData("Bearer abcdefghijklmnopqrstuv")]
    [InlineData("token=abcd1234efgh")]
    public void Gia_tri_giong_token_bi_che(string value)
    {
        var json = AuditMetadataSanitizer.ToJson(
            new Dictionary<string, object?> { ["detail"] = "before " + value + " after" }
        );

        Assert.DoesNotContain(value, json);
        Assert.Contains("before", json);
    }

    [Fact]
    public void Email_bi_che_va_dia_chi_khac_giu_nguyen()
    {
        var json = AuditMetadataSanitizer.ToJson(
            new Dictionary<string, object?>
            {
                ["owner"] = "jane.doe+x@example.co.uk",
                ["repo"] = "https://github.com/org/repo.git",
            }
        );

        Assert.DoesNotContain("jane.doe", json);
        Assert.Contains("https://github.com/org/repo.git", json);
    }

    [Fact]
    public void Gia_tri_bien_moi_truong_secret_bi_che()
    {
        const string name = "HRM_AUDIT_TEST_ONLY_API_KEY";
        const string value = "audit-test-secret-value-9f3a1";
        Environment.SetEnvironmentVariable(name, value);
        try
        {
            var json = AuditMetadataSanitizer.ToJson(
                new Dictionary<string, object?> { ["error"] = $"failed using {value}" }
            );
            Assert.DoesNotContain(value, json);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    [Fact]
    public void Chi_luu_gia_tri_nguyen_thuy_khong_long_cau_truc()
    {
        var json = AuditMetadataSanitizer.ToJson(
            new Dictionary<string, object?>
            {
                ["n"] = 5,
                ["b"] = true,
                ["id"] = Guid.Parse("11111111-2222-3333-4444-555555555555"),
                ["status"] = Hrm.Domain.Tasks.WorkRequestStatus.Cancelling,
                ["when"] = new DateTime(2026, 10, 10, 1, 2, 3, DateTimeKind.Utc),
                ["nothing"] = null,
                ["list"] = new[] { "a", "b" },
                ["obj"] = new { Inner = "x" },
            }
        );

        var root = Parse(json);
        Assert.All(
            root.EnumerateObject(),
            p =>
                Assert.True(
                    p.Value.ValueKind
                        is JsonValueKind.Number
                            or JsonValueKind.True
                            or JsonValueKind.False
                            or JsonValueKind.String
                            or JsonValueKind.Null,
                    p.Name
                )
        );
        Assert.Equal(5, root.GetProperty("n").GetInt32());
        Assert.True(root.GetProperty("b").GetBoolean());
        Assert.Equal("11111111-2222-3333-4444-555555555555", root.GetProperty("id").GetString());
        Assert.Equal("Cancelling", root.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("nothing").ValueKind);
    }

    [Fact]
    public void Ky_tu_dieu_khien_bi_bo_va_chuoi_dai_bi_cat()
    {
        var json = AuditMetadataSanitizer.ToJson(
            new Dictionary<string, object?>
            {
                ["text"] = "line1\nline2\u0000\u001b[31m",
                ["long"] = new string('x', 5000),
            }
        );

        var root = Parse(json);
        var text = root.GetProperty("text").GetString()!;
        Assert.DoesNotContain('\n', text);
        Assert.DoesNotContain('\u0000', text);
        Assert.True(
            root.GetProperty("long").GetString()!.Length
                <= AuditMetadataSanitizer.MaxValueLength + 1
        );
    }

    [Fact]
    public void Qua_nhieu_truong_hoac_qua_dung_luong_thi_cat_va_danh_dau()
    {
        var many = Enumerable.Range(0, 100).ToDictionary(i => $"k{i:D3}", i => (object?)i);
        var tooBig = Enumerable
            .Range(0, 24)
            .ToDictionary(i => $"big{i:D2}", _ => (object?)new string('y', 190));

        var a = AuditMetadataSanitizer.ToJson(many);
        var b = AuditMetadataSanitizer.ToJson(tooBig);

        Assert.True(Parse(a).GetProperty(AuditMetadataSanitizer.TruncatedKey).GetBoolean());
        Assert.Equal(AuditMetadataSanitizer.MaxEntries + 1, Parse(a).EnumerateObject().Count());

        Assert.True(b!.Length <= AuditEntry.MaxMetadataLength);
        Assert.True(Parse(b).GetProperty(AuditMetadataSanitizer.TruncatedKey).GetBoolean());
    }

    [Fact]
    public void Rong_hoac_null_khong_co_metadata()
    {
        Assert.Null(AuditMetadataSanitizer.ToJson(null));
        Assert.Null(AuditMetadataSanitizer.ToJson(new Dictionary<string, object?>()));
    }
}
