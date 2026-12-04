using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace FiapX.Identity.Infrastructure.Messaging;

/// <summary>Reports the broker with the registered failure status (Degraded): the outbox still accepts writes without it.</summary>
internal sealed class RabbitMqHealthCheck(RabbitMqConnection connection) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var conn = await connection.GetAsync(cancellationToken).ConfigureAwait(false);
            return conn.IsOpen ? HealthCheckResult.Healthy() : new HealthCheckResult(context.Registration.FailureStatus, "Connection is closed.");
        }
#pragma warning disable CA1031 // A health check reports failures instead of throwing.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            return new HealthCheckResult(context.Registration.FailureStatus, "Cannot connect to RabbitMQ.", ex);
        }
    }
}
