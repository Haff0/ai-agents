using System.Text;
using Hrm.Application.Abstractions.Indexing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Hrm.Infrastructure.Indexing;

/// <summary>
/// Chia mã C# theo cú pháp (plan 010 phase 1): mỗi method/constructor/property có thân là một chunk <c>method</c> (kèm
/// chú thích XML phía trên), mỗi kiểu có thêm một chunk <c>type</c> dạng "bộ xương" (khai báo + thành viên, thân method được
/// rút gọn). Kiểu không có method (DTO, enum, interface) là một chunk nguyên vẹn. Chunk vượt <c>MaxChunkChars</c> được chia
/// theo cửa sổ dòng nhưng vẫn mang số dòng đúng của file gốc. Không có kiểu nào (top-level statements) thì dùng chia theo dòng.
/// </summary>
public sealed class RoslynChunker : IChunker
{
    private const string Language = "csharp";

    private readonly LineChunker _lines;
    private readonly int _maxChars;
    private readonly int _maxChunks;

    public RoslynChunker(IndexingOptions options, LineChunker lines)
    {
        _lines = lines;
        _maxChars = Math.Max(200, options.MaxChunkChars);
        _maxChunks = Math.Max(1, options.MaxChunksPerFile);
    }

    public IReadOnlyList<CodeChunk> Chunk(string path, string text)
    {
        var tree = CSharpSyntaxTree.ParseText(text);
        var root = tree.GetRoot();
        var chunks = new List<CodeChunk>();

        foreach (var type in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
        {
            var ns = NamespaceOf(type);
            var className = QualifiedName(type);
            var members = (type as TypeDeclarationSyntax)?.Members ?? default;

            var callables = members.Where(IsCallable).ToList();
            var hasNestedTypes = members.Any(m => m is BaseTypeDeclarationSyntax);

            foreach (var member in callables)
                AddMemberChunks(chunks, path, text, tree, member, ns, className);

            if (type is TypeDeclarationSyntax td && (callables.Count > 0 || hasNestedTypes))
                AddChunk(
                    chunks,
                    path,
                    tree,
                    "type",
                    Skeleton(text, td),
                    TrimmedSpan(text, td, includeLeadingComments: true),
                    ns,
                    className,
                    null
                );
            else
                AddWholeTypeChunks(chunks, path, text, tree, type, ns, className);
        }

        if (chunks.Count == 0)
            return _lines.Chunk(path, text);

        return chunks.OrderBy(c => c.StartLine).ThenBy(c => c.EndLine).Take(_maxChunks).ToList();
    }

    private void AddMemberChunks(
        List<CodeChunk> chunks,
        string path,
        string text,
        SyntaxTree tree,
        MemberDeclarationSyntax member,
        string? ns,
        string className
    )
    {
        var span = TrimmedSpan(text, member, includeLeadingComments: true);
        var content = text.Substring(span.Start, span.Length);
        var name = MemberName(member);
        var startLine = tree.GetLineSpan(span).StartLinePosition.Line + 1;

        if (content.Length <= _maxChars)
        {
            AddChunk(chunks, path, tree, "method", content, span, ns, className, name);
            return;
        }

        foreach (var (start, end, part) in _lines.Split(content, startLine))
            chunks.Add(
                new CodeChunk(path, start, end, Language, "method", part, className, name, ns)
            );
    }

    private void AddWholeTypeChunks(
        List<CodeChunk> chunks,
        string path,
        string text,
        SyntaxTree tree,
        BaseTypeDeclarationSyntax type,
        string? ns,
        string className
    )
    {
        var span = TrimmedSpan(text, type, includeLeadingComments: true);
        var content = text.Substring(span.Start, span.Length);
        var startLine = tree.GetLineSpan(span).StartLinePosition.Line + 1;

        if (content.Length <= _maxChars)
        {
            AddChunk(chunks, path, tree, "type", content, span, ns, className, null);
            return;
        }

        foreach (var (start, end, part) in _lines.Split(content, startLine))
            chunks.Add(
                new CodeChunk(path, start, end, Language, "type", part, className, null, ns)
            );
    }

    private static void AddChunk(
        List<CodeChunk> chunks,
        string path,
        SyntaxTree tree,
        string chunkType,
        string content,
        TextSpan span,
        string? ns,
        string className,
        string? method
    )
    {
        var lineSpan = tree.GetLineSpan(span);
        chunks.Add(
            new CodeChunk(
                path,
                lineSpan.StartLinePosition.Line + 1,
                lineSpan.EndLinePosition.Line + 1,
                Language,
                chunkType,
                content,
                className,
                method,
                ns
            )
        );
    }

    /// <summary>Khai báo kiểu + thành viên; thân method/property rút gọn còn chữ ký, kiểu lồng nhau còn dòng khai báo.</summary>
    private string Skeleton(string text, TypeDeclarationSyntax type)
    {
        var sb = new StringBuilder();
        var start = LeadingStart(type);
        var headerEnd = type.OpenBraceToken.IsMissing
            ? type.Span.End
            : type.OpenBraceToken.Span.End;
        sb.AppendLine(text.Substring(start, headerEnd - start).TrimEnd());

        foreach (var member in type.Members)
        {
            switch (member)
            {
                case BaseTypeDeclarationSyntax nested:
                    {
                        var nestedHeaderEnd =
                            nested is TypeDeclarationSyntax nestedType
                            && !nestedType.OpenBraceToken.IsMissing
                                ? nestedType.OpenBraceToken.SpanStart
                                : nested.Span.End;
                        var header = text.Substring(
                                nested.SpanStart,
                                nestedHeaderEnd - nested.SpanStart
                            )
                            .Trim();
                        sb.Append("    ").Append(header).AppendLine(" { ... }");
                        break;
                    }
                case var callable when IsCallable(callable):
                    sb.Append("    ").Append(Signature(text, callable)).AppendLine(" { ... }");
                    break;
                default:
                    foreach (var line in member.ToFullString().Trim().Split('\n'))
                        sb.Append("    ").AppendLine(line.TrimEnd('\r').TrimStart());
                    break;
            }

            if (sb.Length > _maxChars)
            {
                sb.AppendLine("    // ...");
                break;
            }
        }

        sb.Append('}');
        return sb.ToString();
    }

    private static string Signature(string text, MemberDeclarationSyntax member)
    {
        var attributes = member.AttributeLists;
        var start = attributes.Count > 0 ? attributes[^1].Span.End : member.SpanStart;
        var end = BodyStart(member) ?? member.Span.End;
        return text.Substring(start, Math.Max(0, end - start)).Trim();
    }

    private static int? BodyStart(MemberDeclarationSyntax member) =>
        member switch
        {
            BaseMethodDeclarationSyntax m => (m.Body as SyntaxNode ?? m.ExpressionBody)?.SpanStart,
            PropertyDeclarationSyntax p => (
                p.AccessorList as SyntaxNode ?? p.ExpressionBody
            )?.SpanStart,
            IndexerDeclarationSyntax i => (
                i.AccessorList as SyntaxNode ?? i.ExpressionBody
            )?.SpanStart,
            EventDeclarationSyntax e => e.AccessorList?.SpanStart,
            _ => null,
        };

    private static bool IsCallable(MemberDeclarationSyntax member) =>
        member switch
        {
            BaseMethodDeclarationSyntax m => m.Body is not null || m.ExpressionBody is not null,
            PropertyDeclarationSyntax p => p.ExpressionBody is not null
                || HasAccessorBody(p.AccessorList),
            IndexerDeclarationSyntax i => i.ExpressionBody is not null
                || HasAccessorBody(i.AccessorList),
            EventDeclarationSyntax e => HasAccessorBody(e.AccessorList),
            _ => false,
        };

    private static bool HasAccessorBody(AccessorListSyntax? list) =>
        list is not null
        && list.Accessors.Any(a => a.Body is not null || a.ExpressionBody is not null);

    private static string MemberName(MemberDeclarationSyntax member) =>
        member switch
        {
            MethodDeclarationSyntax m => m.Identifier.Text,
            ConstructorDeclarationSyntax c => c.Identifier.Text,
            DestructorDeclarationSyntax d => "~" + d.Identifier.Text,
            OperatorDeclarationSyntax o => "operator " + o.OperatorToken.Text,
            ConversionOperatorDeclarationSyntax c => "operator " + c.Type,
            PropertyDeclarationSyntax p => p.Identifier.Text,
            IndexerDeclarationSyntax => "this[]",
            EventDeclarationSyntax e => e.Identifier.Text,
            _ => member.Kind().ToString(),
        };

    /// <summary>Đầu chunk: chú thích phía trên (nếu có) hoặc chính khai báo; bỏ dòng trống/<c>#region</c> đứng trước.</summary>
    private static int LeadingStart(SyntaxNode node)
    {
        foreach (var trivia in node.GetLeadingTrivia())
        {
            if (
                trivia.IsKind(SyntaxKind.SingleLineCommentTrivia)
                || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia)
                || trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia)
                || trivia.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia)
            )
                return trivia.SpanStart;
        }

        return node.SpanStart;
    }

    private static TextSpan TrimmedSpan(
        string text,
        SyntaxNode node,
        bool includeLeadingComments = false
    )
    {
        var start = includeLeadingComments ? LeadingStart(node) : node.SpanStart;
        return TextSpan.FromBounds(start, node.Span.End);
    }

    private static string? NamespaceOf(SyntaxNode node)
    {
        var names = node.Ancestors()
            .OfType<BaseNamespaceDeclarationSyntax>()
            .Select(n => n.Name.ToString())
            .Reverse()
            .ToArray();
        return names.Length == 0 ? null : string.Join('.', names);
    }

    private static string QualifiedName(BaseTypeDeclarationSyntax type)
    {
        var names = type.Ancestors()
            .OfType<BaseTypeDeclarationSyntax>()
            .Select(t => t.Identifier.Text)
            .Reverse()
            .ToList();
        names.Add(type.Identifier.Text);
        return string.Join('.', names);
    }
}

/// <summary>Chọn bộ chia theo phần mở rộng: C# theo cú pháp, còn lại theo cửa sổ dòng. Lỗi parse C# thì lùi về theo dòng.</summary>
public sealed class CompositeChunker : IChunker
{
    private readonly RoslynChunker _roslyn;
    private readonly LineChunker _lines;

    public CompositeChunker(RoslynChunker roslyn, LineChunker lines)
    {
        _roslyn = roslyn;
        _lines = lines;
    }

    public IReadOnlyList<CodeChunk> Chunk(string path, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Array.Empty<CodeChunk>();
        if (!path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            return _lines.Chunk(path, text);

        try
        {
            return _roslyn.Chunk(path, text);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return _lines.Chunk(path, text);
        }
    }
}
