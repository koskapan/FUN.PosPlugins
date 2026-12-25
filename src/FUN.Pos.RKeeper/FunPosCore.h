#pragma once

#ifndef _WIN32_WINNT
#define _WIN32_WINNT 0x0602
#endif

#include <string>
#include <windows.h>

namespace funpos
{

struct Config
{
    std::wstring baseUrl;      // например https://api.example.com
    std::wstring apiKey;       // fpk_... из AdminPanel
    std::wstring terminalCode; // должен совпадать с кодом ключа
    int timeoutMs = 4000;
    int couponDiscountCode = 0; // номер скидки «FUN купон» в rk7man ([RK] DiscountCode)
};

// Читает ExtDLL.ini из каталога DLL.
Config LoadConfig(const wchar_t* dllPath);

std::string Utf8FromWide(const std::wstring& wide);

struct IdentifyResult
{
    bool found = false;
    std::string characterId;
    std::string characterName;
    /// Первая (рейтинговая/основная) валюта места и её баланс — для оплаты на кассе.
    std::string currencyId;
    long long balance = 0;
    // "Name: amount, Name2: amount2" — выводится на экран кассы.
    std::string balances;
};

struct ReceiptPayload
{
    std::string terminalCode;
    std::string checkNumber;
    long long totalCents = 0;
    bool isVoid = false;
    std::string cardNumber; // пусто — гость не идентифицирован
};

struct CouponByCodeResult
{
    bool found = false;
    std::string issuedCouponId;
    std::string title;
    std::string characterName;
};

struct PaymentPayload
{
    std::string terminalCode;
    std::string paymentNumber;
    std::string checkNumber;
    std::string characterId;
    std::string currencyId;
    long long amount = 0; // в единицах валюты
};

// HTTP-клиент POS-API FUN (WinHTTP, синхронный, короткий таймаут).
class FunPosClient
{
public:
    explicit FunPosClient(const Config& config);

    IdentifyResult Identify(const std::string& cardNumber) const;
    // true — чек принят (или продублирован). false — недоступно, класть в outbox.
    bool SendReceipt(const ReceiptPayload& receipt) const;
    // Оплата с баланса: резерв + подтверждение одним вызовом (FarCards не разделяет
    // reserve/commit — деньги списываются при закрытии чека). Отмена — CancelPayment.
    bool PayWithBalance(const PaymentPayload& payment) const;
    bool CancelPayment(const PaymentPayload& payment) const;
    // Купоны по числовому коду: проверка (GetCardInfoEx) и погашение (TransactionsEx тип 1).
    CouponByCodeResult InspectCouponByCode(const std::string& code) const;
    bool RedeemCouponById(const std::string& issuedCouponId, const std::string& checkNumber) const;

private:
    Config m_config;

    // Возвращает HTTP-статус; body заполняется при 2xx.
    int PostJson(const std::wstring& path, const std::string& json, std::string& responseBody) const;
};

// Файловый outbox недоставленных чеков + фоновый поток повторной отправки.
class ReceiptOutbox
{
public:
    ReceiptOutbox(std::wstring directory, FunPosClient client);
    ~ReceiptOutbox();

    void Enqueue(const ReceiptPayload& receipt);
    void Start();

private:
    std::wstring m_directory;
    FunPosClient m_client;
    HANDLE m_thread = nullptr;
    HANDLE m_stopEvent = nullptr;

    static DWORD WINAPI Worker(LPVOID param);
    void WorkerLoop();
};

} // namespace funpos
