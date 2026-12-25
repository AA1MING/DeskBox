using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeskBox.Infrastructure;
using DeskBox.Models;

namespace DeskBox.Services;

public static class ConfigService
{
	private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
	{
		WriteIndented = true,
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
		Converters = { (JsonConverter)new JsonStringEnumConverter() },
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
	};

	public static AppConfig Current { get; private set; } = new AppConfig();

	// Only a successfully loaded configuration (or confirmed first use) can be saved.
    internal static bool CanSave { get; private set; }
    internal static bool HasAutoStartPreference { get; private set; }

    private static string ReadConfig()
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return File.ReadAllText(AppPaths.ConfigFile); }
            catch (IOException ex) when (ex is not FileNotFoundException && attempt < 3)
            {
                System.Threading.Thread.Sleep(100 << attempt);
            }
        }
    }

    public static void Load()
	{
        CanSave = HasAutoStartPreference = false;
        try
        {
            string json = ReadConfig();
            Current = JsonSerializer.Deserialize<AppConfig>(json, Options) ?? throw new JsonException("空配置");
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty(nameof(AppConfig.HasStarted), out _)) Current.HasStarted = true;
            HasAutoStartPreference = document.RootElement.TryGetProperty(nameof(AppConfig.AutoStart), out _);
            CanSave = true;
        }
        catch (FileNotFoundException)
        {
            Current = new AppConfig();
            CanSave = true;
        }
        catch (Exception ex)
        {
            AppPaths.Log("配置读取失败，本次禁止覆盖原配置：" + ex.Message);
            if (ex is JsonException) TryBackupBrokenConfig();
            Current = new AppConfig();
        }
		AppConfig current = Current;
        if (string.Equals(current.SortMode, "Type", StringComparison.OrdinalIgnoreCase)) current.SortMode = "Manual";
		if (string.Equals(current.Backdrop, "Mica", StringComparison.OrdinalIgnoreCase)) current.Backdrop = "Glass"; // 旧“云母”改名为“玻璃”
		if (current.Items == null)
		{
			List<DeskItem> list = (current.Items = new List<DeskItem>());
		}
	}

	private static void TryBackupBrokenConfig()
	{
		try
		{
			if (File.Exists(AppPaths.ConfigFile))
			{
				File.Copy(AppPaths.ConfigFile, AppPaths.ConfigFile + ".broken", overwrite: true);
			}
		}
		catch
		{
		}
	}

	public static void Save()
    {
        if (!CanSave || string.IsNullOrEmpty(AppPaths.BaseDir)) return;
		try
		{
			string text = AppPaths.ConfigFile + ".tmp";
			File.WriteAllText(text, JsonSerializer.Serialize(Current, Options));
			File.Move(text, AppPaths.ConfigFile, overwrite: true);
		}
		catch (Exception ex)
		{
			AppPaths.Log("配置保存失败：" + ex.Message);
		}
	}
}
