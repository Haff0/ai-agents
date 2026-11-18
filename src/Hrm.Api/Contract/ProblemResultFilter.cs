using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace Hrm.Api.Contract;

/// <summary>Normalizes MVC errors including automatic model validation and bare NotFound/BadRequest results.</summary>
public sealed class ProblemResultFilter : IAsyncAlwaysRunResultFilter, IOrderedFilter
{
    public int Order => int.MaxValue - 10;

    public async Task OnResultExecutionAsync(
        ResultExecutingContext context,
        ResultExecutionDelegate next
    )
    {
        // Legacy POSTs have no ambient URL version. Explicitly generate a resolvable canonical Location.
        if (context.Result is CreatedAtActionResult created)
        {
            created.RouteValues ??= new Microsoft.AspNetCore.Routing.RouteValueDictionary();
            created.RouteValues.TryAdd("version", "1");
        }
        if (context.Result is AcceptedAtActionResult accepted)
        {
            accepted.RouteValues ??= new Microsoft.AspNetCore.Routing.RouteValueDictionary();
            accepted.RouteValues.TryAdd("version", "1");
        }
        var status = (context.Result as IStatusCodeActionResult)?.StatusCode;
        if (status is >= 400 && !context.HttpContext.Response.HasStarted)
        {
            var original = (context.Result as ObjectResult)?.Value as ProblemDetails;
            var problem = ProblemContract.Create(context.HttpContext, status.Value, original);
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            context.Result = new JsonResult(problem)
            {
                StatusCode = status,
                ContentType = ProblemContract.MediaType,
            };
        }
        await next();
    }
}
