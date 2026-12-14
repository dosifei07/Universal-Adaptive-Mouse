using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace UAM.Data;

/// <summary>
/// Design-time entry point for <c>dotnet ef</c>. The tool needs to build a
/// context without starting the desktop app, so it gets a throwaway SQLite file
/// (or the path in <c>UAM_DESIGN_DB</c>) and no data services.
/// </summary>
public sealed class UamDbContextFactory : IDesignTimeDbContextFactory<UamDbContext>
{
    public UamDbContext CreateDbContext(string[] args)
    {
        var path = Environment.GetEnvironmentVariable("UAM_DESIGN_DB");

        if (string.IsNullOrWhiteSpace(path))
        {
            path = Path.Combine(Path.GetTempPath(), "uam-design", "uam.db");
        }

        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath
        }.ToString();

        return new UamDbContext(
            new DbContextOptionsBuilder<UamDbContext>()
                .UseSqlite(connectionString)
                .Options);
    }
}
