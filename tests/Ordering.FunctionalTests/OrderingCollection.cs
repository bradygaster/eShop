namespace eShop.Ordering.FunctionalTests;

[CollectionDefinition(Name)]
public sealed class OrderingCollection : ICollectionFixture<OrderingApiFixture>
{
    public const string Name = "Ordering API";
}
