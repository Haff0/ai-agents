using Hrm.Contracts.Api;
using Microsoft.OpenApi.Any;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Hrm.Api.Contract;

public sealed class ContractDocumentFilter : IDocumentFilter
{
    public void Apply(OpenApiDocument document, DocumentFilterContext context)
    {
        // Operation-level requirements are authoritative; anonymous/version and HMAC webhooks must not inherit ApiKey.
        document.SecurityRequirements.Clear();
        foreach (var operation in document.Paths.Values.SelectMany(p => p.Operations.Values))
        {
            foreach (var status in ContractResponseCatalog.ErrorStatuses)
            {
                var code = status.ToString();
                if (!operation.Responses.TryGetValue(code, out var response))
                    continue;
                var key = "Error" + code;
                document.Components.Responses.TryAdd(key, response);
                operation.Responses[code] = new OpenApiResponse
                {
                    Reference = new OpenApiReference { Type = ReferenceType.Response, Id = key },
                };
            }
        }
    }
}

public sealed class ContractSchemaFilter : ISchemaFilter
{
    public void Apply(OpenApiSchema schema, SchemaFilterContext context)
    {
        if (ContractResponseCatalog.IsPaged(context.Type))
        {
            schema.Required.Add("items");
            schema.Required.Add("nextCursor");
            if (schema.Properties.TryGetValue("nextCursor", out var next))
                next.Nullable = true;
        }
        if (
            context.Type == typeof(ApiProblem)
            && schema.Properties.TryGetValue("errorCode", out var code)
        )
        {
            code.Description =
                "Stable machine code; unknown future codes must be handled. See ErrorCodes in Hrm.Contracts.";
            var known = new OpenApiArray();
            foreach (var value in ErrorCodes.All)
                known.Add(new OpenApiString(value));
            code.Extensions["x-error-codes"] = known;
        }
    }
}
