using Hrm.Application.Abstractions.Messaging;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace Hrm.Infrastructure.Messaging;

/// <summary>
/// Kết nối + kênh publisher dùng publisher confirms (kết nối tạo lười, tự dựng lại sau lỗi).
/// <see cref="PublishAsync"/> chỉ trả về khi broker đã xác nhận message; mọi lỗi đều thành <see cref="EventPublishException"/>.
/// </summary>
public sealed class RabbitPublishChannel : IAsyncDisposable
{
    private readonly RabbitOptions _options;
    private readonly string _connectionName;
    private readonly bool _declareTopology;
    private readonly ILogger? _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IConnection? _conn;
    private IChannel? _ch;

    public RabbitPublishChannel(
        RabbitOptions options,
        string connectionName,
        bool declareTopology = true,
        ILogger? logger = null
    )
    {
        _options = options;
        _connectionName = connectionName;
        _declareTopology = declareTopology;
        _logger = logger;
    }

    public async Task PublishAsync(
        string exchange,
        string routingKey,
        BasicProperties properties,
        ReadOnlyMemory<byte> body,
        bool mandatory,
        CancellationToken ct
    )
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(_options.PublishConfirmTimeout);
        var acquired = false;
        try
        {
            await _gate.WaitAsync(deadline.Token);
            acquired = true;
            var channel = await GetChannelAsync(deadline.Token);
            // Kênh bật confirms + tracking: lời gọi chỉ hoàn tất khi broker ack; nack/return → PublishException.
            await channel.BasicPublishAsync(
                exchange,
                routingKey,
                mandatory,
                properties,
                body,
                deadline.Token
            );
        }
        catch (PublishException ex)
        {
            var kind = ex.IsReturn ? PublishFailureKind.Unroutable : PublishFailureKind.Rejected;
            throw new EventPublishException(
                kind,
                ex.IsReturn
                    ? $"RabbitMQ không định tuyến được message (exchange '{exchange}', routing key '{routingKey}'): thiếu queue/binding."
                    : $"RabbitMQ từ chối (nack) message tới exchange '{exchange}'.",
                ex
            );
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            if (acquired)
                await ResetAsync();
            throw new EventPublishException(
                PublishFailureKind.Timeout,
                $"RabbitMQ {_options.Host}:{_options.Port} không xác nhận message trong {_options.PublishConfirmTimeout.TotalSeconds:0}s.",
                ex
            );
        }
        catch (EventPublishException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (acquired)
                await ResetAsync();
            throw new EventPublishException(
                PublishFailureKind.BrokerUnavailable,
                $"Không publish được lên RabbitMQ {_options.Host}:{_options.Port}: {ex.Message}",
                ex
            );
        }
        finally
        {
            if (acquired)
                _gate.Release();
        }
    }

    private async Task<IChannel> GetChannelAsync(CancellationToken ct)
    {
        if (_ch is { IsOpen: true })
            return _ch;

        await ResetAsync();
        var factory = new ConnectionFactory
        {
            HostName = _options.Host,
            Port = _options.Port,
            UserName = _options.User,
            Password = _options.Pass,
            VirtualHost = _options.VHost,
            RequestedConnectionTimeout = _options.PublishConfirmTimeout,
        };
        _conn = await factory.CreateConnectionAsync(_connectionName, ct);
        _ch = await _conn.CreateChannelAsync(
            new CreateChannelOptions(
                publisherConfirmationsEnabled: true,
                publisherConfirmationTrackingEnabled: true
            ),
            ct
        );
        if (_declareTopology)
            await RabbitTopology.DeclareAsync(_ch, _options, ct);
        _logger?.LogInformation(
            "Đã kết nối publisher RabbitMQ {Host}:{Port} ({Name}), publisher confirms bật.",
            _options.Host,
            _options.Port,
            _connectionName
        );
        return _ch;
    }

    private async Task ResetAsync()
    {
        var ch = _ch;
        var conn = _conn;
        _ch = null;
        _conn = null;
        try
        {
            if (ch is not null)
                await ch.DisposeAsync();
        }
        catch
        { /* kênh đã hỏng */
        }
        try
        {
            if (conn is not null)
                await conn.DisposeAsync();
        }
        catch
        { /* kết nối đã hỏng */
        }
    }

    public async ValueTask DisposeAsync()
    {
        await ResetAsync();
        _gate.Dispose();
    }
}
