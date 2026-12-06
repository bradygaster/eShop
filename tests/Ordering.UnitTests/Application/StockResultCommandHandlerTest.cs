using eShop.Ordering.Domain.AggregatesModel.OrderAggregate;
using eShop.Ordering.API.Application.Commands;

namespace eShop.Ordering.UnitTests.Application;

[TestClass]
public class StockResultCommandHandlerTest
{
    private readonly IOrderRepository _orderRepository = Substitute.For<IOrderRepository>();

    public StockResultCommandHandlerTest()
    {
        _orderRepository.UnitOfWork.SaveEntitiesAsync(Arg.Any<CancellationToken>()).Returns(true);
    }

    private static Order NewOrder(bool awaitingValidation)
    {
        var order = new Order("user", "name", new Address("street", "city", "state", "country", "zip"), "token");
        order.AddOrderItem(1, "item", 10, 0, null);
        if (awaitingValidation)
        {
            order.SetAwaitingValidationStatus();
        }

        return order;
    }

    [TestMethod]
    public async Task Confirmed_handler_locks_order_and_confirms_stock()
    {
        var order = NewOrder(awaitingValidation: true);
        _orderRepository.GetForUpdateAsync(7).Returns(order);

        var result = await new SetStockConfirmedOrderStatusCommandHandler(_orderRepository)
            .Handle(new SetStockConfirmedOrderStatusCommand(7), CancellationToken.None);

        Assert.IsTrue(result);
        Assert.AreEqual(OrderStatus.StockConfirmed, order.OrderStatus);
        await _orderRepository.Received(1).GetForUpdateAsync(7);
    }

    [TestMethod]
    public async Task Rejected_handler_locks_order_and_cancels()
    {
        var order = NewOrder(awaitingValidation: true);
        _orderRepository.GetForUpdateAsync(7).Returns(order);

        var result = await new SetStockRejectedOrderStatusCommandHandler(_orderRepository)
            .Handle(new SetStockRejectedOrderStatusCommand(7, [1]), CancellationToken.None);

        Assert.IsTrue(result);
        Assert.AreEqual(OrderStatus.Cancelled, order.OrderStatus);
    }

    [TestMethod]
    public async Task Handlers_return_false_without_saving_for_missing_order()
    {
        _orderRepository.GetForUpdateAsync(7).Returns((Order)null);

        Assert.IsFalse(await new SetStockConfirmedOrderStatusCommandHandler(_orderRepository)
            .Handle(new SetStockConfirmedOrderStatusCommand(7), CancellationToken.None));
        Assert.IsFalse(await new SetStockRejectedOrderStatusCommandHandler(_orderRepository)
            .Handle(new SetStockRejectedOrderStatusCommand(7, [1]), CancellationToken.None));
        await _orderRepository.UnitOfWork.DidNotReceive().SaveEntitiesAsync(Arg.Any<CancellationToken>());
    }

    [TestMethod]
    public async Task Duplicate_delivery_keeps_committed_status()
    {
        var order = NewOrder(awaitingValidation: true);
        order.SetStockConfirmedStatus();
        _orderRepository.GetForUpdateAsync(7).Returns(order);

        await new SetStockRejectedOrderStatusCommandHandler(_orderRepository)
            .Handle(new SetStockRejectedOrderStatusCommand(7, [1]), CancellationToken.None);

        Assert.AreEqual(OrderStatus.StockConfirmed, order.OrderStatus);
    }

    [TestMethod]
    public async Task Save_failure_propagates()
    {
        _orderRepository.GetForUpdateAsync(7).Returns(NewOrder(awaitingValidation: true));
        _orderRepository.UnitOfWork.SaveEntitiesAsync(Arg.Any<CancellationToken>()).Returns<bool>(_ => throw new InvalidOperationException("boom"));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            new SetStockConfirmedOrderStatusCommandHandler(_orderRepository)
                .Handle(new SetStockConfirmedOrderStatusCommand(7), CancellationToken.None));
    }
}
