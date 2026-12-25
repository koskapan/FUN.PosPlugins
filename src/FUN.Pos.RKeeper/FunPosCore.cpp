#include "FunPosCore.h"

#include <winhttp.h>
#include <sstream>
#include <fstream>
#include <chrono>
#include <ctime>
#include <cstdio>

#pragma comment(lib, "winhttp.lib")

namespace funpos
{

std::string Utf8FromWide(const std::wstring& wide)
{
    if (wide.empty()) return std::string();
    int size = WideCharToMultiByte(CP_UTF8, 0, wide.c_str(), -1, nullptr, 0, nullptr, nullptr);
    std::string result(size - 1, 0);
    WideCharToMultiByte(CP_UTF8, 0, wide.c_str(), -1, &result[0], size, nullptr, nullptr);
    return result;
}

static std::string JsonEscape(const std::string& value)
{
    std::ostringstream out;
    for (char c : value)
    {
        switch (c)
        {
        case '"': out << "\\\""; break;
        case '\\': out << "\\\\"; break;
        case '\n': out << "\\n"; break;
        default: out << c; break;
        }
    }
    return out.str();
}

Config LoadConfig(const wchar_t* dllPath)
{
    Config config;
    wchar_t dir[MAX_PATH] = {0};
    wcscpy_s(dir, dllPath);
    wchar_t* slash = wcsrchr(dir, L'\\');
    if (slash) *(slash + 1) = L'\0';

    wchar_t iniPath[MAX_PATH] = {0};
    swprintf_s(iniPath, L"%sExtDLL.ini", dir);

    wchar_t buffer[1024] = {0};
    GetPrivateProfileStringW(L"Main", L"BaseUrl", L"", buffer, 1024, iniPath);
    config.baseUrl = buffer;
    GetPrivateProfileStringW(L"Main", L"ApiKey", L"", buffer, 1024, iniPath);
    config.apiKey = buffer;
    GetPrivateProfileStringW(L"Main", L"TerminalCode", L"", buffer, 1024, iniPath);
    config.terminalCode = buffer;
    config.timeoutMs = GetPrivateProfileIntW(L"Main", L"TimeoutMs", 4000, iniPath);
    config.couponDiscountCode = GetPrivateProfileIntW(L"RK", L"DiscountCode", 0, iniPath);
    return config;
}

FunPosClient::FunPosClient(const Config& config) : m_config(config)
{
}

int FunPosClient::PostJson(const std::wstring& path, const std::string& json, std::string& responseBody) const
{
    responseBody.clear();
    if (m_config.baseUrl.empty()) return 0;

    // Разбор BaseUrl: [https://]host[:port]
    std::wstring url = m_config.baseUrl;
    bool secure = true;
    if (url.rfind(L"https://", 0) == 0) url = url.substr(8);
    else if (url.rfind(L"http://", 0) == 0) { url = url.substr(7); secure = false; }

    std::wstring host = url;
    std::wstring rest = L"/";
    auto slashPos = url.find(L'/');
    if (slashPos != std::wstring::npos)
    {
        host = url.substr(0, slashPos);
        rest = url.substr(slashPos);
    }
    INTERNET_PORT port = secure ? INTERNET_DEFAULT_HTTPS_PORT : INTERNET_DEFAULT_HTTP_PORT;
    auto colonPos = host.find(L':');
    if (colonPos != std::wstring::npos)
    {
        port = static_cast<INTERNET_PORT>(_wtoi(host.substr(colonPos + 1).c_str()));
        host = host.substr(0, colonPos);
    }

    HINTERNET session = WinHttpOpen(L"FUN.Pos.RKeeper/1.0", WINHTTP_ACCESS_TYPE_DEFAULT_PROXY,
        WINHTTP_NO_PROXY_NAME, WINHTTP_NO_PROXY_BYPASS, 0);
    if (!session) return 0;
    WinHttpSetTimeouts(session, m_config.timeoutMs, m_config.timeoutMs, m_config.timeoutMs, m_config.timeoutMs);

    HINTERNET connect = WinHttpConnect(session, host.c_str(), port, 0);
    if (!connect) { WinHttpCloseHandle(session); return 0; }

    std::wstring fullPath = rest + path;
    HINTERNET request = WinHttpOpenRequest(connect, L"POST", fullPath.c_str(), nullptr,
        WINHTTP_NO_REFERER, WINHTTP_DEFAULT_ACCEPT_TYPES, secure ? WINHTTP_FLAG_SECURE : 0);
    if (!request) { WinHttpCloseHandle(connect); WinHttpCloseHandle(session); return 0; }

    std::wstring headers = L"Content-Type: application/json\r\nX-Pos-Api-Key: " + m_config.apiKey + L"\r\n";
    std::string body = json;
    BOOL sent = WinHttpSendRequest(request, headers.c_str(), static_cast<DWORD>(headers.size()),
        body.empty() ? nullptr : &body[0], static_cast<DWORD>(body.size()),
        static_cast<DWORD>(body.size()), 0);
    if (!sent || !WinHttpReceiveResponse(request, nullptr))
    {
        WinHttpCloseHandle(request); WinHttpCloseHandle(connect); WinHttpCloseHandle(session);
        return 0;
    }

    DWORD status = 0;
    DWORD statusSize = sizeof(status);
    WinHttpQueryHeaders(request, WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER,
        WINHTTP_HEADER_NAME_BY_INDEX, &status, &statusSize, WINHTTP_NO_HEADER_INDEX);

    if (status >= 200 && status < 300)
    {
        DWORD available = 0;
        do
        {
            if (!WinHttpQueryDataAvailable(request, &available) || available == 0) break;
            std::string chunk(available, 0);
            DWORD read = 0;
            if (!WinHttpReadData(request, &chunk[0], available, &read)) break;
            chunk.resize(read);
            responseBody += chunk;
        } while (available > 0);
    }

    WinHttpCloseHandle(request);
    WinHttpCloseHandle(connect);
    WinHttpCloseHandle(session);
    return static_cast<int>(status);
}

IdentifyResult FunPosClient::Identify(const std::string& cardNumber) const
{
    IdentifyResult result;
    std::string json = "{\"cardNumber\":\"" + JsonEscape(cardNumber) + "\"}";
    std::string response;
    int status = PostJson(L"/api/v1/pos/identify", json, response);
    if (status < 200 || status >= 300 || response.empty()) return result;

    // Минимальный парсинг без внешних зависимостей: ищем поля в JSON-ответе.
    auto extract = [&response](const char* key, size_t from = 0) -> std::string {
        std::string pattern = std::string("\"") + key + "\"";
        auto pos = response.find(pattern, from);
        if (pos == std::string::npos) return std::string();
        pos = response.find(':', pos + pattern.size());
        if (pos == std::string::npos) return std::string();
        auto start = response.find('"', pos);
        if (start == std::string::npos) return std::string();
        auto end = response.find('"', start + 1);
        if (end == std::string::npos) return std::string();
        return response.substr(start + 1, end - start - 1);
    };
    auto extractInt = [&response](const char* key, size_t from = 0) -> long long {
        std::string pattern = std::string("\"") + key + "\"";
        auto pos = response.find(pattern, from);
        if (pos == std::string::npos) return 0;
        pos = response.find(':', pos + pattern.size());
        if (pos == std::string::npos) return 0;
        while (pos < response.size() && (response[pos] == ':' || response[pos] == ' ')) pos++;
        return _atoi64(response.substr(pos, 20).c_str());
    };

    result.characterId = extract("characterId");
    result.characterName = extract("characterName");
    result.found = !result.characterName.empty();

    // Балансы: первая валюта массива — основная для оплаты.
    auto balancesPos = response.find("\"balances\"");
    if (balancesPos != std::string::npos)
    {
        result.currencyId = extract("currencyId", balancesPos);
        result.balance = extractInt("amount", balancesPos);
    }
    return result;
}

bool FunPosClient::PayWithBalance(const PaymentPayload& payment) const
{
    std::ostringstream reserve;
    reserve << "{\"terminalCode\":\"" << JsonEscape(payment.terminalCode)
            << "\",\"paymentNumber\":\"" << JsonEscape(payment.paymentNumber)
            << "\",\"characterId\":\"" << JsonEscape(payment.characterId)
            << "\",\"currencyId\":\"" << JsonEscape(payment.currencyId)
            << "\",\"amount\":" << payment.amount << "}";
    std::string response;
    int status = PostJson(L"/api/v1/pos/payments/reserve", reserve.str(), response);
    if (status < 200 || status >= 300)
    {
        return false;
    }

    std::ostringstream commit;
    commit << "{\"terminalCode\":\"" << JsonEscape(payment.terminalCode)
           << "\",\"paymentNumber\":\"" << JsonEscape(payment.paymentNumber)
           << "\",\"checkNumber\":\"" << JsonEscape(payment.checkNumber) << "\"}";
    status = PostJson(L"/api/v1/pos/payments/commit", commit.str(), response);
    return status >= 200 && status < 300;
}

bool FunPosClient::CancelPayment(const PaymentPayload& payment) const
{
    std::ostringstream json;
    json << "{\"terminalCode\":\"" << JsonEscape(payment.terminalCode)
         << "\",\"paymentNumber\":\"" << JsonEscape(payment.paymentNumber) << "\"}";
    std::string response;
    int status = PostJson(L"/api/v1/pos/payments/cancel", json.str(), response);
    return status >= 200 && status < 300;
}

CouponByCodeResult FunPosClient::InspectCouponByCode(const std::string& code) const
{
    CouponByCodeResult result;
    std::string json = "{\"code\":\"" + JsonEscape(code) + "\"}";
    std::string response;
    int status = PostJson(L"/api/v1/pos/coupons/inspect-by-code", json, response);
    if (status < 200 || status >= 300 || response.empty()) return result;

    auto extract = [&response](const char* key, size_t from = 0) -> std::string {
        std::string pattern = std::string("\"") + key + "\"";
        auto pos = response.find(pattern, from);
        if (pos == std::string::npos) return std::string();
        pos = response.find(':', pos + pattern.size());
        if (pos == std::string::npos) return std::string();
        auto start = response.find('"', pos);
        if (start == std::string::npos) return std::string();
        auto end = response.find('"', start + 1);
        if (end == std::string::npos) return std::string();
        return response.substr(start + 1, end - start - 1);
    };

    // Ответ — InspectCouponQrResponse: { coupon: { id, title, ... }, characterName, canRedeem }.
    auto couponPos = response.find("\"coupon\"");
    if (couponPos == std::string::npos) return result;
    result.issuedCouponId = extract("id", couponPos);
    result.title = extract("title", couponPos);
    result.characterName = extract("characterName");
    auto canRedeem = response.find("\"canRedeem\":true");
    result.found = !result.issuedCouponId.empty() && !result.title.empty()
        && canRedeem != std::string::npos;
    return result;
}

bool FunPosClient::RedeemCouponById(const std::string& issuedCouponId, const std::string& checkNumber) const
{
    std::ostringstream json;
    json << "{\"issuedCouponId\":\"" << JsonEscape(issuedCouponId)
         << "\",\"checkNumber\":\"" << JsonEscape(checkNumber) << "\"}";
    std::string response;
    int status = PostJson(L"/api/v1/pos/coupons/redeem-by-id", json.str(), response);
    return status >= 200 && status < 300;
}

bool FunPosClient::SendReceipt(const ReceiptPayload& receipt) const
{
    std::ostringstream json;
    json << "{\"terminalCode\":\"" << JsonEscape(receipt.terminalCode)
         << "\",\"checkNumber\":\"" << JsonEscape(receipt.checkNumber)
         << "\",\"totalAmount\":" << (receipt.totalCents / 100.0)
         << ",\"isVoid\":" << (receipt.isVoid ? "true" : "false");
    if (!receipt.cardNumber.empty())
    {
        json << ",\"posCardNumber\":\"" << JsonEscape(receipt.cardNumber) << "\"";
    }
    json << "}";

    std::string response;
    int status = PostJson(L"/api/v1/pos/receipts", json.str(), response);
    return status >= 200 && status < 300;
}

static std::string SerializeReceipt(const ReceiptPayload& receipt)
{
    std::ostringstream out;
    out << receipt.checkNumber << "\n" << receipt.totalCents << "\n"
        << (receipt.isVoid ? 1 : 0) << "\n" << receipt.cardNumber;
    return out.str();
}

static ReceiptPayload DeserializeReceipt(const std::string& data)
{
    ReceiptPayload receipt;
    std::istringstream in(data);
    std::string line;
    std::getline(in, receipt.checkNumber);
    std::getline(in, line);
    receipt.totalCents = _atoi64(line.c_str());
    std::getline(in, line);
    receipt.isVoid = line == "1";
    std::getline(in, receipt.cardNumber);
    return receipt;
}

ReceiptOutbox::ReceiptOutbox(std::wstring directory, FunPosClient client)
    : m_directory(std::move(directory)), m_client(std::move(client))
{
    CreateDirectoryW(m_directory.c_str(), nullptr);
    m_stopEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
}

ReceiptOutbox::~ReceiptOutbox()
{
    if (m_stopEvent) CloseHandle(m_stopEvent);
}

void ReceiptOutbox::Start()
{
    if (m_thread) return;
    m_thread = CreateThread(nullptr, 0, &ReceiptOutbox::Worker, this, 0, nullptr);
}

void ReceiptOutbox::Enqueue(const ReceiptPayload& receipt)
{
    auto now = std::chrono::system_clock::now().time_since_epoch().count();
    wchar_t path[MAX_PATH] = {0};
    swprintf_s(path, L"%s\\receipt-%lld.funpos", m_directory.c_str(), now);
    std::string data = SerializeReceipt(receipt);
    std::ofstream file(path, std::ios::binary | std::ios::trunc);
    file << data;
}

DWORD WINAPI ReceiptOutbox::Worker(LPVOID param)
{
    auto* self = static_cast<ReceiptOutbox*>(param);
    self->WorkerLoop();
    return 0;
}

void ReceiptOutbox::WorkerLoop()
{
    while (WaitForSingleObject(m_stopEvent, 30000) == WAIT_TIMEOUT)
    {
        WIN32_FIND_DATAW findData;
        wchar_t mask[MAX_PATH] = {0};
        swprintf_s(mask, L"%s\\*.funpos", m_directory.c_str());
        HANDLE find = FindFirstFileW(mask, &findData);
        if (find == INVALID_HANDLE_VALUE) continue;

        do
        {
            wchar_t path[MAX_PATH] = {0};
            swprintf_s(path, L"%s\\%s", m_directory.c_str(), findData.cFileName);
            std::ifstream file(path, std::ios::binary);
            std::string data((std::istreambuf_iterator<char>(file)), std::istreambuf_iterator<char>());
            file.close();
            if (data.empty()) { DeleteFileW(path); continue; }

            ReceiptPayload receipt = DeserializeReceipt(data);
            if (m_client.SendReceipt(receipt))
            {
                DeleteFileW(path);
            }
            else
            {
                // FUN всё ещё недоступен — следующая попытка через 30 секунд.
                break;
            }
        } while (FindNextFileW(find, &findData));
        FindClose(find);
    }
}

} // namespace funpos
