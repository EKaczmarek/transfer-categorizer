using Serilog;
using Serilog.Formatting.Compact;

using Transfers.Application;
using Transfers.Infrastructure;

var builder = Host.CreateApplicationBuilder(args);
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
await builder.Build().RunAsync();