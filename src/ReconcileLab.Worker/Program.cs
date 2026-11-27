using ReconcileLab.Infrastructure;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddLab(builder.Configuration);
builder.Services.AddHostedService<Worker>();
await builder.Build().RunAsync();

sealed class Worker(IServiceScopeFactory scopes, ILogger<Worker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                if (!await scope.ServiceProvider.GetRequiredService<Reconciler>().RunOnce(stoppingToken)) await Task.Delay(300, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Worker cycle failed; durable lease will recover"); await Task.Delay(1000, stoppingToken); }
        }
    }
}
