using System.Threading;

using System.Text.Json;
using eShop.IntegrationEventLogEF;
using eShop.IntegrationEventLogEF.Services;
using eShop.Ordering.API.Application.Commands;
using eShop.Ordering.API.Application.IntegrationEvents.Events;
using eShop.Ordering.Domain.AggregatesModel.BuyerAggregate;
using eShop.Ordering.Domain.AggregatesModel.OrderAggregate;
using eShop.Ordering.Domain.Seedwork;
using eShop.Ordering.Infrastructure;
using MediatR;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Hosting;
using Npgsql;
using RabbitMQ.Client;

namespace eShop.Ordering.FunctionalTests;

[Collection(OrderingCollection.Name)]
public sealed class StockResultTests
{
    private const string ConfirmedEventType = nameof(OrderStatusChangedToStockConfirmedIntegrationEvent);

    private readonly OrderingApiFixture _fixture;

    public StockResultTests(OrderingApiFixture fixture)
    {
        _fixture = fixture;
        _ = fixture.Services; // Starts the host.
    }

    [Fact]
    public async Task ExplicitEventAssemblyDeserializesOrderingOutboxEvents()
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<OrderingContext>();
        var log = scope.ServiceProvider.GetRequiredService<IIntegrationEventLogService>();
        var @event = new OrderStatusChangedToStockConfirmedIntegrationEvent(1, OrderStatus.StockConfirmed, "name", "identity");

