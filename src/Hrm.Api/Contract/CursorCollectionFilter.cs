using System.Collections;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Hrm.Api.Contract;

/// <summary>Pages complete, already-authorized metadata/catalog collections. Large stores use database keysets instead.</summary>
public sealed class CursorCollectionFilter(CursorPagination pagination) : IAsyncResultFilter
{
    public static bool IsCompleteCollection(string controller, string action) =>
        (controller, action)
            is
                ("Projects", "List" or "ListMembers")
                or
                ("NotificationSubscriptions", "List")
                or
                ("ReviewRounds", "List")
                or
                ("RunDiagnostics", "List")
                or
                ("Schedules", "Templates");

    public async Task OnResultExecutionAsync(
        ResultExecutingContext context,
        ResultExecutionDelegate next
    )
    {
        if (
            LegacyRouteHeadersMiddleware.IsV1(context.HttpContext.Request)
            && context.ActionDescriptor is ControllerActionDescriptor action
            && IsCompleteCollection(action.ControllerName, action.ActionName)
            && context.Result is ObjectResult result
            && result.Value is IEnumerable rows
            && result.StatusCode is null or >= 200 and < 300
        )
        {
            var session = pagination.Read(context.HttpContext);
            result.Value = pagination.Materialized(rows.Cast<object>(), session);
            result.DeclaredType = result.Value.GetType();
        }
        await next();
    }
}
