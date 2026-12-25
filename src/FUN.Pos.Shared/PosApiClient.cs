using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FUN.Pos.Shared.Models;

namespace FUN.Pos.Shared;

/// <summary>
/// Клиент POS-API FUN. Все методы идемпотентны со стороны сервера,
/// поэтому безопасно повторять запросы при сетевых сбоях.
/// </summary>
public class PosApiClient : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

    public PosApiClient(string baseUrl, string apiKey, TimeSpan timeout)
    {
        _httpClient = new HttpClient { BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"), Timeout = timeout };
        _httpClient.DefaultRequestHeaders.Add("X-Pos-Api-Key", apiKey);
        _ownsHttpClient = true;
    }

    public PosApiClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
        _ownsHttpClient = false;
    }

    public async Task<PosIdentifyResponse?> IdentifyAsync(string cardNumber, CancellationToken cancellationToken = default)
    {
        var response = await PostAsync<PosIdentifyRequest, PosIdentifyResponse>(
            "api/v1/pos/identify", new PosIdentifyRequest { CardNumber = cardNumber }, cancellationToken);
        return response?.Data;
    }

    public async Task<PosReceiptResponse?> RegisterReceiptAsync(PosReceiptRequest receipt, CancellationToken cancellationToken = default)
    {
        var response = await PostAsync<PosReceiptRequest, PosReceiptResponse>(
            "api/v1/pos/receipts", receipt, cancellationToken);
        return response?.Data;
    }

    public async Task<bool> InspectCouponAsync(string token, CancellationToken cancellationToken = default)
    {
        var response = await PostAsync<PosCouponTokenRequest, object>(
            "api/v1/pos/coupons/inspect", new PosCouponTokenRequest { Token = token }, cancellationToken);
        return response?.IsSuccess == true;
    }

    public async Task<bool> RedeemCouponAsync(string token, CancellationToken cancellationToken = default)
    {
        var response = await PostAsync<PosCouponTokenRequest, object>(
            "api/v1/pos/coupons/redeem", new PosCouponTokenRequest { Token = token }, cancellationToken);
        return response?.IsSuccess == true;
    }

    public async Task<PosPaymentResponse?> ReservePaymentAsync(PosPaymentRequest payment, CancellationToken cancellationToken = default)
    {
        var response = await PostAsync<PosPaymentRequest, PosPaymentResponse>(
            "api/v1/pos/payments/reserve", payment, cancellationToken);
        return response?.IsSuccess == true ? response.Data : null;
    }

    public async Task<PosPaymentActionResponse?> CommitPaymentAsync(PosPaymentActionRequest action, CancellationToken cancellationToken = default)
    {
        var response = await PostAsync<PosPaymentActionRequest, PosPaymentActionResponse>(
            "api/v1/pos/payments/commit", action, cancellationToken);
        return response?.IsSuccess == true ? response.Data : null;
    }

    public async Task<PosPaymentActionResponse?> CancelPaymentAsync(PosPaymentActionRequest action, CancellationToken cancellationToken = default)
    {
        var response = await PostAsync<PosPaymentActionRequest, PosPaymentActionResponse>(
            "api/v1/pos/payments/cancel", action, cancellationToken);
        return response?.IsSuccess == true ? response.Data : null;
    }

    private async Task<ApiResponse<TResponse>?> PostAsync<TRequest, TResponse>(
        string path, TRequest body, CancellationToken cancellationToken)
    {
        using var content = new StringContent(JsonSerializer.Serialize(body, JsonOptions), Encoding.UTF8, "application/json");
        using var response = await _httpClient.PostAsync(path, content, cancellationToken);
        var payload = await response.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }
        return JsonSerializer.Deserialize<ApiResponse<TResponse>>(payload, JsonOptions);
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
