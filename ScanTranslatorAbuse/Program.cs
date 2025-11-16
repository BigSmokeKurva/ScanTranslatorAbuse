using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using NLog;
using ScanTranslatorAbuse.Models;
using ScanTranslatorAbuse.Services;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Webp;

namespace ScanTranslatorAbuse;

internal static class Program
{
    private static readonly ProxyManager ProxyManager = new();
    private static readonly SettingsManager SettingsManager = new();
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private static string[] _files = [];
    private static string[] _compressedFiles = [];
    private static readonly ConcurrentQueue<string> FilesQueue = new();

    private static readonly string[] Formats = [".jpg", ".png", ".webp"];
    private static readonly string[] Suffixes = ["bytes", "KB", "MB", "GB", "TB", "PB", "EB", "ZB", "YB"];

    private static int _threadsCount = 5;
    private static int _processedFiles;

    static Program()
    {
        LogManager.Setup().LoadConfigurationFromFile("nlog.config");
    }

    private static async Task Main()
    {
        try
        {
            Microsoft.Playwright.Program.Main(["install", "chromium"]);

            CreateDirectories();

            var settings = LoadSettings();

            LoadProxies(settings);

            if (ProxyManager.GetAvailableCount() == 0)
            {
                Logger.Error("Нет доступных прокси");
                Console.ReadKey();
                return;
            }

            LoadFiles();

            if (_files.Length == 0)
            {
                Logger.Error("Нет файлов в папке input");
                Console.ReadKey();
                return;
            }

            await CompressImagesAsync(settings);

            _compressedFiles = SortFilesByNumber(_compressedFiles).ToArray();

            PrintCompressionStats();

            await TranslateFiles();
        }
        catch (Exception ex)
        {
            Logger.Error(ex);
        }

        Logger.Info("Работа завершена");
        Console.ReadKey();
    }

    private static Settings LoadSettings()
    {
        var settings = SettingsManager.LoadSettings();
        _threadsCount = settings.Threads;
        Logger.Info($"Количество потоков: {_threadsCount}");
        return settings;
    }

    private static void LoadProxies(Settings settings)
    {
        if (!File.Exists("proxies.txt"))
        {
            Logger.Error("Файл proxies.txt не найден");
            return;
        }

        var proxies = File.ReadAllLines("proxies.txt")
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .Where(line => !line.TrimStart().StartsWith("#")) // Поддержка комментариев
            .Select(line => line.Trim())
            .ToArray();

        // Перемешиваем прокси для равномерного распределения нагрузки
        var random = new Random();
        var shuffledProxies = proxies.OrderBy(_ => random.Next()).ToArray();
        Logger.Info("Прокси перемешаны для равномерного распределения");

        if (settings.IsRotateMode)
        {
            Logger.Info("Режим ROTATE включен - все прокси будут работать в режиме rotate");
        }

        var successCount = 0;
        var errorCount = 0;

        foreach (var line in shuffledProxies)
        {
            try
            {
                var proxy = ProxyManager.CreateProxy(line);
                ProxyManager.AddProxy(line, proxy, settings.IsRotateMode);
                successCount++;
            }
            catch (Exception ex)
            {
                Logger.Error($"Ошибка при загрузке прокси '{line}': {ex.Message}");
                errorCount++;
            }
        }

        Logger.Info($"Загружено прокси: {successCount}, Ошибок: {errorCount}");
        Logger.Info($"Всего прокси: {ProxyManager.GetTotalCount()}, Доступно: {ProxyManager.GetAvailableCount()}");
    }

    private static void CreateDirectories()
    {
        if (Directory.Exists("output"))
            Directory.Delete("output", true);
        Directory.CreateDirectory("output");

        if (Directory.Exists("compressed"))
            Directory.Delete("compressed", true);
        Directory.CreateDirectory("compressed");
    }

    private static void LoadFiles()
    {
        _files = Directory.GetFiles("input")
            .Where(x => Formats.Any(x.EndsWith))
            .Select(Path.GetFullPath)
            .ToArray();

        Logger.Info($"Всего файлов: {_files.Length}");
    }

