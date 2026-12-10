using Microsoft.Data.SqlClient;

namespace ChapGiti.Api.Http;

internal static class MainDevelopmentDatabase
{
    internal static async Task Verify(string pinned)
    {
        if (Environment.MachineName.Equals("SRV3231192225", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("[DATABASE_CONFIG] The production machine cannot run local Development delivery.");
        await using var connection = new SqlConnection(pinned);
        await connection.OpenAsync();
        await using var probe = connection.CreateCommand();
        probe.CommandText = """
            SELECT CONVERT(nvarchar(128),SERVERPROPERTY('MachineName')),
                   CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),
                   CONVERT(int,SERVERPROPERTY('IsLocalDB')), DB_NAME(),
                   CONVERT(nvarchar(30),CONNECTIONPROPERTY('net_transport'))
            """;
        await using var result = await probe.ExecuteReaderAsync();
        if (!await result.ReadAsync() || !result.GetString(0).Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase) ||
            !result.IsDBNull(1) || result.IsDBNull(2) || result.GetInt32(2) != 0 ||
            result.GetString(3) != "ChapGiti" || result.GetString(4) != "Shared memory")
            throw new InvalidOperationException("[DATABASE_CONFIG] SQL Server did not confirm the local ChapGiti target over Shared Memory.");
    }

    // Validate before opening a connection, then bind the same local target to Shared Memory.
    internal static bool TryPin(string? connectionString, out string pinned)
    {
        pinned = "";
        try
        {
            var sql = new SqlConnectionStringBuilder(connectionString ?? "");
            var host = sql.DataSource;
            if (host.StartsWith("lpc:", StringComparison.OrdinalIgnoreCase)) host = host[4..];
            string[] localNames = [".", "(local)", "localhost", Environment.MachineName];
            if (!localNames.Contains(host, StringComparer.OrdinalIgnoreCase) || sql.InitialCatalog != "ChapGiti" ||
                sql.UserInstance || sql.AttachDBFilename.Length != 0 || sql.FailoverPartner.Length != 0)
                return false;
            sql.DataSource = "lpc:.";
            pinned = sql.ConnectionString;
            return true;
        }
        catch (Exception error) when (error is ArgumentException or FormatException or NotSupportedException)
        {
            return false;
        }
    }
}
