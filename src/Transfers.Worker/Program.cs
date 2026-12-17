using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Serilog;
using Serilog.Formatting.Compact;

using Transfers.Application;
using Transfers.Infrastructure;
using Transfers.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);          // było: Host.CreateApplicationBuilder
var cs = builder.Configuration.GetConnectionString("Default")!;

builder.Services.AddInfrastructure(cs);
builder.Services.AddMessaging(builder.Configuration);
builder.Services.AddSingleton<ITransferCategorizer, RuleBasedCategorizer>();
builder.Services.AddHostedService<OutboxDispatcher>();
builder.Services.AddHostedService<TransferCreatedConsumer>();

builder.Services.AddSerilog((services, lc) =>
{
    lc.MinimumLevel.Information()
      .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
      .Enrich.FromLogContext()
      .Enrich.WithProperty("Service", "Transfers.Worker");

    if (builder.Environment.IsDevelopment())
        lc.WriteTo.Console(outputTemplate:
            "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj} {Properties:j}{NewLine}{Exception}");
    else
        lc.WriteTo.Console(new RenderedCompactJsonFormatter());
});

builder.Services.AddHealthChecks()
    .AddCheck("self", () => HealthCheckResult.Healthy(), tags: ["live"])
    .AddDbContextCheck<TransfersDbContext>("postgres", tags: ["ready"])
    .AddCheck<RabbitMqHealthCheck>("rabbitmq", tags: ["ready"]);

var app = builder.Build();                                  // było: builder.Build().RunAsync()

app.MapHealthChecks("/health/live",  new HealthCheckOptions { Predicate = r => r.Tags.Contains("live") });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = r => r.Tags.Contains("ready") });

await app.RunAsync();