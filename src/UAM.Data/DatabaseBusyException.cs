namespace UAM.Data;

/// <summary>
/// Raised when SQLite stays locked after the retry budget because another
/// process or window is using the same database file. The message tells the
/// user what happened and that nothing was lost, so a retry is safe.
/// </summary>
public sealed class DatabaseBusyException : InvalidOperationException
{
    public DatabaseBusyException(string databasePath, Exception innerException)
        : base(
            $"UAM could not save to the database '{databasePath}' because " +
            "another UAM window or command is using it. Wait a moment and " +
            "try again. No data was lost.",
            innerException)
    {
        DatabasePath = databasePath;
    }

    public string DatabasePath { get; }
}
