using System.Text.Json;
using NLog;
using ScanTranslatorAbuse.Models;

namespace ScanTranslatorAbuse.Services;

public class SettingsManager
{
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();
    private const string SettingsFile = "settings.json";

    public Settings LoadSettings()
    {
        if (!File.Exists(SettingsFile))
        {
            _logger.Warn($"Файл {SettingsFile} не найден, создается с настройками по умолчанию");
            var defaultSettings = new Settings
            {
                Threads = 5,
                IsRotateMode = false,
                CompressionQuality = 70,
                CompressionSpeed = 6,
                SkipCompression = false
            };
            SaveSettings(defaultSettings);
            return defaultSettings;
        }

        try
        {
            var json = File.ReadAllText(SettingsFile);
            var settings = JsonSerializer.Deserialize<Settings>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                WriteIndented = true
            });

            if (settings == null)
            {
                _logger.Error("Не удалось десериализовать настройки, используются значения по умолчанию");
                return new Settings();
            }

            _logger.Info($"Настройки загружены: Потоков={settings.Threads}, Rotate={settings.IsRotateMode}, Качество={settings.CompressionQuality}, Скорость={settings.CompressionSpeed}");
            return settings;
        }
        catch (Exception ex)
        {
            _logger.Error($"Ошибка при загрузке настроек: {ex.Message}. Используются значения по умолчанию");
            return new Settings();
        }
    }

    public void SaveSettings(Settings settings)
    {
        try
        {
            var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions
            {
                WriteIndented = true
            });
            File.WriteAllText(SettingsFile, json);
            _logger.Info($"Настройки сохранены в {SettingsFile}");
        }
        catch (Exception ex)
        {
            _logger.Error($"Ошибка при сохранении настроек: {ex.Message}");
        }
    }
}
