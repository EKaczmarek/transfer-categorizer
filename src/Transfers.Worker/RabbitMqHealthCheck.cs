using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using Transfers.Infrastructure.Messaging;

public sealed class RabbitMqHealthCheck(IOptions<RabbitMqOptions> options) : IHealthCheck   // DOSTOSUJ: nazwa klasy opcji
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken ct = default)
    {
        var o = options.Value;
        var factory = new ConnectionFactory
        {
            HostName = o.Host,            // DOSTOSUJ: nazwy właściwości z Twojej klasy opcji
            Port = o.Port,
            UserName = o.User,
            Password = o.Password,
        };

        // twardy limit: sonda nie może wisieć dłużej niż Kubernetes/compose czeka
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(3));

        try
        {
            await using var conn = await factory.CreateConnectionAsync(cts.Token);
            return HealthCheckResult.Healthy();
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("RabbitMQ unreachable", ex);
        }
    }
}