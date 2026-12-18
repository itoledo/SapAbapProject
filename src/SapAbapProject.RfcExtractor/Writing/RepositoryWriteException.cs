namespace SapAbapProject.RfcExtractor.Writing;

/// <summary>
/// A repository write was refused or failed with a reason the agent can act on
/// (helper return code, missing helper, object in a non-local package, failed
/// rollback). <see cref="IsNotFound"/> marks "object does not exist" failures.
/// </summary>
public sealed class RepositoryWriteException : Exception
{
    public RepositoryWriteException(string message, bool isNotFound = false, Exception? innerException = null)
        : base(message, innerException)
    {
        IsNotFound = isNotFound;
    }

    public bool IsNotFound { get; }
}
