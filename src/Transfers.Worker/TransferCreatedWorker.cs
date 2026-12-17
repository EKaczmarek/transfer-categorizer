using System.Text.Json;

using RabbitMQ.Client;
using RabbitMQ.Client.Events;

using Transfers.Application;
using Transfers.Contracts;
using Transfers.Infrastructure.Messaging;
using Transfers.Infrastructure.Persistence;

public sealed class TransferCreatedConsumer(
    RabbitMqConnection connection,
    IServiceScopeFactory scopeFactory,
    ILogger<TransferCreatedConsumer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var conn = await connection.GetAsync(ct);
        await using var channel = await conn.CreateChannelAsync(cancellationToken: ct);
        await RabbitMqTopology.DeclareAsync(channel, ct);
        await channel.BasicQosAsync(0, 10, false, ct);

        var consumer = new AsyncEventingBasicConsumer(channel);

        consumer.ReceivedAsync += async (_, ea) =>
        {
            TransferCreated evt;
            try
            {
                evt = JsonSerializer.Deserialize<TransferCreated>(ea.Body.Span)
                      ?? throw new JsonException("Null payload");
            }
            catch (JsonException ex)
            {
                // błąd trwały: ponawianie nic nie da
                logger.LogError(ex, "Invalid message body, sending to DLQ");
                await channel.BasicNackAsync(ea.DeliveryTag, false, requeue: false, ct);
                return;
            }

            using var msgScope = logger.BeginScope(new Dictionary<string, object>
            {
                ["TransferId"] = evt.TransferId,
                ["MessageId"] = ea.BasicProperties.MessageId ?? "unknown"
            });

            logger.LogInformation("Categorizing transfer");

            try
            {
                var (category, isDuplicate) = await HandleAsync(evt, ct);

                if (isDuplicate)
                    logger.LogInformation(
                        "Duplicate message, already categorized as {Category}, skipping", category);
                else
                    logger.LogInformation("Transfer categorized as {Category}", category);

                await channel.BasicAckAsync(ea.DeliveryTag, false, ct);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to process message");
                await channel.BasicNackAsync(ea.DeliveryTag, false, requeue: false, ct);
            }
        };

        await channel.BasicConsumeAsync(
            RabbitMqTopology.CategorizerQueue, autoAck: false, consumer, ct);

        try
        {
            await Task.Delay(Timeout.Infinite, ct);   // czekaj do zamknięcia
        }
        catch (OperationCanceledException)
        {
            // normalne zamknięcie aplikacji
        }
    }

    private async Task<(string? Category, bool IsDuplicate)> HandleAsync(
        TransferCreated evt, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TransfersDbContext>();
        var categorizer = scope.ServiceProvider.GetRequiredService<ITransferCategorizer>();
        var outbox = scope.ServiceProvider.GetRequiredService<IOutbox>();

        var transfer = await db.Transfers.FindAsync([evt.TransferId], ct)
            ?? throw new InvalidOperationException($"Transfer {evt.TransferId} not found");

        if (transfer.Status == TransferStatus.Categorized)
            return (transfer.Category, IsDuplicate: true);

        transfer.MarkCategorized(categorizer.Categorize(transfer.Description));

        var messageId = Guid.NewGuid();
        outbox.Add(OutboxMessageTypes.TransferCategorized,
            new TransferCategorized(messageId, transfer.Id, transfer.Category!, DateTimeOffset.UtcNow),
            messageId);

        await db.SaveChangesAsync(ct);
        return (transfer.Category, IsDuplicate: false);
    }
}