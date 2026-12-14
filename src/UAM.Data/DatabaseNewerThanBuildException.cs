namespace UAM.Data;

/// <summary>
/// The database records a migration this build does not have, so a newer build
/// wrote it. Opening it could read a column meaning that changed, so the open
/// stops before any read or write.
/// </summary>
public sealed class DatabaseNewerThanBuildException : InvalidOperationException
{
    public DatabaseNewerThanBuildException(string message)
        : base(message)
    {
    }
}
