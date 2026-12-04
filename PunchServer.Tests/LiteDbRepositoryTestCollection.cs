namespace PunchServer.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LiteDbRepositoryTestCollection
{
    public const string Name = "LiteDB repository tests";
}
