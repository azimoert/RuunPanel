// Turn known failures into short explanations and recovery suggestions. Classify process and Docker errors
// close to the source of the failure.

using System.Net.Http;
using System.Text.Json;
using System.ComponentModel;

namespace AIControlPanel.Services;

internal static class Diagnostics
{
    // Identify common error messages and map them to descriptive diagnostic strings.
    public static string? Match(string text)
    {
        bool Has(params string[] parts) => parts.Any(x => text.Contains(x, StringComparison.OrdinalIgnoreCase));
        if (Has("address already in use", "port is already allocated", "ports are not available", "winerror 10048", "eaddrinuse", "bind: only one usage"))
            return "[PORT_IN_USE] Порт занят или недоступен для привязки. Проверьте владельца порта.";
        if (Has("cuda out of memory", "cuda error: out of memory", "cuda_error_out_of_memory", "cudaerrormemoryallocation", "hip out of memory", "vk_error_out_of_device_memory", "not enough vram", "out of video memory", "cudamalloc failed", "torch.cuda.outofmemoryerror"))
            return "[VRAM_OOM] Ошибка выделения видеопамяти. Освободите VRAM или уменьшите нагрузку на GPU.";
        if (Has("paging file is too small", "winerror 1455", "файл подкачки слишком мал"))
            return "[COMMIT_LIMIT] Исчерпан лимит выделения памяти Windows. Проверьте RAM и файл подкачки.";
        if (Has("defaultcpuallocator: can't allocate", "defaultcpuallocator: not enough memory", "std::bad_alloc", "cannot allocate memory", "not enough ram", "out of system memory", "system.outofmemoryexception", "memoryerror:", "unable to allocate") && !Has("cuda", "vram", "gpu", "outofmemoryerror:"))
            return "[RAM_OOM] Не удалось выделить системную память. Проверьте свободную RAM и лимит памяти.";
        if (Has("out of memory", "outofmemoryerror", "oomkilled", "failed to allocate memory"))
            return "[MEMORY_OOM] Ошибка выделения памяти. Проверьте RAM, VRAM и лимиты контейнера.";
        if (Has("no space left on device", "disk full", "not enough space on the disk", "недостаточно места на диске"))
            return "[DISK_FULL] Нет места на диске. Проверьте также хранилище Docker.";
        if (Has("no cuda-capable device", "cuda driver version is insufficient", "found no nvidia driver", "torch not compiled with cuda"))
            return "[GPU_UNAVAILABLE] CUDA недоступна. Проверьте драйвер и сборку движка.";
        if (Has("permission denied", "access is denied", "отказано в доступе"))
            return "[ACCESS_DENIED] Доступ запрещён. Проверьте права на ресурс.";
        if (Has("cannot connect to the docker daemon", "failed to connect to the docker api", "is the docker daemon running", "docker engine недоступен", "error during connect:") ||
            (Has("dockerdesktoplinuxengine", "pipe/docker_engine") && Has("cannot find", "не удается найти", "no such file")))
            return "[DOCKER_UNAVAILABLE] Нет связи с Docker Engine. Проверьте запуск Docker Desktop и контекст Docker.";
        if (Has("no such container", "no containers to start", "no container found"))
            return "[CONTAINER_MISSING] Контейнер не создан. Проверьте проект Compose.";
        if (Has("no such service")) return "[SERVICE_MISSING] Проверьте имя сервиса в Compose.";
        if (Has("dependency failed to start", "container is unhealthy")) return "[DEPENDENCY_FAILED] Проверьте зависимые контейнеры.";
        if (Has("no such host", "getaddrinfo failed", "name or service not known") || System.Text.RegularExpressions.Regex.IsMatch(text, @"(?i)ENOTFOUND"))
            return "[DNS_FAILED] Имя узла не разрешается. Проверьте адрес и сеть.";
        if (Has("connection refused", "econnrefused", "actively refused", "winerror 10061"))
            return "[CONNECTION_REFUSED] Соединение отклонено. Проверьте сервис и порт.";
        if (Has("connection reset by peer", "econnreset", "winerror 10054"))
            return "[CONNECTION_RESET] Сервис разорвал соединение.";
        if (Has("время ожидания команды истекло", "connection timed out", "etimedout"))
            return "[TIMEOUT] Истекло время ожидания. Проверьте нагрузку и доступность сервиса.";
        if (Has("modulenotfounderror:", "importerror:")) return "[DEPENDENCY_MISSING] Проверьте зависимости окружения Python.";
        return null;
    }

    // Interpret Docker-related error messages into user-friendly diagnostics.
    public static string Docker(string text)
    {
        if (text.StartsWith('[')) return text;
        return Match(text) ?? "[COMPOSE_FAILED] Сбой команды Docker Compose. Проверьте конфигурацию проекта и журнал Docker.";
    }

    // Return HTTP error message with localized text based on the status code.
    public static string Http(int code) => $"[HTTP_{code}] " + (code switch
    {
        401 or 403 => "Проверьте авторизацию и права.",
        404 => "Маршрут API не найден.",
        408 or 504 => "Сервис не ответил вовремя.",
        413 => "Превышен размер запроса.",
        429 => "Превышен лимит запросов.",
        502 or 503 => "Сервис или его зависимость пока недоступны.",
        >= 500 => "Внутренняя ошибка сервиса. Проверьте его журнал.",
        _ => "Запрос отклонён. Проверьте адрес и параметры."
    });

    // Return localized error message for exceptions, prioritizing specific cases.
    public static string Explain(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: { } status } => Http((int)status),
        HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } => "[DNS_FAILED] Не удалось определить адрес сервиса.",
        HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => "[TLS_FAILED] Проверьте сертификат и адрес сервиса.",
        HttpRequestException when ex.GetBaseException() is System.Net.Sockets.SocketException socket => socket.SocketErrorCode switch
        {
            System.Net.Sockets.SocketError.ConnectionRefused => "[CONNECTION_REFUSED] Сервис не принимает соединения.",
            System.Net.Sockets.SocketError.TimedOut => "[TIMEOUT] Сервис не ответил вовремя.",
            _ => $"[NETWORK_ERROR] Ошибка соединения · {socket.SocketErrorCode}"
        },
        HttpRequestException => "[API_UNAVAILABLE] Не удалось получить ответ сервиса.",
        TaskCanceledException => "[TIMEOUT] Сервис не ответил вовремя.",
        JsonException => "[API_INVALID] Некорректный формат ответа API.",
        OutOfMemoryException => "[RAM_OOM] Недостаточно системной памяти.",
        Win32Exception { NativeErrorCode: 193 } => "[EXE_INVALID] Несовместимый или повреждённый исполняемый файл.",
        Win32Exception { NativeErrorCode: 5 } => "[ACCESS_DENIED] Windows отказала в запуске.",
        Win32Exception { NativeErrorCode: 1455 } => "[COMMIT_LIMIT] Исчерпан лимит памяти Windows.",
        _ => ex.Message.StartsWith('[') ? ex.Message : Match(ex.Message) ?? ex.Message
    };
}
