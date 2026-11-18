using Hrm.Application.Abstractions.CodeSearch;
using Hrm.Application.Abstractions.Indexing;
using Hrm.Infrastructure.CodeSearch;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Indexing;

public static class IndexingServiceCollectionExtensions
{
    /// <summary>
    /// Đăng ký lập chỉ mục mã nguồn (plan 010): chọn nhà cung cấp embedding theo <c>Embedding:Provider</c>, kho vector Qdrant
    /// (phía ghi), bộ chia chunk, bộ phát hiện thay đổi git, <see cref="IIndexer"/> và lưu trữ job/trạng thái.
    /// Thay cho đăng ký <c>IEmbeddingService</c> cố định vào OpenAI trước đây.
    /// </summary>
    public static IServiceCollection AddCodeIndexing(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services.Configure<IndexingOptions>(configuration.GetSection(IndexingOptions.SectionName));
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<IndexingOptions>>().Value);

        // Biến môi trường kiểu docker-compose cho các thiết lập mới của embedding (bổ sung cho PostConfigure có sẵn).
        services.PostConfigure<EmbeddingOptions>(options =>
        {
            var provider = configuration["EMBEDDING_PROVIDER"];
            if (
                !string.IsNullOrWhiteSpace(provider)
                && Enum.TryParse<EmbeddingProvider>(
                    provider.Trim(),
                    ignoreCase: true,
                    out var parsed
                )
            )
                options.Provider = parsed;

            if (int.TryParse(configuration["EMBEDDING_SIZE"], out var size) && size > 0)
                options.Dimensions = size;
        });

        // Nhà cung cấp embedding chọn lúc chạy theo cấu hình: OpenAi / OpenAiCompatible → OpenAiEmbeddingService, Ollama → cục bộ.
        services.AddHttpClient<OpenAiEmbeddingService>();
        services.AddHttpClient<OllamaEmbeddingService>();
        services.AddTransient<IEmbeddingService>(sp =>
            sp.GetRequiredService<IOptions<EmbeddingOptions>>().Value.Provider
            == EmbeddingProvider.Ollama
                ? sp.GetRequiredService<OllamaEmbeddingService>()
                : sp.GetRequiredService<OpenAiEmbeddingService>()
        );

        services.AddHttpClient<ICodeVectorStore, QdrantCodeVectorStore>();
        services.AddSingleton<IIndexEnvironment, IndexEnvironment>();

        services.AddSingleton<LineChunker>();
        services.AddSingleton<RoslynChunker>();
        services.AddSingleton<IChunker, CompositeChunker>();
        services.AddSingleton<IGitChangeDetector, GitChangeDetector>();

        services.AddScoped<IIndexer, IndexingService>();
        services.AddScoped<IIndexJobRepository, EfIndexJobRepository>();
        return services;
    }
}