    private static async Task CompressImagesAsync(Settings settings)
    {
        _compressedFiles = new string[_files.Length];

        // Если пропускаем сжатие, просто копируем файлы
        if (settings.SkipCompression)
        {
            Logger.Info("Сжатие пропущено (skipCompression = true), копирование файлов...");
            for (var i = 0; i < _files.Length; i++)
            {
                var fileName = Path.GetFileName(_files[i]);
                var outputPath = Path.Combine("compressed", fileName);
                File.Copy(_files[i], outputPath, true);
                _compressedFiles[i] = outputPath;
            }
            return;
        }

        Logger.Info($"Начало сжатия изображений (Quality={settings.CompressionQuality}, Speed={settings.CompressionSpeed})...");

        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = Environment.ProcessorCount
        };

        // Настройка энкодера WebP
        var encoder = new WebpEncoder
        {
            Quality = settings.CompressionQuality,
            Method = (WebpEncodingMethod)settings.CompressionSpeed, // 0=самое медленное/лучшее, 6=самое быстрое
            NearLossless = false,
            FileFormat = WebpFileFormatType.Lossy
        };

        var successCount = 0;
        var errorCount = 0;

        await Parallel.ForEachAsync(_files, options, async (filePath, cancellationToken) =>
        {
            var index = Array.IndexOf(_files, filePath);
            var fileName = Path.GetFileNameWithoutExtension(filePath);
            var extension = Path.GetExtension(filePath).ToLower();
            var outputPath = Path.Combine("compressed", $"{fileName}.webp");

            try
            {
                // Если файл уже webp и качество высокое, просто копируем
                if (extension == ".webp" && settings.CompressionQuality >= 80)
                {
                    File.Copy(filePath, outputPath, true);
                    _compressedFiles[index] = outputPath;
                }
                else
                {
                    using var image = await Image.LoadAsync(filePath, cancellationToken);
                    await image.SaveAsync(outputPath, encoder, cancellationToken);
                    _compressedFiles[index] = outputPath;
                }

                Interlocked.Increment(ref successCount);
            }
            catch (Exception ex)
            {
                Logger.Warn($"Ошибка при сжатии файла {Path.GetFileName(filePath)}: {ex.Message}");

                // Копируем оригинальный файл
                var fallbackPath = Path.Combine("compressed", Path.GetFileName(filePath));
                File.Copy(filePath, fallbackPath, true);
                _compressedFiles[index] = fallbackPath;

                Interlocked.Increment(ref errorCount);
            }
        });

