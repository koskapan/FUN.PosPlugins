using System;
using System.Threading;
using System.Threading.Tasks;
using FUN.Pos.Shared;
using FUN.Pos.Shared.Models;

namespace FUN.Pos.IikoFront;

/// <summary>
/// Ядро плагина: вся работа с FUN API. Не зависит от iikoFront API —
/// тонкий адаптер (FunPosIikoPlugin) подписывает события кассы и вызывает этот сервис.
/// </summary>
public class FunPosService : IDisposable
{
    private readonly PluginSettings _settings;
    private readonly PosApiClient _client;
    private readonly FileOutbox _outbox;
    private readonly CancellationTokenSource _stop = new CancellationTokenSource();
    private readonly Task _retryLoop;

    public FunPosService(PluginSettings settings)
    {
        _settings = settings;
        _client = new PosApiClient(settings.BaseUrl, settings.ApiKey, TimeSpan.FromSeconds(settings.TimeoutSeconds));
        _outbox = new FileOutbox(settings.OutboxDirectory);
        _retryLoop = Task.Run(RetryLoopAsync);
    }

    /// <summary>Идентификация гостя по QR/номеру карты. null — карта не найдена или FUN недоступен.</summary>
    public async Task<PosIdentifyResponse?> IdentifyAsync(string scannedText)
    {
        var cardNumber = NormalizeCardNumber(scannedText);
        if (cardNumber == null)
        {
            return null;
        }

        try
        {
            return await _client.IdentifyAsync(cardNumber, _stop.Token);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Отправка закрытого чека. При недоступности FUN кладёт чек в outbox —
    /// retry-цикл доставит его позже (сервер идемпотентен по номеру чека).
    /// </summary>
    public async Task SendReceiptAsync(PosReceiptRequest receipt)
    {
        receipt.TerminalCode = _settings.TerminalCode;
        try
        {
            var response = await _client.RegisterReceiptAsync(receipt, _stop.Token);
            if (response != null)
            {
                return;
            }
        }
        catch (Exception)
        {
            // FUN недоступен — падаем в outbox ниже.
        }

        _outbox.Enqueue(receipt);
    }

    public async Task<bool> RedeemCouponAsync(string token)
    {
        try
        {
            return await _client.RedeemCouponAsync(token, _stop.Token);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Identify для платёжного процессора: возвращает CharacterId и балансы (валюты места).</summary>
    public async Task<PosIdentifyResponse?> IdentifyForPaymentAsync(string scannedText)
    {
        var cardNumber = NormalizeCardNumber(scannedText);
        if (cardNumber == null)
        {
            return null;
        }

        try
        {
            return await _client.IdentifyAsync(cardNumber, _stop.Token);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public async Task<PosPaymentResponse?> ReservePaymentAsync(PosPaymentRequest payment)
    {
        payment.TerminalCode = _settings.TerminalCode;
        try
        {
            return await _client.ReservePaymentAsync(payment, _stop.Token);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public async Task<PosPaymentActionResponse?> CommitPaymentAsync(PosPaymentActionRequest action)
    {
        action.TerminalCode = _settings.TerminalCode;
        try
        {
            return await _client.CommitPaymentAsync(action, _stop.Token);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public async Task<PosPaymentActionResponse?> CancelPaymentAsync(PosPaymentActionRequest action)
    {
        action.TerminalCode = _settings.TerminalCode;
        try
        {
            return await _client.CancelPaymentAsync(action, _stop.Token);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Сканированные строки вида "FUN2001234567893" (QR карты) или голый номер карты.
    /// </summary>
    public static string? NormalizeCardNumber(string scannedText)
    {
        if (string.IsNullOrWhiteSpace(scannedText))
        {
            return null;
        }

        var text = scannedText.Trim();
        if (text.StartsWith("FUN", StringComparison.OrdinalIgnoreCase))
        {
            text = text.Substring(3);
        }

        if (text.Length < 8 || text.Length > 19)
        {
            return null;
        }

        foreach (var c in text)
        {
            if (!char.IsDigit(c))
            {
                return null;
            }
        }

        return text;
    }

    private async Task RetryLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await _outbox.DequeueAsync<PosReceiptRequest>(async receipt =>
                {
                    try
                    {
                        return await _client.RegisterReceiptAsync(receipt, _stop.Token) != null;
                    }
                    catch (Exception)
                    {
                        return false;
                    }
                }, _stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception)
            {
                // Не падаем никогда — плагин не должен ронять кассу.
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), _stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try
        {
            _retryLoop.Wait(TimeSpan.FromSeconds(2));
        }
        catch (Exception)
        {
            // Игнорируем остановку retry-цикла.
        }
        _client.Dispose();
        _stop.Dispose();
    }
}