        List<IntegrationEventLogEntry> pending = [];
        await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await context.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
            await log.SaveEventAsync(@event, transaction);
            pending = (await log.RetrieveEventLogsPendingToPublishAsync(transaction.TransactionId)).ToList();
            await transaction.RollbackAsync(TestContext.Current.CancellationToken);
        });

        var entry = Assert.Single(pending);
        var deserialized = Assert.IsType<OrderStatusChangedToStockConfirmedIntegrationEvent>(entry.IntegrationEvent);
        Assert.Equal(@event.Id, deserialized.Id);
        Assert.Equal("identity", deserialized.BuyerIdentityGuid);
    }

    [Fact]
    public async Task UnknownOutboxEventTypeFailsVisibly()
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<OrderingContext>();
        var log = new IntegrationEventLogService<OrderingContext>(context, typeof(Order).Assembly);
        var @event = new OrderStatusChangedToStockConfirmedIntegrationEvent(1, OrderStatus.StockConfirmed, "name", "identity");

        await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await context.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
            await log.SaveEventAsync(@event, transaction);
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                (await log.RetrieveEventLogsPendingToPublishAsync(transaction.TransactionId)).ToList());
            await transaction.RollbackAsync(TestContext.Current.CancellationToken);
        });
    }

    [Fact]
    public async Task OutboxTableKeepsExistingSchema()
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<OrderingContext>();
        var columns = await context.Database
            .SqlQuery<string>($"SELECT column_name AS \"Value\" FROM information_schema.columns WHERE table_schema = 'ordering' AND table_name = 'IntegrationEventLog'")
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            ["Content", "CreationTime", "EventId", "EventTypeName", "State", "TimesSent", "TransactionId"],
            columns.Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void FixtureOwnsEventBusConnection()
    {
        var connection = _fixture.Services.GetRequiredService<IConnection>();
        var owned = new Uri(_fixture.RabbitMqConnectionString);

        Assert.Equal(owned.Port, connection.Endpoint.Port);
        Assert.Equal(_fixture.QueueName, _fixture.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<eShop.EventBusRabbitMQ.EventBusOptions>>().Value.SubscriptionClientName);
    }

    [Fact]
    public async Task DuplicateConfirmationsCommitOneTransitionAndOneEvent()
    {
        var orderId = await SeedOrderAsync(OrderStatus.AwaitingValidation);

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => SendAsync(new SetStockConfirmedOrderStatusCommand(orderId))));

        Assert.All(results, Assert.True);
        Assert.Equal(OrderStatus.StockConfirmed, await GetStatusAsync(orderId));
        Assert.Equal(1, await CountConfirmedEventsAsync(orderId));

        // Redelivery from a fresh scope after the commit is a no-op.
        Assert.True(await SendAsync(new SetStockConfirmedOrderStatusCommand(orderId)));
        Assert.Equal(1, await CountConfirmedEventsAsync(orderId));
    }

    [Fact]
    public async Task MixedOutcomesCommitOneTransition()
    {
        var orderId = await SeedOrderAsync(OrderStatus.AwaitingValidation);

        var commands = Enumerable.Range(0, 3).SelectMany(_ => new IRequest<bool>[]
        {
            new SetStockConfirmedOrderStatusCommand(orderId),
            new SetStockRejectedOrderStatusCommand(orderId, [1])
        });
        await Task.WhenAll(commands.Select(SendAsync));

        var status = await GetStatusAsync(orderId);
        var events = await CountConfirmedEventsAsync(orderId);
        if (status == OrderStatus.StockConfirmed)
        {
            Assert.Equal(1, events);
        }
        else
        {
            Assert.Equal(OrderStatus.Cancelled, status);
            Assert.Equal(0, events);
        }
    }

    [Fact]
    public async Task RejectionWinnerCreatesNoStockEvent()
    {
        var orderId = await SeedOrderAsync(OrderStatus.AwaitingValidation);

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => SendAsync(new SetStockRejectedOrderStatusCommand(orderId, [1]))));
        await SendAsync(new SetStockConfirmedOrderStatusCommand(orderId));

        Assert.Equal(OrderStatus.Cancelled, await GetStatusAsync(orderId));
        Assert.Equal(0, await CountConfirmedEventsAsync(orderId));
    }

    [Fact]
    public async Task MissingOrderReturnsFalseThenLaterDeliverySucceeds()
    {
        var orderId = 900_000_000 + Random.Shared.Next(1_000_000);

        Assert.False(await SendAsync(new SetStockConfirmedOrderStatusCommand(orderId)));
        Assert.Equal(0, await CountConfirmedEventsAsync(orderId));

        await SeedOrderAsync(OrderStatus.AwaitingValidation, orderId);

        Assert.True(await SendAsync(new SetStockConfirmedOrderStatusCommand(orderId)));
        Assert.Equal(OrderStatus.StockConfirmed, await GetStatusAsync(orderId));
        Assert.Equal(1, await CountConfirmedEventsAsync(orderId));
    }

    [Fact]
    public async Task RetryableFailureDuringHandlerWorkLeavesAtomicState()
    {
        var orderId = await SeedOrderAsync(OrderStatus.AwaitingValidation);
        var faults = _fixture.Services.GetRequiredService<StockFaults>();
        faults.FailNextOutboxInsert();

        Assert.True(await SendAsync(new SetStockConfirmedOrderStatusCommand(orderId)));

        Assert.True(faults.Triggered);
        Assert.Equal(OrderStatus.StockConfirmed, await GetStatusAsync(orderId));
        Assert.Equal(1, await CountConfirmedEventsAsync(orderId));
    }

    [Fact]
    public async Task RetryableFailureBeforeCommitLeavesAtomicState()
    {
        var orderId = await SeedOrderAsync(OrderStatus.AwaitingValidation);
        var faults = _fixture.Services.GetRequiredService<StockFaults>();
        faults.FailNextCommit();

        Assert.True(await SendAsync(new SetStockConfirmedOrderStatusCommand(orderId)));

        Assert.True(faults.Triggered);
        Assert.Equal(OrderStatus.StockConfirmed, await GetStatusAsync(orderId));
        Assert.Equal(1, await CountConfirmedEventsAsync(orderId));
    }

    private async Task<bool> SendAsync(IRequest<bool> command)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMediator>().Send(command, TestContext.Current.CancellationToken);
    }

    private async Task<int> SeedOrderAsync(OrderStatus status, int? id = null)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<OrderingContext>();
        var buyer = new Buyer(Guid.NewGuid().ToString(), "stock-test");
        context.Buyers.Add(buyer);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var order = new Order("user", "stock-test", new Address("street", "city", "state", "country", "zip"), "token", buyer.Id);
        order.AddOrderItem(1, "item", 10, 0, null);
        if (id is int explicitId)
        {
            typeof(Entity).GetProperty(nameof(Entity.Id))!.SetValue(order, explicitId);
        }
        if (status == OrderStatus.AwaitingValidation)
        {
            order.SetAwaitingValidationStatus();
        }

        context.Orders.Add(order);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        return order.Id;
    }

    private async Task<OrderStatus> GetStatusAsync(int orderId)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<OrderingContext>();
        return await context.Orders.AsNoTracking().Where(o => o.Id == orderId).Select(o => o.OrderStatus).SingleAsync(TestContext.Current.CancellationToken);
    }

    private async Task<int> CountConfirmedEventsAsync(int orderId)
    {
        await using var scope = _fixture.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<OrderingContext>();
        var contents = await context.Set<IntegrationEventLogEntry>()
            .AsNoTracking()
            .Where(e => e.EventTypeName.EndsWith(ConfirmedEventType))
            .Select(e => e.Content)
            .ToListAsync(TestContext.Current.CancellationToken);
        return contents.Count(c => JsonDocument.Parse(c).RootElement.GetProperty("OrderId").GetInt32() == orderId);
    }
}
