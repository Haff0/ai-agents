using Hrm.Application.Abstractions.Dispatch;

namespace Hrm.Tests.Dispatch;

internal static class Pkg
{
    /// <summary>Package hợp lệ tối thiểu; mặc định scope là <c>src/&lt;id&gt;/**</c> nên các package khác nhau không chồng lấn.</summary>
    public static WorkPackage Make(
        string id,
        string[]? dependsOn = null,
        string[]? scope = null,
        string role = "implementer",
        string? tier = null,
        string? cli = null,
        string plan = "003",
        int timeoutMinutes = 0,
        string body = "# Mục tiêu\nLàm việc được giao."
    ) =>
        new(
            id,
            plan,
            $"Title {id}",
            role,
            tier,
            cli,
            dependsOn ?? Array.Empty<string>(),
            scope ?? new[] { $"src/{id}/**" },
            Array.Empty<string>(),
            $"ai/{plan}/{id}",
            timeoutMinutes,
            body
        );

    public static string FrontMatter(
        string id = "PKG-1",
        string plan = "003",
        string title = "Thêm tính năng",
        string role = "implementer",
        string? extra = null,
        string scopeBlock = "files_scope:\n  - src/a/**",
        string body = "# Mục tiêu\nXong việc.\n"
    ) =>
        $"---\nid: {id}\nplan: {plan}\ntitle: {title}\nrole: {role}\n{scopeBlock}\n{extra}\n---\n\n{body}";
}
