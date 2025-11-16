using System.Collections.Concurrent;
using System.Net;
using NLog;
using ScanTranslatorAbuse.Models;

namespace ScanTranslatorAbuse.Services;

public class ProxyManager
{
    private readonly ConcurrentDictionary<string, ProxyInfo> _proxies = new();
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();
    private const string InvalidProxiesFile = "invalid_proxies.txt";
    private const string ProxiesFile = "proxies.txt";
    private readonly HashSet<string> _invalidProxies = new();
    private readonly object _fileLock = new();

    public ProxyManager()
    {
        LoadInvalidProxies();
    }

    private void LoadInvalidProxies()
    {
        if (File.Exists(InvalidProxiesFile))
        {
            var lines = File.ReadAllLines(InvalidProxiesFile);
            foreach (var line in lines)
            {
                var trimmed = line.Trim();
                if (!string.IsNullOrWhiteSpace(trimmed))
                {
                    _invalidProxies.Add(trimmed);
                }
            }
            _logger.Info($"Загружено {_invalidProxies.Count} невалидных прокси для фильтрации");
        }
        else
        {
            _logger.Info("Файл invalid_proxies.txt не найден, будет создан при обнаружении невалидных прокси");
        }
    }

    public void AddProxy(string proxyString, WebProxy proxy, bool isRotate = false)
    {
        // Пропускаем невалидные прокси (кроме rotate)
        if (!isRotate && _invalidProxies.Contains(proxyString))
        {
            _logger.Warn($"Прокси {proxyString} в списке невалидных, пропускается");
            return;
        }

        _proxies[proxyString] = new ProxyInfo
        {
            ProxyString = proxyString,
            WebProxy = proxy,
            IsAvailable = true,
            IsRotate = isRotate
        };
    }

    public ProxyInfo? GetAvailableProxy()
    {
        var available = _proxies.Values.FirstOrDefault(p => p.IsAvailable);
        return available;
    }

    public ProxyInfo? GetAvailableProxy(HashSet<string> excludeProxies)
    {
        var available = _proxies.Values.FirstOrDefault(p => p.IsAvailable && !excludeProxies.Contains(p.ProxyString));
        return available;
    }

    public void MarkAsUnavailable(string proxyString, string reason = "credits закончились")
    {
        if (_proxies.TryGetValue(proxyString, out var proxy))
        {
            proxy.IsAvailable = false;
            _logger.Warn($"Прокси {proxyString} помечена как недоступная ({reason})");
        }
    }

    public void MarkAsInvalid(string proxyString, string reason = "VPN detected")
    {
        if (!_proxies.TryGetValue(proxyString, out var proxy))
            return;

        // Rotate прокси не помечаем как невалидные
        if (proxy.IsRotate)
        {
            _logger.Warn($"Rotate режим: Прокси {proxyString} получила ошибку ({reason}), но остается в пуле");
            return;
        }

        // Полная синхронизация для избежания race condition
        lock (_fileLock)
        {
            // Проверяем снова внутри lock
            if (_invalidProxies.Contains(proxyString))
            {
                _logger.Debug($"Прокси {proxyString} уже помечена как невалидная");
                return;
            }

            // Помечаем прокси как недоступную
            proxy.IsAvailable = false;

            // Добавляем в HashSet
            _invalidProxies.Add(proxyString);

            try
            {
                // Записываем в файл
                File.AppendAllText(InvalidProxiesFile, proxyString + Environment.NewLine);
                _logger.Error($"Прокси {proxyString} помечена как невалидная ({reason}) и записана в {InvalidProxiesFile}");
                _logger.Info($"Прокси останется в {ProxiesFile}, но будет отфильтрована при следующем запуске");
            }
            catch (Exception ex)
            {
                _logger.Error($"Ошибка при записи прокси {proxyString} в файл: {ex.Message}");
            }
        }
    }

    public int GetAvailableCount()
    {
        return _proxies.Count(p => p.Value.IsAvailable);
    }

    public int GetTotalCount()
    {
        return _proxies.Count;
    }

    public static WebProxy CreateProxy(string proxyString)
    {
        string protocol = "http";
        string host;
        string port;
        string? username = null;
        string? password = null;

        // Формат 1: protocol://username:password@host:port
        // Пример: socks5://user:pass@proxy.com:1080
        if (proxyString.Contains("://") && proxyString.Contains("@"))
        {
            var protocolSplit = proxyString.Split("://");
            protocol = protocolSplit[0].ToLower();

            var remainder = protocolSplit[1];
            var atSplit = remainder.Split('@');

            // Парсим username:password
            var credentials = atSplit[0];
            if (credentials.Contains(':'))
            {
                var credSplit = credentials.Split(':', 2);
                username = credSplit[0];
                password = credSplit[1];
            }
            else
            {
                username = credentials;
            }

            // Парсим host:port
            var hostPort = atSplit[1];
            var hostPortSplit = hostPort.Split(':');
            host = hostPortSplit[0];
            port = hostPortSplit.Length > 1 ? hostPortSplit[1] : "80";
        }
        // Формат 2: protocol://host:port (без авторизации)
        // Пример: socks5://proxy.com:1080
        else if (proxyString.Contains("://"))
        {
            var protocolSplit = proxyString.Split("://");
            protocol = protocolSplit[0].ToLower();

            var remainder = protocolSplit[1];
            var hostPortSplit = remainder.Split(':');
            host = hostPortSplit[0];
            port = hostPortSplit.Length > 1 ? hostPortSplit[1] : "80";
        }
        // Формат 3: host:port:username:password
        // Пример: proxy.com:1080:user:pass
        else if (proxyString.Count(c => c == ':') == 3)
        {
            var parts = proxyString.Split(':');
            host = parts[0];
            port = parts[1];
            username = parts[2];
            password = parts[3];

            // Определяем протокол по порту
            if (port == "1080" || port == "1081")
                protocol = "socks5";
            else
                protocol = "http";
        }
        // Формат 4: host:port (без авторизации)
        // Пример: proxy.com:1080
        else if (proxyString.Count(c => c == ':') == 1)
        {
            var parts = proxyString.Split(':');
            host = parts[0];
            port = parts[1];

            // Определяем протокол по порту
            if (port == "1080" || port == "1081")
                protocol = "socks5";
            else
                protocol = "http";
        }
        else
        {
            throw new ArgumentException(
                $"Неверный формат прокси: {proxyString}\n" +
                "Поддерживаемые форматы:\n" +
                "  - protocol://username:password@host:port\n" +
                "  - protocol://host:port\n" +
                "  - host:port:username:password\n" +
                "  - host:port");
        }

        var proxy = new WebProxy
        {
            Address = new Uri($"{protocol}://{host}:{port}")
        };

        if (!string.IsNullOrEmpty(username))
        {
            proxy.Credentials = new NetworkCredential(username, password);
        }

        return proxy;
    }
}
