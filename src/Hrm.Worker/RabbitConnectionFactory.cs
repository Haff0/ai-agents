using Hrm.Infrastructure.Messaging;
using RabbitMQ.Client;

public sealed class RabbitConnectionFactory
{
    /// <param name="dispatchConcurrency">Số callback consumer chạy đồng thời trên một kênh (= <c>Worker:MaxConcurrentRuns</c>).</param>
    public Task<IConnection> CreateConnectionAsync(
        RabbitOptions options,
        int dispatchConcurrency,
        CancellationToken ct = default
    )
    {
        var factory = new ConnectionFactory
        {
            HostName = options.Host,
            Port = options.Port,
            UserName = options.User,
            Password = options.Pass,
            VirtualHost = options.VHost,
            ConsumerDispatchConcurrency = (ushort)
                Math.Clamp(dispatchConcurrency, 1, ushort.MaxValue),
        };

        return factory.CreateConnectionAsync("hrm-worker", ct);
    }
}
