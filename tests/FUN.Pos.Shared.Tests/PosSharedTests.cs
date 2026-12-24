using System.Net;
using System.Text;
using FUN.Pos.Shared;
using FUN.Pos.Shared.Models;
using Xunit;

namespace FUN.Pos.Tests;

public class PosApiClientTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        public string? LastBody { get; private set; }
        public string? ApiKeyHeader { get; private set; }
        private readonly string _response;

        public StubHandler(string response) => _response = response;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastBody = request.Content == null ? null : request.Content.ReadAsStringAsync().Result;
            ApiKeyHeader = request.Headers.TryGetValues("X-Pos-Api-Key", out var values)
                ? values.FirstOrDefault()
                : null;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_response, Encoding.UTF8, "application/json")
            });
        }
    }

    private static HttpClient CreateClient(StubHandler handler)
    {
        var client = new HttpClient(handler) { BaseAddress = new Uri("https://fun.test/") };
        client.DefaultRequestHeaders.Add("X-Pos-Api-Key", "fpk_test");
        return client;
    }

    [Fact]
    public async Task Identify_SendsCardNumberAndKeyHeader()
    {
        var handler = new StubHandler(
            "{\"isSuccess\":true,\"data\":{\"characterId\":\"c1\",\"characterName\":\"Hero\",\"balances\":[]}}");
        var client = new PosApiClient(CreateClient(handler));

        var result = await client.IdentifyAsync("2001234567893");

        Assert.NotNull(result);
        Assert.Equal("Hero", result!.CharacterName);
        Assert.Contains("2001234567893", handler.LastBody);
        Assert.Equal("fpk_test", handler.ApiKeyHeader);
    }

    [Fact]
    public async Task RegisterReceipt_MapsResponseAlreadyExists()
    {
        var handler = new StubHandler("{\"isSuccess\":true,\"data\":{\"purchaseId\":\"p1\",\"alreadyExists\":true}}");
        var client = new PosApiClient(CreateClient(handler));

        var result = await client.RegisterReceiptAsync(new PosReceiptRequest
        {
            TerminalCode = "T-1",
            CheckNumber = "42",
            TotalAmount = 750m,
            PosCardNumber = "2001234567893"
        });

        Assert.NotNull(result);
        Assert.True(result!.AlreadyExists);
        Assert.Contains("\"totalAmount\":750", handler.LastBody);
    }

    [Fact]
    public async Task Identify_ServerError_ReturnsNull()
    {
        var handler = new StubHandler("{\"isSuccess\":false,\"code\":1004,\"message\":\" forbidden\"}");
        var client = new PosApiClient(CreateClient(handler));

        var result = await client.IdentifyAsync("2001234567893");

        Assert.Null(result);
    }
}

public class FileOutboxTests
{
    [Fact]
    public async Task EnqueueThenDequeue_RemovesFileAfterSuccess()
    {
        var directory = Path.Combine(Path.GetTempPath(), "funpos-outbox-" + Guid.NewGuid().ToString("N"));
        var outbox = new FileOutbox(directory);
        outbox.Enqueue(new PosReceiptRequest { CheckNumber = "7", TotalAmount = 100m });

        var sent = await outbox.DequeueAsync<PosReceiptRequest>(receipt =>
            Task.FromResult(receipt.CheckNumber == "7"), CancellationToken.None);

        Assert.NotNull(sent);
        Assert.Empty(Directory.EnumerateFiles(directory));
    }

    [Fact]
    public async Task Dequeue_SendFailure_KeepsFileForRetry()
    {
        var directory = Path.Combine(Path.GetTempPath(), "funpos-outbox-" + Guid.NewGuid().ToString("N"));
        var outbox = new FileOutbox(directory);
        outbox.Enqueue(new PosReceiptRequest { CheckNumber = "9", TotalAmount = 50m });

        var first = await outbox.DequeueAsync<PosReceiptRequest>(_ => Task.FromResult(false), CancellationToken.None);
        var second = await outbox.DequeueAsync<PosReceiptRequest>(receipt =>
            Task.FromResult(receipt.CheckNumber == "9"), CancellationToken.None);

        Assert.Null(first);
        Assert.NotNull(second);
        Assert.Empty(Directory.EnumerateFiles(directory));
    }

    [Fact]
    public async Task Dequeue_CorruptedFile_SkipsAndContinues()
    {
        var directory = Path.Combine(Path.GetTempPath(), "funpos-outbox-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "broken.json"), "{not-json");
        var outbox = new FileOutbox(directory);
        outbox.Enqueue(new PosReceiptRequest { CheckNumber = "3", TotalAmount = 10m });

        var sent = await outbox.DequeueAsync<PosReceiptRequest>(receipt =>
            Task.FromResult(receipt.CheckNumber == "3"), CancellationToken.None);

        Assert.NotNull(sent);
        Assert.Empty(Directory.EnumerateFiles(directory));
    }
}
