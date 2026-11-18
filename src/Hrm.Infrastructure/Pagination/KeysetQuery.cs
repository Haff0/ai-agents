using System.Linq.Expressions;
using Hrm.Application.Abstractions.Pagination;

namespace Hrm.Infrastructure.Pagination;

/// <summary>Stable created-desc/id-desc order, immutable watermark and one lookahead row. No offset scan.</summary>
public static class KeysetQuery
{
    public static IQueryable<T> Seek<T>(this IQueryable<T> query, CursorPosition position)
    {
        if (
            position.Limit is < 1 or > 100
            || (position.AfterCreatedUtc is null) != (position.AfterId is null)
        )
            throw new ArgumentException("Invalid host cursor position.");
        var row = Expression.Parameter(typeof(T), "row");
        var created = Expression.Property(row, "CreatedUtc");
        var id = Expression.Property(row, "Id");
        Expression filter = Expression.LessThanOrEqual(
            created,
            Expression.Constant(position.SnapshotUtc)
        );
        if (position.AfterCreatedUtc is { } at && position.AfterId is { } key)
        {
            var older = Expression.LessThan(created, Expression.Constant(at));
            var same = Expression.Equal(created, Expression.Constant(at));
            var idLess = Expression.LessThan(
                Expression.Call(
                    id,
                    typeof(Guid).GetMethod(nameof(Guid.CompareTo), [typeof(Guid)])!,
                    Expression.Constant(key)
                ),
                Expression.Constant(0)
            );
            filter = Expression.AndAlso(
                filter,
                Expression.OrElse(older, Expression.AndAlso(same, idLess))
            );
        }
        return query
            .Where(Expression.Lambda<Func<T, bool>>(filter, row))
            .OrderByDescending(Expression.Lambda<Func<T, DateTime>>(created, row))
            .ThenByDescending(Expression.Lambda<Func<T, Guid>>(id, row))
            .Take(position.Limit + 1);
    }
}
