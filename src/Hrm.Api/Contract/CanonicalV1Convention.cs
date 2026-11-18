using Microsoft.AspNetCore.Mvc.ApplicationModels;

namespace Hrm.Api.Contract;

/// <summary>Applies URL versioning to every controller, including absolute action routes, retaining legacy aliases.</summary>
public sealed class CanonicalV1Convention : IApplicationModelConvention
{
    public void Apply(ApplicationModel application)
    {
        foreach (var controller in application.Controllers)
        {
            Add(controller.Selectors);
            foreach (var action in controller.Actions)
                Add(action.Selectors);
        }
    }

    private static void Add(IList<SelectorModel> selectors)
    {
        foreach (var selector in selectors.ToArray())
        {
            var route = selector.AttributeRouteModel;
            var template = route?.Template;
            if (template is null)
                continue;
            var prefix =
                template.StartsWith("~/", StringComparison.Ordinal) ? "~/"
                : template.StartsWith('/') ? "/"
                : "";
            var relative = template[prefix.Length..];
            if (relative != "api" && !relative.StartsWith("api/", StringComparison.Ordinal))
                continue;
            var canonical = new SelectorModel(selector)
            {
                AttributeRouteModel = new AttributeRouteModel(route!)
                {
                    Template = prefix + "api/v{version:apiVersion}" + relative[3..],
                    Name = null,
                },
            };
            route!.SuppressLinkGeneration = true;
            canonical.AttributeRouteModel.SuppressLinkGeneration = false;
            selectors.Add(canonical);
        }
    }
}
