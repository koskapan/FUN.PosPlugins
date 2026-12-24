using System;
using FUN.Pos.Shared.Models;
using Resto.Front.Api.Data.Orders;

namespace FUN.Pos.IikoFront;

public static class OrderReceiptMapper
{
    public static PosReceiptRequest Map(IOrder order, string? posCardNumber)
    {
        // Состав чека не передаём (нужен только для будущей антифрод-аналитики):
        // суммы и номера чека достаточно для начисления наград.
        return new PosReceiptRequest
        {
            CheckNumber = !string.IsNullOrWhiteSpace(order.ExternalNumber)
                ? order.ExternalNumber
                : order.Number.ToString(),
            CheckedAtUtc = order.CloseTime ?? order.BillTime ?? DateTime.UtcNow,
            TotalAmount = order.ResultSum,
            DiscountAmount = order.FullSum > order.ResultSum ? order.FullSum - order.ResultSum : null,
            PosCardNumber = posCardNumber,
            IsVoid = order.StornedOrderId != null
        };
    }
}
