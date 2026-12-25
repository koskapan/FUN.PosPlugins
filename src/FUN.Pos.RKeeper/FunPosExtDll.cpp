// FUN.Pos.RKeeper — ExtDLL для интеграции r_keeper 7 с FUN через FarCards.
// Реализует контракт внешней системы лояльности (см. документацию FarCards):
//   GetCardInfoEx / TransactionsEx / FindAccountsByKind / GetCardMessage / Init / Done.
//
// Фаза 1: идентификация карты гостя + начисление наград за чек (транзакция типа 3
// «траты гостя»). Оплата бонусами (тип 0) и скидки (тип 1) принимаются без эффекта.
#include "FunPosCore.h"

#include <cstring>
#include <string>
#include <memory>
#include <mutex>
#include <unordered_map>

// Символ линкера: базовый адрес этой DLL (для GetModuleFileNameW в Init).
EXTERN_C IMAGE_DOS_HEADER __ImageBase;

namespace
{

funpos::Config g_config;
std::unique_ptr<funpos::FunPosClient> g_client;
std::unique_ptr<funpos::ReceiptOutbox> g_outbox;

// Кэш идентификации между GetCardInfoEx (показ баланса) и TransactionsEx (оплата).
std::mutex g_identifyMutex;
std::unordered_map<long long, funpos::IdentifyResult> g_identifyCache;

// Кэш купонов: код погашения -> id экземпляра (связь между GetCardInfoEx и TransactionsEx тип 1).
std::mutex g_couponMutex;
std::unordered_map<std::string, std::string> g_couponCache;

// ---- Структуры протокола FarCards (версия 6, packing по границе 1) ----------

#pragma pack(push, 1)

struct CardInfoEx
{
    unsigned short size;             // 1164, заполнено при вызове
    unsigned char deleted;           // карта удалена
    unsigned char seize;             // изъять карту
    unsigned char expired;           // истёк срок
    unsigned char inactive;          // сейчас не действует
    unsigned char needManagerConfirm;
    unsigned char blocked;
    char blockReason[256];
    char holder[40];
    long long ownerId;
    unsigned long account;
    unsigned long nonpayerType;
    unsigned short bonusNum;
    unsigned short discountNum;
    long long maxDiscountSum;
    long long availableSum;          // доступно для оплаты счёта, копейки
    long long account2;
    long long account3;
    long long account4;
    long long account5;
    long long account6;
    long long account7;
    long long account8;
    char info[256];
    char screenInfo[256];
    char printInfo[256];
};

static_assert(sizeof(CardInfoEx) == 1164, "CardInfoEx должен быть 1164 байта");

struct TransactionEx
{
    unsigned short size;             // 122
    long long card;
    long long ownerId;
    unsigned long account;
    unsigned char type;              // 0 платёж, 1 скидка, 2 бонус, 3 траты гостя
    long long sum;                   // копейки
    unsigned short restaurantCode;
    unsigned long cashDate;
    unsigned char unitNo;
    unsigned long checkNumber;
    long long taxSumA; unsigned short taxPctA;
    long long taxSumB; unsigned short taxPctB;
    long long taxSumC; unsigned short taxPctC;
    long long taxSumD; unsigned short taxPctD;
    long long taxSumE; unsigned short taxPctE;
    long long taxSumF; unsigned short taxPctF;
    long long taxSumG; unsigned short taxPctG;
    long long taxSumH; unsigned short taxPctH;
};

static_assert(sizeof(TransactionEx) == 122, "TransactionEx должен быть 122 байта");

#pragma pack(pop)

void CopyString(char* dest, size_t capacity, const std::string& value)
{
    strncpy_s(dest, capacity, value.c_str(), _TRUNCATE);
}

std::string NormalizeCardNumber(const char* text)
{
    if (!text) return std::string();
    std::string value(text);
    if (value.rfind("FUN", 0) == 0 || value.rfind("fun", 0) == 0)
    {
        value = value.substr(3);
    }
    for (char c : value)
    {
        if (c < '0' || c > '9') return std::string();
    }
    return value;
}

std::string BuildCheckNumber(const TransactionEx& transaction)
{
    // Идемпотентность сервера — по (терминал, номер чека): делаем номер уникальным
    // в разрезе кассовой даты и кассовой станции.
    char buffer[64];
    sprintf_s(buffer, "%lu-%u-%lu",
        transaction.cashDate, transaction.unitNo, transaction.checkNumber);
    return std::string(buffer);
}

} // namespace