        Logger.Info($"Сжатие завершено: Успешно={successCount}, Ошибок={errorCount}");
    }

    private static void PrintCompressionStats()
    {
        var inputSize = GetSize("input");
        var compressedSize = GetSize("compressed");
        var ratio = (1 - (double)compressedSize / inputSize) * 100;

        Logger.Info($"Input: {FormatBytes(inputSize)} | Compressed: {FormatBytes(compressedSize)}");
        Logger.Info($"Compression ratio: {ratio:F2}%");

        long GetSize(string path)
        {
            return Directory.GetFiles(path, "*", SearchOption.AllDirectories)
                .Sum(f => new FileInfo(f).Length);
        }

        string FormatBytes(long bytes)
        {
            var suffixIndex = 0;
            double size = bytes;

            while (size >= 1024 && suffixIndex < Suffixes.Length - 1)
            {
                size /= 1024;
                suffixIndex++;
            }

            return $"{size:0.##} {Suffixes[suffixIndex]}";
        }
    }

    private static IEnumerable<string> SortFilesByNumber(IEnumerable<string> files)
    {
        var regex = new Regex(@"(?:^|\D)(\d+)(?:\D|$)", RegexOptions.Compiled);

        return files
            .OrderBy(file =>
            {
                var match = regex.Match(Path.GetFileNameWithoutExtension(file));
                if (match.Success && int.TryParse(match.Groups[1].Value, out var number))
                    return number;

                return int.MaxValue;
            })
            .ThenBy(file => file)
            .ToList();
    }

    private static async Task TranslateFiles()
    {
        foreach (var file in _compressedFiles)
        {
            FilesQueue.Enqueue(file);
        }

        var tasks = new List<Task>();
        for (var i = 0; i < _threadsCount; i++)
        {
            var workerId = i + 1;
            tasks.Add(Task.Run(() => TranslateWorker(workerId)));
        }

        await Task.WhenAll(tasks);
        Logger.Info("Все файлы обработаны");
    }

    private static async Task TranslateWorker(int workerId)
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true,
            Args =
            [
                "--disable-blink-features=AutomationControlled",
                "--mute-audio",
                "--headless=new"
            ]
        });

        await using var browserContext = await browser.NewContextAsync(new BrowserNewContextOptions
        {
            UserAgent =
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/136.0.0.0 Safari/537.36",
            ViewportSize = new ViewportSize
            {
                Height = 3000,
                Width = 3000
            }
        });

        var page = await browserContext.NewPageAsync();
        await page.GotoAsync("https://scan-translator.com/ru/manga-translator");

        Logger.Info($"Поток {workerId}: Инициализирован");

        while (FilesQueue.TryDequeue(out var file))
        {
            var success = false;
            var attempts = 0;
            var maxAttempts = ProxyManager.GetAvailableCount();
            var triedProxies = new HashSet<string>(); // Прокси, которые уже пробовали для этого файла

            if (maxAttempts == 0)
            {
                Logger.Error($"Поток {workerId}: Нет доступных прокси для файла {Path.GetFileName(file)}, пропускаем");
                continue;
            }

            while (!success && attempts < maxAttempts)
            {
                var proxyInfo = ProxyManager.GetAvailableProxy(triedProxies);
                if (proxyInfo == null)
                {
                    Logger.Warn($"Поток {workerId}: Нет неиспользованных прокси для файла {Path.GetFileName(file)}");
                    break;
                }

                attempts++;
                triedProxies.Add(proxyInfo.ProxyString); // Запоминаем что эту прокси уже пробовали

                try
                {
                    Logger.Info(
                        $"Поток {workerId}: Обработка файла {Path.GetFileName(file)} через {proxyInfo.ProxyString} (попытка {attempts}/{maxAttempts})");

                    success = await ProcessFile(workerId, page, file, proxyInfo);

                    if (success)
                    {
                        var processed = Interlocked.Increment(ref _processedFiles);
                        Logger.Info($"""

                                     -------------------------------------------------
                                     Обработано файлов: {processed} из {_compressedFiles.Length}
                                     Доступно прокси: {ProxyManager.GetAvailableCount()}
                                     -------------------------------------------------
                                     """);
                    }
                    else
                    {
                        // Небольшая задержка перед следующей попыткой
                        await Task.Delay(500);
                    }
                }
                catch (Exception ex)
                {
                    Logger.Error($"Поток {workerId}: Ошибка при обработке файла {Path.GetFileName(file)}: {ex.Message}");
                    await page.UnrouteAsync("**/api/translate");
                    await Task.Delay(1000); // Задержка после ошибки
                }
            }

            if (!success)
            {
                Logger.Error($"Поток {workerId}: ФАЙЛ НЕ ПЕРЕВЕДЕН: {Path.GetFileName(file)} после {attempts} попыток с {triedProxies.Count} разными прокси");
            }
        }

        await browserContext.CloseAsync();
        await browser.CloseAsync();
        Logger.Info($"Поток {workerId}: Завершил работу");
    }

    private static async Task<bool> ProcessFile(int workerId, IPage page, string file, ProxyInfo proxyInfo)
    {
        var completeRoute = false;
        var currentProxyInfo = proxyInfo;
        var responseContent = "";
        var isTranslationSuccessful = false;

        await page.RouteAsync("**/api/translate", async route =>
        {
            try
            {
                using var client = new HttpClient(new HttpClientHandler
                {
                    UseCookies = false,
                    UseProxy = true,
                    Proxy = currentProxyInfo.WebProxy,
                    AutomaticDecompression = DecompressionMethods.All
                });
                client.Timeout = TimeSpan.FromSeconds(100);

                using var request = new HttpRequestMessage(HttpMethod.Post, route.Request.Url);
                foreach (var requestHeader in route.Request.Headers.Where(requestHeader =>
                             requestHeader.Key.ToLower() is not ("accept-encoding" or "content-length"
                                 or "content-type")))
                    request.Headers.Add(requestHeader.Key, requestHeader.Value);

                request.Content = new StringContent(
                    route.Request.PostData ?? throw new InvalidOperationException(),
                    Encoding.UTF8,
                    route.Request.Headers["content-type"]);

                Logger.Info($"Поток {workerId}: Отправка запроса на сервер");
                using var response = await client.SendAsync(request);
                responseContent = await response.Content.ReadAsStringAsync();
                Logger.Info($"Поток {workerId}: Ответ: {response.StatusCode} {responseContent}");

                // Проверяем ответ на ошибки
                try
                {
                    var translationResponse =
                        JsonSerializer.Deserialize<TranslationResponse>(responseContent);

                    if (translationResponse != null)
                    {
                        // Проверка на VPN ошибку
                        if (translationResponse.StatusCode == 403 &&
                            translationResponse.Message?.Contains("VPN") == true)
                        {
                            ProxyManager.MarkAsInvalid(currentProxyInfo.ProxyString, "VPN detected");
                        }
                        // Проверка на credits
                        else if (translationResponse.Credits == 0)
                        {
                            ProxyManager.MarkAsUnavailable(currentProxyInfo.ProxyString);
                        }
                        // Проверка успешности перевода
                        else if (translationResponse.IsSuccessful())
                        {
                            isTranslationSuccessful = true;
                        }
                    }
                }
                catch
                {
                    // Игнорируем ошибки парсинга
                }

                await route.FulfillAsync(new RouteFulfillOptions
                {
                    Status = (int)response.StatusCode,
                    ContentType = response.Content.Headers.ContentType?.ToString(),
                    Body = responseContent
                });
            }
            catch (Exception ex)
            {
                Logger.Error($"Поток {workerId}: Ошибка при обработке запроса: {ex.Message}");
                throw;
            }
            finally
            {
                completeRoute = true;
            }
        });

        // Очистка данных
        await page.EvaluateAsync("localStorage.clear();");
        await page.EvaluateAsync("sessionStorage.clear();");
        await page.Context.ClearCookiesAsync();
        await page.Context.ClearPermissionsAsync();
        await page.ReloadAsync();
        await page.SelectOptionAsync(
            "#__nuxt > div > main > section > div.flex.flex-col.mb-4 > div > div > select", "ru");
        await page.SetInputFilesAsync("input[type=\"file\"]", file);

        // Ждем ответа
        for (var i = 0; i < 1000 && !completeRoute; i++)
            await Task.Delay(100);

        await Task.Delay(1000);

        // Проверяем результат перевода
        var element = await page.QuerySelectorAsync("div.top-0:nth-child(3)");

        await page.UnrouteAsync("**/api/translate");

        // Проверяем успешность перевода через ответ API
        if (!isTranslationSuccessful)
        {
            try
            {
                var translationResponse = JsonSerializer.Deserialize<TranslationResponse>(responseContent);
                if (translationResponse != null)
                {
                    if (translationResponse.StatusCode == 403 && translationResponse.Message?.Contains("VPN") == true)
                    {
                        Logger.Warn($"Поток {workerId}: Прокси {proxyInfo.ProxyString} заблокирована (VPN), пробуем другую прокси");
                        return false;
                    }

                    if (translationResponse.Credits == 0)
                    {
                        Logger.Warn($"Поток {workerId}: Прокси {proxyInfo.ProxyString} исчерпала credits, пробуем другую прокси");
                        return false;
                    }
                }
            }
            catch
            {
                // Игнорируем ошибки парсинга
            }

            Logger.Warn($"Поток {workerId}: Файл {Path.GetFileName(file)} не был переведен через прокси {proxyInfo.ProxyString} (ошибка API), пробуем другую");
            return false;
        }

        // Дополнительная проверка наличия элемента на странице
        if (element == null)
        {
            Logger.Warn($"Поток {workerId}: Файл {Path.GetFileName(file)} переведен, но элемент не найден на странице, пробуем другую прокси");
            return false;
        }

        // Сохраняем файл (может быть с переводом или без, если текста не было)
        await element.ScreenshotAsync(new ElementHandleScreenshotOptions
        {
            Path = $"output/{Path.GetFileNameWithoutExtension(file)}.png",
            Type = ScreenshotType.Png
        });

        // Проверяем сколько текста было переведено
        try
        {
            var translationResponse = JsonSerializer.Deserialize<TranslationResponse>(responseContent);
            if (translationResponse?.Translations != null)
            {
                var translationsCount = translationResponse.Translations.Length;
                if (translationsCount > 0)
                {
                    Logger.Info($"Поток {workerId}: Файл переведен ({translationsCount} фрагментов) и сохранен в output/{Path.GetFileNameWithoutExtension(file)}.png");
                }
                else
                {
                    Logger.Info($"Поток {workerId}: Файл обработан (текст не найден) и сохранен в output/{Path.GetFileNameWithoutExtension(file)}.png");
                }
            }
        }
        catch
        {
            Logger.Info($"Поток {workerId}: Файл сохранен в output/{Path.GetFileNameWithoutExtension(file)}.png");
        }

        return true;
    }
}
