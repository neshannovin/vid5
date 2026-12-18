using System.Text.Json;
using System.Text.Json.Serialization;
using BatchVideoStudio.Models;

namespace BatchVideoStudio.Services;

public sealed class SettingsDto
{
    public string OutputFolder { get; set; } = "";
    public string Resolution { get; set; } = "1080x1920";
    public int Width { get; set; } = 1080;
    public int Height { get; set; } = 1920;
    public int Fps { get; set; } = 30;
    public EncoderKind Encoder { get; set; } = EncoderKind.Auto;
    public QualityLevel Quality { get; set; } = QualityLevel.Balanced;
    public AudioMode Audio { get; set; } = AudioMode.Original;
    public int Parallel { get; set; }
    public bool LowPriority { get; set; } = true;
    public string Suffix { get; set; } = "_edited";
    public bool RandomStart { get; set; } = true;
    public bool AutoDetect { get; set; } = true;
    public AssignMode Mode { get; set; } = AssignMode.Mixed;
    public double TileWidth { get; set; } = 230;
    public double[]? SharedCrop { get; set; }
}

public sealed class ProjectSourceDto
{
    public string Path { get; set; } = "";
    public double[]? UserCrop { get; set; }
    public string? Manual { get; set; }
}

public sealed class ProjectDto
{
    public int Version { get; set; } = 2;
    public List<ProjectSourceDto> Sources { get; set; } = new();
    public List<string> Replacements { get; set; } = new();
    public SettingsDto Settings { get; set; } = new();
}

public static class Storage
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string SettingsPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BatchVideoStudio", "settings.json");

    public static SettingsDto LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                return JsonSerializer.Deserialize<SettingsDto>(File.ReadAllText(SettingsPath), Options) ?? new SettingsDto();
            }
        }
        catch
        {
            // corrupted settings: start fresh
        }
        return new SettingsDto();
    }

    public static void SaveSettings(SettingsDto settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings, Options));
        }
        catch
        {
            // not critical
        }
    }

    public static void SaveProject(string path, ProjectDto project) =>
        File.WriteAllText(path, JsonSerializer.Serialize(project, Options));

    public static ProjectDto LoadProject(string path) =>
        JsonSerializer.Deserialize<ProjectDto>(File.ReadAllText(path), Options)
        ?? throw new InvalidDataException("فایل پروژه خالی یا نامعتبر است.");
}
