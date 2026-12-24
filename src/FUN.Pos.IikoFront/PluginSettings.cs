using System;
using System.Configuration;
using System.IO;

namespace FUN.Pos.IikoFront;

/// <summary>
/// Настройки плагина. Читаются из FUN.Pos.IikoFront.dll.config рядом со сборкой плагина.
/// </summary>
public class PluginSettings
{
    public string BaseUrl { get; private set; } = string.Empty;
    public string ApiKey { get; private set; } = string.Empty;
    public string TerminalCode { get; private set; } = string.Empty;
    public int TimeoutSeconds { get; private set; } = 4;
    public string OutboxDirectory { get; private set; } = string.Empty;

    public static PluginSettings Load()
    {
        var settings = new PluginSettings();
        var map = new ExeConfigurationFileMap
        {
            ExeConfigFilename = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FUN.Pos.IikoFront.dll.config")
        };
        var config = ConfigurationManager.OpenMappedExeConfiguration(map, ConfigurationUserLevel.None);
        var section = config.AppSettings.Settings;

        settings.BaseUrl = section["BaseUrl"]?.Value?.Trim() ?? string.Empty;
        settings.ApiKey = section["ApiKey"]?.Value?.Trim() ?? string.Empty;
        settings.TerminalCode = section["TerminalCode"]?.Value?.Trim() ?? string.Empty;
        if (int.TryParse(section["TimeoutSeconds"]?.Value, out var timeout) && timeout > 0)
        {
            settings.TimeoutSeconds = Math.Min(timeout, 30);
        }
        settings.OutboxDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "FUN.Pos.IikoFront", "outbox");

        if (string.IsNullOrEmpty(settings.BaseUrl) || string.IsNullOrEmpty(settings.ApiKey)
            || string.IsNullOrEmpty(settings.TerminalCode))
        {
            throw new InvalidOperationException(
                "FUN.Pos.IikoFront: заполните BaseUrl, ApiKey и TerminalCode в FUN.Pos.IikoFront.dll.config");
        }

        return settings;
    }
}
