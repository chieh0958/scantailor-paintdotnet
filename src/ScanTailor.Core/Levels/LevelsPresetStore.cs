using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScanTailor.Core.Levels;

/// <summary>
/// Scanner-style Levels preset categories.
/// </summary>
public enum LevelsPresetCategory
{
    Text = 0,   // 文字
    Mixed = 1,  // 圖文
    Photo = 2,  // 照片
    Manual = 3  // 手動
}

/// <summary>
/// Factory scanner preset defaults and persisted user preset storage.
/// </summary>
public static class LevelsPresets
{
    public static string GetDisplayName(LevelsPresetCategory category) => category switch
    {
        LevelsPresetCategory.Text => "文字",
        LevelsPresetCategory.Mixed => "圖文",
        LevelsPresetCategory.Photo => "照片",
        LevelsPresetCategory.Manual => "手動",
        _ => "手動"
    };

    public static string GetDescription(LevelsPresetCategory category) => category switch
    {
        LevelsPresetCategory.Text => "純文字文件／講義：漂白紙張底色與背透 (白點 205)、加深字跡黑度 (黑點 55, γ 1.15)",
        LevelsPresetCategory.Mixed => "圖文混排／雜誌：淨化紙張白底 (白點 225) 與文字黑度 (黑點 28)，保留插圖中間調細節 (γ 1.00)",
        LevelsPresetCategory.Photo => "照片／插畫原稿：柔和延伸黑白動態範圍 (8 ~ 247) 並微幅提亮暗部細節 (γ 0.92)",
        LevelsPresetCategory.Manual => "手動自訂色階：出廠預設為無調整 (0 / 1.00 / 255)，可自由儲存個人化參數",
        _ => string.Empty
    };

    /// <summary>
    /// Returns the factory-default LevelsSettings for the specified category.
    /// Restoring defaults affects ONLY the requested category.
    /// </summary>
    public static LevelsSettings GetFactoryDefault(LevelsPresetCategory category) => category switch
    {
        // 文字: whiten paper >= 205 -> 255, deepen toner <= 55 -> 0, firm up character strokes (gamma 1.15)
        LevelsPresetCategory.Text => LevelsSettings.Uniform(inLow: 55, inHigh: 205, gamma: 1.15, outLow: 0, outHigh: 255),

        // 圖文: clean paper >= 225 -> 255, crisp ink <= 28 -> 0, linear midtones (gamma 1.00) for embedded figures/charts
        LevelsPresetCategory.Mixed => LevelsSettings.Uniform(inLow: 28, inHigh: 225, gamma: 1.00, outLow: 0, outHigh: 255),

        // 照片: gentle headroom/footroom stretch (8..247) + subtle shadow lift (gamma 0.92 in Paint.NET convention)
        LevelsPresetCategory.Photo => LevelsSettings.Uniform(inLow: 8, inHigh: 247, gamma: 0.92, outLow: 0, outHigh: 255),

        // 手動: neutral identity (0..255, gamma 1.00)
        _ => LevelsSettings.Identity
    };

    public static bool IsNamedScannerPreset(LevelsPresetCategory category) =>
        category is LevelsPresetCategory.Text or LevelsPresetCategory.Mixed or LevelsPresetCategory.Photo;
}

public sealed class LevelsPresetCollection
{
    public LevelsPresetCategory ActiveCategory { get; set; } = LevelsPresetCategory.Text;
    public LevelsSettings Text { get; set; } = LevelsPresets.GetFactoryDefault(LevelsPresetCategory.Text);
    public LevelsSettings Mixed { get; set; } = LevelsPresets.GetFactoryDefault(LevelsPresetCategory.Mixed);
    public LevelsSettings Photo { get; set; } = LevelsPresets.GetFactoryDefault(LevelsPresetCategory.Photo);
    public LevelsSettings Manual { get; set; } = LevelsPresets.GetFactoryDefault(LevelsPresetCategory.Manual);

