using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FUN.Pos.Shared;

/// <summary>
/// Простая файловая очередь для офлайн-отправки чеков.
/// Каждая запись — файл в каталоге outbox; после успешной отправки файл удаляется.
/// Потокобезопасна для одного писателя (касса) и одного читателя (retry-цикл).
/// </summary>
public class FileOutbox
{
    private readonly string _directory;
    private readonly string _extension;

    public FileOutbox(string directory, string extension = ".json")
    {
        _directory = directory;
        _extension = extension;
        Directory.CreateDirectory(_directory);
    }

    public string Enqueue<T>(T payload)
    {
        var path = Path.Combine(_directory, $"{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}{_extension}");
        var json = JsonSerializer.Serialize(payload);
        File.WriteAllText(path, json, new UTF8Encoding(false));
        return path;
    }

    public async Task<T?> DequeueAsync<T>(Func<T, Task<bool>> sendAsync, CancellationToken cancellationToken)
    {
        foreach (var file in Directory.EnumerateFiles(_directory, $"*{_extension}"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            T? payload;
            try
            {
                var json = File.ReadAllText(file);
                payload = JsonSerializer.Deserialize<T>(json);
            }
            catch (Exception)
            {
                // Битый файл — убираем из очереди, чтобы не блокировать остальные.
                TryDelete(file);
                continue;
            }

            if (payload == null)
            {
                TryDelete(file);
                continue;
            }

            if (await sendAsync(payload))
            {
                TryDelete(file);
                return payload;
            }

            // Отправка не удалась — оставляем файл для следующей попытки.
            return default;
        }

        return default;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception)
        {
            // Игнорируем: файл подберём на следующем цикле.
        }
    }
}
