using System;
using System.Collections.Generic;

namespace FUN.Pos.Shared.Models;

public class PosIdentifyRequest
{
    public string CardNumber { get; set; } = string.Empty;
}

public class PosCharacterBalance
{
    public string CurrencyId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Symbol { get; set; } = string.Empty;
    public long Amount { get; set; }
}

public class PosIdentifyResponse
{
    public string CharacterId { get; set; } = string.Empty;
    public string CharacterName { get; set; } = string.Empty;
    public string? CharacterImageUrl { get; set; }
    public List<PosCharacterBalance> Balances { get; set; } = new List<PosCharacterBalance>();
}

public class PosReceiptItem
{
    public string Name { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public decimal Quantity { get; set; }
    public decimal? Discount { get; set; }
}

public class PosReceiptRequest
{
    public string TerminalCode { get; set; } = string.Empty;
    public string CheckNumber { get; set; } = string.Empty;
    public DateTime? CheckedAtUtc { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal? DiscountAmount { get; set; }
    public List<PosReceiptItem>? Items { get; set; }
    public string? PosCardNumber { get; set; }
    public bool IsVoid { get; set; }
}

public class PosReceiptResponse
{
    public string PurchaseId { get; set; } = string.Empty;
    public bool AlreadyExists { get; set; }
    public string? CharacterId { get; set; }
}

public class PosCouponTokenRequest
{
    public string Token { get; set; } = string.Empty;
}

public class ApiResponse<T>
{
    public bool IsSuccess { get; set; }
    public T? Data { get; set; }
    public int Code { get; set; }
    public string? Message { get; set; }
}

public class PosPaymentRequest
{
    public string TerminalCode { get; set; } = string.Empty;
    public string PaymentNumber { get; set; } = string.Empty;
    public string CharacterId { get; set; } = string.Empty;
    public string CurrencyId { get; set; } = string.Empty;
    public int Amount { get; set; }
}

public class PosPaymentResponse
{
    public string PaymentId { get; set; } = string.Empty;
    // 0 Reserved, 1 Committed, 2 Cancelled (как у сервера, enum сериализуется числом).
    public int Status { get; set; }
    public bool AlreadyExists { get; set; }
    public long BalanceAfter { get; set; }
}

public class PosPaymentActionRequest
{
    public string TerminalCode { get; set; } = string.Empty;
    public string PaymentNumber { get; set; } = string.Empty;
    public string? CheckNumber { get; set; }
}

public class PosPaymentActionResponse
{
    public string PaymentId { get; set; } = string.Empty;
    public int Status { get; set; }
    public long BalanceAfter { get; set; }
}
