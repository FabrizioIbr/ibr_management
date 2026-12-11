using Microsoft.Data.SqlClient;
using Xunit;

namespace Ibr.Tests;

/// <summary>Verifica el mecanismo SQL Server de exclusión usado por las capturas oficiales.</summary>
public sealed class IndicatorSqlServerConcurrencyTests
{
    [Fact]
    public async Task Mismo_recurso_de_captura_se_serializa_entre_transacciones()
    {
        var connectionString = Environment.GetEnvironmentVariable("IBR_INDICATOR_SQLSERVER_TEST")
            ?? Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")
            ?? "Server=localhost;Database=master;Integrated Security=True;Encrypt=False;TrustServerCertificate=True;Connect Timeout=15";

        var resource = $"Indicadores:concurrency-test:{Guid.NewGuid():N}";
        await using var firstConnection = new SqlConnection(connectionString);
        await using var secondConnection = new SqlConnection(connectionString);
        await firstConnection.OpenAsync();
        await secondConnection.OpenAsync();
        await using var firstTransaction = (SqlTransaction)await firstConnection.BeginTransactionAsync();
        await AcquireLockAsync(firstConnection, firstTransaction, resource);

        var waiter = Task.Run(async () =>
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            await using var transaction = (SqlTransaction)await secondConnection.BeginTransactionAsync();
            await AcquireLockAsync(secondConnection, transaction, resource);
            await transaction.CommitAsync();
            return timer.ElapsedMilliseconds;
        });

        await Task.Delay(300);
        await firstTransaction.CommitAsync();
        var waitMilliseconds = await waiter;
        Assert.True(waitMilliseconds >= 200, $"The second capture did not wait for the first ({waitMilliseconds} ms).");
    }

    private static async Task AcquireLockAsync(SqlConnection connection, SqlTransaction transaction, string resource)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DECLARE @result int; EXEC @result=sys.sp_getapplock @Resource=@resource,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000; SELECT @result;";
        command.Parameters.AddWithValue("@resource", resource);
        var result = Convert.ToInt32(await command.ExecuteScalarAsync());
        Assert.True(result >= 0, $"sp_getapplock returned {result}.");
    }
}
