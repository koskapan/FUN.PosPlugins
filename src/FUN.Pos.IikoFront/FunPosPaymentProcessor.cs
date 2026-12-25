using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FUN.Pos.Shared.Models;
using Resto.Front.Api;
using Resto.Front.Api.Data.Organization;
using Resto.Front.Api.Data.Orders;
using Resto.Front.Api.Data.Payments;
using Resto.Front.Api.Data.Security;
using Resto.Front.Api.UI;

namespace FUN.Pos.IikoFront;

/// <summary>
/// Платёжная система «FUN баланс»: оплата заказа валютой заведения с баланса персонажа.
/// К заказу карта привязывается кнопкой «FUN карта»; здесь деньги резервируются и
/// подтверждаются (commit с номером чека — для возврата при сторно).
/// </summary>
public sealed class FunPosPaymentProcessor : IPaymentProcessor
{
    private readonly FunPosService _service;
    private readonly Func<IOrder, string?> _resolveCardNumber;

    public FunPosPaymentProcessor(FunPosService service, Func<IOrder, string?> resolveCardNumber)
    {
        _service = service;
        _resolveCardNumber = resolveCardNumber;
    }

    public string PaymentSystemKey => "FUN";
    public string PaymentSystemName => "FUN баланс";

    public void CollectData(Guid orderId, Guid paymentTypeId, IUser cashier, IReceiptPrinter printer,
        IViewManager viewManager, IPaymentDataContext paymentDataContext)
    {
        // Данные собираются кнопкой «FUN карта» на экране заказа — здесь ничего не спрашиваем.
    }

    public void Pay(decimal sum, IOrder order, IPaymentItem paymentItem, Guid paymentTypeId,
        IPointOfSale pointOfSale, IUser cashier, IOperationService operationService,
        IReceiptPrinter printer, IViewManager viewManager, IPaymentDataContext paymentDataContext)
    {
        ExecutePayment(sum, order, paymentItem, viewManager, commit: true);
    }

    public void PaySilently(decimal sum, IOrder order, IPaymentItem paymentItem, Guid paymentTypeId,
        IPointOfSale pointOfSale, IUser cashier, IReceiptPrinter printer, IPaymentDataContext paymentDataContext)
    {
        ExecutePayment(sum, order, paymentItem, null, commit: true);
    }

    public bool CanPaySilently(decimal sum, Guid? orderId, Guid paymentTypeId, IPaymentDataContext paymentDataContext) => true;

    public void EmergencyCancelPayment(decimal sum, Guid? orderId, Guid paymentTransactionId, Guid paymentTypeId,
        IPointOfSale pointOfSale, IUser cashier, IReceiptPrinter printer,
        IViewManager viewManager, IPaymentDataContext paymentDataContext)
    {
        CancelAsync(paymentTransactionId).GetAwaiter().GetResult();
    }

    public void EmergencyCancelPaymentSilently(decimal sum, Guid? orderId, Guid paymentTransactionId, Guid paymentTypeId,
        IPointOfSale pointOfSale, IUser cashier, IReceiptPrinter printer, IPaymentDataContext paymentDataContext)
    {
        CancelAsync(paymentTransactionId).GetAwaiter().GetResult();
    }

    public void ReturnPayment(decimal sum, Guid? orderId, Guid paymentTransactionId, Guid paymentTypeId,
        IPointOfSale pointOfSale, IUser cashier, IReceiptPrinter printer,
        IViewManager viewManager, IPaymentDataContext paymentDataContext)
    {
        // Возврат = сторно: деньги вернёт поток чеков (IsVoid), но для надёжности
        // отменяем и здесь — операция идемпотентна.
        CancelAsync(paymentTransactionId).GetAwaiter().GetResult();
    }

    public void ReturnPaymentSilently(decimal sum, Guid? orderId, Guid paymentTransactionId, Guid paymentTypeId,
        IPointOfSale pointOfSale, IUser cashier, IReceiptPrinter printer, IPaymentDataContext paymentDataContext)
    {
        CancelAsync(paymentTransactionId).GetAwaiter().GetResult();
    }

    public void ReturnPaymentWithoutOrder(decimal sum, Guid? orderId, Guid paymentTransactionId,
        IPointOfSale pointOfSale, IUser cashier, IReceiptPrinter printer, IViewManager viewManager)
    {
        CancelAsync(paymentTransactionId).GetAwaiter().GetResult();
    }

    public void OnPaymentAdded(IOrder order, IPaymentItem paymentItem, IUser cashier,
        IOperationService operationService, IReceiptPrinter printer,
        IViewManager viewManager, IPaymentDataContext paymentDataContext)
    {
    }

    public bool OnPreliminaryPaymentEditing(IOrder order, IPaymentItem paymentItem, IUser cashier,
        IOperationService operationService, IReceiptPrinter printer,
        IViewManager viewManager, IPaymentDataContext paymentDataContext) => true;

    public void OnPaymentDeleting(IOrder order, IPaymentItem paymentItem, IUser cashier,
        IOperationService operationService, IReceiptPrinter printer,
        IViewManager viewManager, IPaymentDataContext paymentDataContext)
    {
        CancelAsync(paymentItem.Id).GetAwaiter().GetResult();
    }

    private void ExecutePayment(decimal sum, IOrder order, IPaymentItem paymentItem,
        IViewManager viewManager, bool commit)
    {
        var cardNumber = _resolveCardNumber(order);
        if (cardNumber == null)
        {
            viewManager?.ShowErrorPopup("FUN: к заказу не привязана карта (кнопка «FUN карта»)", "FUN");
            throw new InvalidOperationException("FUN: к заказу не привязана карта");
        }

        var identify = _service.IdentifyForPaymentAsync(cardNumber).GetAwaiter().GetResult();
        if (identify?.Balances == null || identify.Balances.Count == 0)
        {
            viewManager?.ShowErrorPopup("FUN: у гостя нет валюты этого заведения", "FUN");
            throw new InvalidOperationException("FUN: нет валюты заведения");
        }

        var amount = (int)Math.Round(sum, MidpointRounding.AwayFromZero);
        var currency = identify.Balances.First();
        var reserved = _service.ReservePaymentAsync(new PosPaymentRequest
        {
            CharacterId = identify.CharacterId,
            CurrencyId = currency.CurrencyId,
            Amount = amount,
            PaymentNumber = paymentItem.Id.ToString("N")
        }).GetAwaiter().GetResult();

        if (reserved == null)
        {
            viewManager?.ShowErrorPopup("FUN: недостаточно средств на балансе", "FUN");
            throw new InvalidOperationException("FUN: недостаточно средств");
        }

        if (commit)
        {
            _service.CommitPaymentAsync(new PosPaymentActionRequest
            {
                PaymentNumber = paymentItem.Id.ToString("N"),
                CheckNumber = order.Number.ToString()
            }).GetAwaiter().GetResult();
        }
    }

    private Task CancelAsync(Guid paymentItemId) =>
        _service.CancelPaymentAsync(new PosPaymentActionRequest
        {
            PaymentNumber = paymentItemId.ToString("N")
        });
}