extern "C" {

void __stdcall Init()
{
    wchar_t dllPath[MAX_PATH] = {0};
    GetModuleFileNameW(reinterpret_cast<HMODULE>(&__ImageBase), dllPath, MAX_PATH);
    g_config = funpos::LoadConfig(dllPath);
    g_client.reset(new funpos::FunPosClient(g_config));

    wchar_t dir[MAX_PATH] = {0};
    wcscpy_s(dir, dllPath);
    wchar_t* slash = wcsrchr(dir, L'\\');
    if (slash) *(slash + 1) = L'\0';
    wchar_t outboxDir[MAX_PATH] = {0};
    swprintf_s(outboxDir, L"%soutbox", dir);

    g_outbox.reset(new funpos::ReceiptOutbox(outboxDir, *g_client));
    g_outbox->Start();
}

void __stdcall Done()
{
    {
        std::lock_guard<std::mutex> lock(g_identifyMutex);
        g_identifyCache.clear();
    }
    {
        std::lock_guard<std::mutex> lock(g_couponMutex);
        g_couponCache.clear();
    }
    g_outbox.reset();
    g_client.reset();
}

int __stdcall GetCardInfoEx(
    long long card,
    unsigned long restaurant,
    unsigned long unitNo,
    void* info,
    void* inpBuf,
    unsigned long inpLen,
    unsigned short inpKind,
    void** outBuf,
    unsigned long* outLen,
    unsigned short* outKind)
{
    if (!info || !g_client) return 1;
    auto* cardInfo = static_cast<CardInfoEx*>(info);
    if (cardInfo->size < sizeof(CardInfoEx)) return 1;

    memset(cardInfo, 0, sizeof(CardInfoEx));
    cardInfo->size = sizeof(CardInfoEx);

    std::string cardNumber = std::to_string(card);

    // 8-значный код при включённой скидке купона — это код погашения купона (r_keeper):
    // показываем название купона и просим кассу применить скидку из конфига.
    if (g_config.couponDiscountCode > 0 && cardNumber.length() == 8)
    {
        funpos::CouponByCodeResult coupon = g_client->InspectCouponByCode(cardNumber);
        if (!coupon.found) return 1;
        {
            std::lock_guard<std::mutex> lock(g_couponMutex);
            g_couponCache[cardNumber] = coupon.issuedCouponId;
        }
        memset(cardInfo, 0, sizeof(CardInfoEx));
        cardInfo->size = sizeof(CardInfoEx);
        CopyString(cardInfo->holder, sizeof(cardInfo->holder), coupon.title);
        cardInfo->ownerId = card;
        cardInfo->discountNum = static_cast<unsigned short>(g_config.couponDiscountCode);
        CopyString(cardInfo->screenInfo, sizeof(cardInfo->screenInfo),
            coupon.title + " | " + coupon.characterName);
        CopyString(cardInfo->printInfo, sizeof(cardInfo->printInfo), "FUN купон");
        return 0;
    }

    funpos::IdentifyResult identify = g_client->Identify(cardNumber);
    if (!identify.found) return 1;

    {
        std::lock_guard<std::mutex> lock(g_identifyMutex);
        g_identifyCache[card] = identify;
    }

    CopyString(cardInfo->holder, sizeof(cardInfo->holder), identify.characterName);
    cardInfo->ownerId = card;
    // Оплата с баланса первой валюты заведения: доступная сумма и карточный счёт N2
    // — в копейках (контракт FarCards).
    cardInfo->availableSum = identify.balance * 100;
    cardInfo->account2 = identify.balance;
    CopyString(cardInfo->screenInfo, sizeof(cardInfo->screenInfo),
        identify.characterName + " | FUN баланс: " + std::to_string(identify.balance));
    CopyString(cardInfo->printInfo, sizeof(cardInfo->printInfo), "FUN карта");
    return 0;
}

int __stdcall TransactionsEx(
    unsigned long count,
    void* list,
    void* inpBuf,
    unsigned long inpLen,
    unsigned short inpKind,
    void** outBuf,
    unsigned long* outLen,
    unsigned short* outKind)
{
    if (!list || count == 0) return 1;

    auto** items = static_cast<TransactionEx**>(list);
    for (unsigned long i = 0; i < count; ++i)
    {
        TransactionEx* transaction = items[i];
        if (!transaction || transaction->size < sizeof(TransactionEx)) return 1;

        if (transaction->type == 3 && transaction->sum > 0)
        {
            // Траты гостя — отправляем чек в FUN. Награды начисляются политиками заведения.
            funpos::ReceiptPayload receipt;
            receipt.terminalCode = funpos::Utf8FromWide(g_config.terminalCode);
            receipt.checkNumber = BuildCheckNumber(*transaction);
            receipt.totalCents = transaction->sum;
            receipt.isVoid = false;
            receipt.cardNumber = std::to_string(transaction->card);

            if (g_client && !g_client->SendReceipt(receipt) && g_outbox)
            {
                // FUN недоступен — чек уйдёт фоновым retry. Кассу не блокируем.
                g_outbox->Enqueue(receipt);
            }
        }
        else if (transaction->type == 0)
        {
            // Платёж с карты (оплата балансом). Отрицательная сумма — списание,
            // положительная — отмена оплаты. Номер платежа детерминирован от чека —
            // операции идемпотентны со стороны FUN.
            funpos::IdentifyResult identify;
            {
                std::lock_guard<std::mutex> lock(g_identifyMutex);
                auto cached = g_identifyCache.find(transaction->card);
                if (cached != g_identifyCache.end())
                {
                    identify = cached->second;
                }
            }
            if (!identify.found)
            {
                identify = g_client->Identify(std::to_string(transaction->card));
            }
            if (!identify.found || identify.currencyId.empty())
            {
                return 1;
            }

            funpos::PaymentPayload payment;
            payment.terminalCode = funpos::Utf8FromWide(g_config.terminalCode);
            payment.paymentNumber = "p" + BuildCheckNumber(*transaction);
            payment.checkNumber = BuildCheckNumber(*transaction);
            payment.characterId = identify.characterId;
            payment.currencyId = identify.currencyId;

            bool ok;
            if (transaction->sum < 0)
            {
                payment.amount = (-transaction->sum) / 100;
                ok = g_client && payment.amount > 0 && g_client->PayWithBalance(payment);
            }
            else
            {
                ok = g_client && g_client->CancelPayment(payment);
            }
            if (!ok)
            {
                // Недостаточно средств или FUN недоступен — r_keeper откатит оплату.
                return 1;
            }
        }
        else if (transaction->type == 1)
        {
            // Скидка. Отрицательная сумма — скидка применена: если это купон FUN,
            // подтверждаем погашение (идемпотентно); не наша скидка — пропускаем.
            // Положительная сумма — отмена скидки: деньги/коды не двигаем (сторно чека
            // вернёт всё целиком через receipt isVoid).
            if (transaction->sum < 0)
            {
                std::string code = std::to_string(transaction->card);
                std::string issuedCouponId;
                {
                    std::lock_guard<std::mutex> lock(g_couponMutex);
                    auto cached = g_couponCache.find(code);
                    if (cached != g_couponCache.end())
                    {
                        issuedCouponId = cached->second;
                    }
                }
                if (!issuedCouponId.empty())
                {
                    if (!g_client || !g_client->RedeemCouponById(issuedCouponId, BuildCheckNumber(*transaction)))
                    {
                        return 1;
                    }
                    std::lock_guard<std::mutex> lock(g_couponMutex);
                    g_couponCache.erase(code);
                }
            }
        }
        // Тип 2 (бонус) — начисление бонусов в FUN происходит по политикам заведения,
        // отдельная транзакция не нужна.
    }

    return 0;
}

void __stdcall FindAccountsByKind(
    int kind,
    const char* findText,
    void* callback,
    void* back)
{
    // kind = 3 — поиск по QR-коду. QR карты заведения содержит FUN<номер>.
    if (kind != 3 || !findText || !callback || !g_client) return;

    using Callback = void(__stdcall*)(void* back, unsigned long account, long long card, const char* holder);
    auto cbFind = reinterpret_cast<Callback>(callback);

    std::string cardNumber = NormalizeCardNumber(findText);
    if (cardNumber.empty()) return;

    funpos::IdentifyResult identify = g_client->Identify(cardNumber);
    if (!identify.found) return;

    long long card = _atoi64(cardNumber.c_str());
    cbFind(back, static_cast<unsigned long>(card), card, identify.characterName.c_str());
}

int __stdcall GetCardMessage(long long card, void* info)
{
    if (!info) return 1;
    auto* message = static_cast<char*>(info);
    auto* sizeField = static_cast<unsigned short*>(info);
    size_t capacity = *sizeField;
    if (capacity < 3) return 1;
    CopyString(message + 2, capacity - 2, "FUN");
    return 0;
}

} // extern "C"
