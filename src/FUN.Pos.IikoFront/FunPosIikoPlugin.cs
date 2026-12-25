using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Resto.Front.Api;
using Resto.Front.Api.Data.Orders;
using Resto.Front.Api.Data.View;

namespace FUN.Pos.IikoFront;

/// <summary>
/// Плагин iikoFront для FUN: идентификация гостя по карте, автоматическая отправка
/// закрытых чеков, погашение купонов.
///
/// Точки входа:
///  - кнопка «FUN карта» на экране редактирования заказа — скан QR/ввод номера, балансы на экране;
///  - кнопка «FUN купон» в меню плагинов — погашение QR купона;
///  - фоновый цикл ревизий заказов — отправка закрытых на этом терминале чеков в FUN.
/// </summary>
public sealed class FunPosIikoPlugin : IFrontPlugin
{
    private readonly FunPosService _service;
    private readonly CancellationTokenSource _stop = new CancellationTokenSource();
    private readonly Task _pollLoop;
    private readonly ConcurrentDictionary<Guid, string> _orderCards = new ConcurrentDictionary<Guid, string>();
    private readonly ConcurrentDictionary<Guid, byte> _sentOrders = new ConcurrentDictionary<Guid, byte>();
    private readonly ConcurrentStack<IDisposable> _subscriptions = new ConcurrentStack<IDisposable>();

    public FunPosIikoPlugin()
    {
        var settings = PluginSettings.Load();
        _service = new FunPosService(settings);

        _subscriptions.Push(PluginContext.Operations.AddButtonToOrderEditScreen(
            "FUN карта", OnAttachCardButton));
        _subscriptions.Push(PluginContext.Operations.AddButtonToPluginsMenu(
            "FUN купон", OnRedeemCouponButton));
        _subscriptions.Push(PluginContext.Operations.RegisterPaymentSystem(
            new FunPosPaymentProcessor(_service, order =>
                _orderCards.TryGetValue(order.Id, out var card) ? card : null),
            true,
            Resto.Front.Api.Data.Payments.FiscalPaymentTypeGroup.NonCash));

        _pollLoop = Task.Run(PollClosedOrdersLoopAsync);
        PluginContext.Log.Info("FUN.Pos.IikoFront: плагин инициализирован");
    }

    private static string ReadScannedText(IInputDialogResult result)
    {
        if (result is BarcodeInputDialogResult barcode && !string.IsNullOrWhiteSpace(barcode.Barcode))
        {
            return barcode.Barcode;
        }
        if (result is StringInputDialogResult text && !string.IsNullOrWhiteSpace(text.Result))
        {
            return text.Result;
        }
        return string.Empty;
    }

    private void OnAttachCardButton((IOrder order, IOperationService operations, Resto.Front.Api.UI.IViewManager viewManager) context)
    {
        var input = context.viewManager.ShowInputDialog(
            "FUN: карта гостя", InputDialogTypes.Card, null,
            "Сканируйте QR карты заведения или введите номер", "FUN");
        var cardNumber = FunPosService.NormalizeCardNumber(ReadScannedText(input));
        if (cardNumber == null)
        {
            return;
        }

        var identify = Task.Run(() => _service.IdentifyAsync(cardNumber)).Result;
        if (identify == null)
        {
            context.viewManager.ShowErrorPopup("FUN: карта не найдена", "FUN");
            return;
        }

        _orderCards[context.order.Id] = cardNumber;
        var balances = identify.Balances == null || identify.Balances.Count == 0
            ? "балансов нет"
            : string.Join(", ", identify.Balances.Select(b => $"{b.Name}: {b.Amount}"));
        context.viewManager.ShowOkPopup(
            $"{identify.CharacterName}\n{balances}", "FUN: гость привязан к заказу", "OK");
    }

    private void OnRedeemCouponButton((Resto.Front.Api.UI.IViewManager viewManager, IReceiptPrinter printer) context)
    {
        var input = context.viewManager.ShowInputDialog(
            "FUN: купон", InputDialogTypes.Card, null,
            "Сканируйте QR купона", "coupon_");
        var token = ReadScannedText(input).Trim();
        if (string.IsNullOrEmpty(token))
        {
            return;
        }

        var ok = Task.Run(() => _service.RedeemCouponAsync(token)).Result;
        if (ok)
        {
            context.viewManager.ShowOkPopup("Купон погашен", "FUN", "OK");
        }
        else
        {
            context.viewManager.ShowErrorPopup("FUN: купон недействителен или уже погашен", "FUN");
        }
    }

    private async Task PollClosedOrdersLoopAsync()
    {
        var revision = LoadLastRevision();
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                revision = await PollOnceAsync(revision);
                SaveLastRevision(revision);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                // Касса не должна падать из-за плагина: логируем и живём дальше.
                PluginContext.Log.Error($"FUN.Pos.IikoFront: ошибка цикла чеков: {ex.Message}");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(3), _stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task<int> PollOnceAsync(int revision)
    {
        var hostTerminalId = PluginContext.Operations.GetHostTerminal().Id;
        var changed = PluginContext.Operations.GetChangedOrders(revision, excludeDeliveryOrders: false);

        foreach (var changedOrder in changed.Entities)
        {
            var order = changedOrder.Entity;
            if (_sentOrders.ContainsKey(order.Id))
            {
                continue;
            }

            // Отправляем только заказы, закрытые на этом терминале — иначе каждый
            // терминал сети продублировал бы чек (идемпотентность сервера — по терминалу).
            if (order.Status != OrderStatus.Closed || order.LastChangedTerminalId != hostTerminalId)
            {
                continue;
            }

            _orderCards.TryRemove(order.Id, out var cardNumber);
            _sentOrders[order.Id] = 1;

            var receipt = OrderReceiptMapper.Map(order, cardNumber);
            await _service.SendReceiptAsync(receipt);
        }

        return changed.RevisionTo;
    }

    private string RevisionFilePath => Path.Combine(
        Path.GetDirectoryName(_service.GetType().Assembly.Location) ?? ".", "fun-pos-last-revision.txt");

    private int LoadLastRevision()
    {
        try
        {
            return int.Parse(File.ReadAllText(RevisionFilePath));
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private void SaveLastRevision(int revision)
    {
        try
        {
            File.WriteAllText(RevisionFilePath, revision.ToString());
        }
        catch (Exception)
        {
            // Потеря файла не роняет кассу: сервер идемпотентен по номеру чека на терминале.
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try
        {
            _pollLoop.Wait(TimeSpan.FromSeconds(3));
        }
        catch (Exception)
        {
            // Игнорируем остановку цикла.
        }

        foreach (var subscription in _subscriptions)
        {
            try
            {
                subscription.Dispose();
            }
            catch (Exception)
            {
                // Игнорируем ошибки отписки.
            }
        }

        _service.Dispose();
        _stop.Dispose();
    }
}
