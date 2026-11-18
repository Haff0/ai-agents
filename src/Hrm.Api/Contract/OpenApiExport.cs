using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.OpenApi.Readers;
using Microsoft.OpenApi.Writers;
using Swashbuckle.AspNetCore.Swagger;

namespace Hrm.Api.Contract;

/// <summary>Offline metadata export: no host start, DB migration, broker/provider access or listening socket.</summary>
public static class OpenApiExport
{
    public static string Generate(IServiceProvider services)
    {
        var document = services.GetRequiredService<ISwaggerProvider>().GetSwagger("v1");
        if (document.Paths.Count == 0)
            throw new InvalidOperationException("v1 OpenAPI contains no canonical API paths.");
        using var text = new StringWriter(CultureInfo.InvariantCulture);
        document.SerializeAsV3(new OpenApiJsonWriter(text));
        var source = text.ToString();
        _ = new OpenApiStringReader().Read(source, out var diagnostic);
        if (diagnostic.Errors.Count > 0)
            throw new InvalidOperationException(
                "Invalid generated OpenAPI: "
                    + string.Join("; ", diagnostic.Errors.Select(e => e.Message))
            );
        static JsonNode? Sort(JsonNode? node) =>
            node switch
            {
                JsonObject obj => new JsonObject(
                    obj.OrderBy(p => p.Key, StringComparer.Ordinal)
                        .Select(p => KeyValuePair.Create(p.Key, Sort(p.Value)))
                ),
                JsonArray array => new JsonArray(array.Select(Sort).ToArray()),
                _ => node?.DeepClone(),
            };
        return Sort(JsonNode.Parse(source))!
                .ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }

    public static void Write(IServiceProvider services, string path)
    {
        var json = Generate(services);
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, json, new UTF8Encoding(false));
        Console.WriteLine("Exported canonical OpenAPI v1 metadata.");
    }
}