    public static LevelsPresetCollection CreateFactoryDefaults() => new()
    {
        ActiveCategory = LevelsPresetCategory.Text,
        Text = LevelsPresets.GetFactoryDefault(LevelsPresetCategory.Text),
        Mixed = LevelsPresets.GetFactoryDefault(LevelsPresetCategory.Mixed),
        Photo = LevelsPresets.GetFactoryDefault(LevelsPresetCategory.Photo),
        Manual = LevelsPresets.GetFactoryDefault(LevelsPresetCategory.Manual)
    };

    public LevelsPresetCollection Clone() => new()
    {
        ActiveCategory = ActiveCategory,
        Text = Text.Sanitize(),
        Mixed = Mixed.Sanitize(),
        Photo = Photo.Sanitize(),
        Manual = Manual.Sanitize()
    };

    public LevelsSettings GetPreset(LevelsPresetCategory category) => (category switch
    {
        LevelsPresetCategory.Text => Text,
        LevelsPresetCategory.Mixed => Mixed,
        LevelsPresetCategory.Photo => Photo,
        LevelsPresetCategory.Manual => Manual,
        _ => Manual
    }).Sanitize();

    public void SetPreset(LevelsPresetCategory category, LevelsSettings settings)
    {
        LevelsSettings clean = settings.Sanitize();
        switch (category)
        {
            case LevelsPresetCategory.Text:
                Text = clean;
                break;
            case LevelsPresetCategory.Mixed:
                Mixed = clean;
                break;
            case LevelsPresetCategory.Photo:
                Photo = clean;
                break;
            default:
                Manual = clean;
                break;
        }
    }

    public LevelsSettings GetActiveSettings() => GetPreset(ActiveCategory);

    public void RestoreCategoryToFactoryDefault(LevelsPresetCategory category)
    {
        SetPreset(category, LevelsPresets.GetFactoryDefault(category));
    }

    public void SanitizeInPlace()
    {
        if (!Enum.IsDefined(ActiveCategory))
        {
            ActiveCategory = LevelsPresetCategory.Text;
        }
        Text = (Text ?? LevelsPresets.GetFactoryDefault(LevelsPresetCategory.Text)).Sanitize();
        Mixed = (Mixed ?? LevelsPresets.GetFactoryDefault(LevelsPresetCategory.Mixed)).Sanitize();
        Photo = (Photo ?? LevelsPresets.GetFactoryDefault(LevelsPresetCategory.Photo)).Sanitize();
        Manual = (Manual ?? LevelsPresets.GetFactoryDefault(LevelsPresetCategory.Manual)).Sanitize();
    }
}

public static class LevelsPresetStore
{
    private static readonly object FileLock = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string GetDefaultStorePath()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData))
        {
            appData = Path.GetTempPath();
        }
        return Path.Combine(appData, "ScanTailorPdnEffect", "levels-presets.json");
    }

    public static LevelsPresetCollection LoadOrDefault() => LoadFromFile(GetDefaultStorePath());

    public static void Save(LevelsPresetCollection collection) => SaveToFile(GetDefaultStorePath(), collection);

    public static LevelsPresetCollection LoadFromFile(string path)
    {
        lock (FileLock)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return LevelsPresetCollection.CreateFactoryDefaults();
                }

                string json = File.ReadAllText(path);
                LevelsPresetCollection? loaded = JsonSerializer.Deserialize<LevelsPresetCollection>(json, JsonOptions);
                if (loaded == null)
                {
                    return LevelsPresetCollection.CreateFactoryDefaults();
                }

                loaded.SanitizeInPlace();
                return loaded;
            }
            catch
            {
                return LevelsPresetCollection.CreateFactoryDefaults();
            }
        }
    }

    public static void SaveToFile(string path, LevelsPresetCollection collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        collection.SanitizeInPlace();

        lock (FileLock)
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(collection, JsonOptions);
            string tempPath = path + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, path, overwrite: true);
        }
    }
}
