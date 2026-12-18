using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using BatchVideoStudio.Models;
using BatchVideoStudio.Services;
using Microsoft.Win32;

namespace BatchVideoStudio.ViewModels;

/// <summary>Implemented by the main view model; the preview canvas reports mouse edits through it.</summary>
public interface ICropEditor
{
    /// <param name="single">true when Ctrl is held: only this video is changed.</param>
    void ApplyCrop(SourceVideo video, CropRect crop, bool single);

    void EndCropEdit();
}

public sealed class MainViewModel : ObservableObject, ICropEditor
{
    private const string AppTitle = "Batch Video Studio";

    private readonly Dispatcher _ui;
    private readonly SemaphoreSlim _loadGate = new(3);
    private readonly Random _rng = new();
    private readonly List<ReplacementClip> _bag = new();
    private HashSet<EncoderKind> _availableEncoders = new() { EncoderKind.X264 };
    private CancellationTokenSource? _exportCts;
    private CropRect _shared = CropRect.Default;
    private bool _userEditedShared;
    private string? _projectPath;

    private AssignMode _mode = AssignMode.Mixed;
    private bool _randomStart = true;
    private bool _autoDetect = true;
    private string _outputFolder;
    private string _resolution = "1080x1920";
    private int _outputWidth = 1080;
    private int _outputHeight = 1920;
    private int _fps = 30;
    private EncoderKind _encoder = EncoderKind.Auto;
    private QualityLevel _quality = QualityLevel.Balanced;
    private AudioMode _audio = AudioMode.Original;
    private int _parallel;
    private bool _lowPriority = true;
    private string _suffix = "_edited";
    private double _tileWidth = 230;
    private bool _isExporting;
    private bool _isDetecting;
    private double _overallProgress;
    private string _progressText = "آماده. ویدیوهای اصلی و کلیپ‌های جایگزین را اضافه کنید.";
    private string _encoderStatus = "در حال بررسی شتاب‌دهنده‌های سخت‌افزاری…";

    public MainViewModel()
    {
        _ui = Application.Current.Dispatcher;
        _outputFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "BatchVideoStudio");

        AddSourcesCommand = new RelayCommand(AddSourcesDialog, () => IsIdle);
        AddSourceFolderCommand = new RelayCommand(AddSourceFolderDialog, () => IsIdle);
        ClearSourcesCommand = new RelayCommand(ClearSources, () => IsIdle && Sources.Count > 0);
        RemoveVideoCommand = new RelayCommand(p => RemoveVideo(p as SourceVideo), _ => IsIdle);
        AddReplacementsCommand = new RelayCommand(AddReplacementsDialog, () => IsIdle);
        AddReplacementFolderCommand = new RelayCommand(AddReplacementFolderDialog, () => IsIdle);
        RemoveReplacementCommand = new RelayCommand(p => RemoveReplacement(p as ReplacementClip), p => IsIdle && p is ReplacementClip);
        ClearReplacementsCommand = new RelayCommand(ClearReplacements, () => IsIdle && Replacements.Count > 0);
        RerollCommand = new RelayCommand(RebuildPlan, () => IsIdle && Replacements.Count > 0);
        PresetBelowTextCommand = new RelayCommand(() => ApplyPreset(CropRect.CutBelowSubtitle), () => IsIdle);
        PresetAboveHeadCommand = new RelayCommand(() => ApplyPreset(CropRect.CutAboveHead), () => IsIdle);
        DetectAllCommand = new RelayCommand(DetectAll, () => IsIdle && !IsDetecting && Sources.Count > 0);
        ResetAllCustomCommand = new RelayCommand(ResetAllCustom, () => IsIdle && Sources.Any(s => s.IsCustom));
        ResetVideoCropCommand = new RelayCommand(p => ResetVideoCrop(p as SourceVideo), _ => IsIdle);
        BrowseOutputCommand = new RelayCommand(BrowseOutput, () => IsIdle);
        OpenOutputCommand = new RelayCommand(OpenOutput);
        StartExportCommand = new RelayCommand(StartExport, () => IsIdle && Sources.Count > 0 && Replacements.Count > 0);
        CancelExportCommand = new RelayCommand(CancelExport, () => IsExporting);
        SaveProjectCommand = new RelayCommand(SaveProject, () => IsIdle);
        OpenProjectCommand = new RelayCommand(OpenProject, () => IsIdle);

        ApplySettings(Storage.LoadSettings());
    }

    // ------------------------------------------------------------------ collections
    public ObservableCollection<SourceVideo> Sources { get; } = new();
    public ObservableCollection<ReplacementClip> Replacements { get; } = new();
    public ObservableCollection<ReplacementClip> ReplacementChoices { get; } = new() { ReplacementClip.Auto };
    public ObservableCollection<string> Log { get; } = new();

    // ------------------------------------------------------------------ options
    public IReadOnlyList<Option<AssignMode>> ModeOptions { get; } = new Option<AssignMode>[]
    {
        new("تصادفی (بدون تکرار تا وقتی همه کلیپ‌ها استفاده شوند)", AssignMode.Random),
        new("به ترتیب چرخشی", AssignMode.Cycle),
        new("انتخاب دستی برای هر ویدیو", AssignMode.Manual),
        new("ترکیبی: انتخاب‌های دستی ثابت، بقیه تصادفی", AssignMode.Mixed),
    };

    public IReadOnlyList<Option<string>> ResolutionOptions { get; } = new Option<string>[]
    {
        new("1080 × 1920 · عمودی Full HD", "1080x1920"),
        new("720 × 1280 · عمودی HD (سریع‌تر)", "720x1280"),
        new("480 × 854 · اندازه نمونه‌ها (سریع‌ترین)", "480x854"),
        new("1080 × 1080 · مربع", "1080x1080"),
        new("1920 × 1080 · افقی", "1920x1080"),
        new("سفارشی", "custom"),
    };

    public IReadOnlyList<Option<EncoderKind>> EncoderOptions { get; } = new Option<EncoderKind>[]
    {
        new("خودکار (سریع‌ترین گزینه موجود)", EncoderKind.Auto),
        new("کارت گرافیک NVIDIA (NVENC)", EncoderKind.Nvenc),
        new("گرافیک Intel (Quick Sync)", EncoderKind.Qsv),
        new("کارت گرافیک AMD (AMF)", EncoderKind.Amf),
        new("پردازنده (x264)", EncoderKind.X264),
    };

    public IReadOnlyList<Option<QualityLevel>> QualityOptions { get; } = new Option<QualityLevel>[]
    {
        new("سریع", QualityLevel.Fast),
        new("متعادل (پیشنهادی)", QualityLevel.Balanced),
        new("کیفیت بالا", QualityLevel.High),
    };

    public IReadOnlyList<Option<AudioMode>> AudioOptions { get; } = new Option<AudioMode>[]
    {
        new("صدای ویدیوی اصلی (بدون تغییر)", AudioMode.Original),
        new("صدای کلیپ جایگزین", AudioMode.Replacement),
        new("بدون صدا", AudioMode.None),
    };

    public IReadOnlyList<Option<int>> ParallelOptions { get; } = new Option<int>[]
    {
        new("خودکار", 0), new("۱", 1), new("۲", 2), new("۳", 3), new("۴", 4), new("۶", 6), new("۸", 8),
    };

    // ------------------------------------------------------------------ commands
    public RelayCommand AddSourcesCommand { get; }
    public RelayCommand AddSourceFolderCommand { get; }
    public RelayCommand ClearSourcesCommand { get; }
    public RelayCommand RemoveVideoCommand { get; }
    public RelayCommand AddReplacementsCommand { get; }
    public RelayCommand AddReplacementFolderCommand { get; }
    public RelayCommand RemoveReplacementCommand { get; }
    public RelayCommand ClearReplacementsCommand { get; }
    public RelayCommand RerollCommand { get; }
    public RelayCommand PresetBelowTextCommand { get; }
    public RelayCommand PresetAboveHeadCommand { get; }
    public RelayCommand DetectAllCommand { get; }
    public RelayCommand ResetAllCustomCommand { get; }
    public RelayCommand ResetVideoCropCommand { get; }
    public RelayCommand BrowseOutputCommand { get; }
    public RelayCommand OpenOutputCommand { get; }
    public RelayCommand StartExportCommand { get; }
    public RelayCommand CancelExportCommand { get; }
    public RelayCommand SaveProjectCommand { get; }
    public RelayCommand OpenProjectCommand { get; }

    // ------------------------------------------------------------------ bindable state
    public AssignMode SelectedMode
    {
        get => _mode;
        set
        {
            if (Set(ref _mode, value)) RebuildPlan();
        }
    }

    public bool RandomStart { get => _randomStart; set => Set(ref _randomStart, value); }
    public bool AutoDetect { get => _autoDetect; set => Set(ref _autoDetect, value); }
    public string OutputFolder { get => _outputFolder; set => Set(ref _outputFolder, value ?? ""); }

    public string Resolution
    {
        get => _resolution;
        set
        {
            if (!Set(ref _resolution, value ?? "custom")) return;
            if (TryParseResolution(_resolution, out int w, out int h))
            {
                OutputWidth = w;
                OutputHeight = h;
            }
            OnPropertyChanged(nameof(IsCustomResolution));
        }
    }

    public bool IsCustomResolution => _resolution == "custom";

    public int OutputWidth
    {
        get => _outputWidth;
        set => Set(ref _outputWidth, Math.Clamp(value - value % 2, 240, 7680));
    }

    public int OutputHeight
    {
        get => _outputHeight;
        set => Set(ref _outputHeight, Math.Clamp(value - value % 2, 240, 7680));
    }

    public int Fps { get => _fps; set => Set(ref _fps, Math.Clamp(value, 10, 120)); }
    public EncoderKind Encoder { get => _encoder; set => Set(ref _encoder, value); }
    public QualityLevel Quality { get => _quality; set => Set(ref _quality, value); }
    public AudioMode Audio { get => _audio; set => Set(ref _audio, value); }
    public int Parallel { get => _parallel; set => Set(ref _parallel, Math.Clamp(value, 0, 16)); }
    public bool LowPriority { get => _lowPriority; set => Set(ref _lowPriority, value); }
    public string Suffix { get => _suffix; set => Set(ref _suffix, value ?? ""); }
    public double TileWidth { get => _tileWidth; set => Set(ref _tileWidth, Math.Clamp(value, 150, 460)); }
    public string EncoderStatus { get => _encoderStatus; private set => Set(ref _encoderStatus, value); }

    public bool IsExporting
    {
        get => _isExporting;
        private set
        {
            if (Set(ref _isExporting, value))
            {
                OnPropertyChanged(nameof(IsIdle));
                RelayCommand.Refresh();
            }
        }
    }

    public bool IsIdle => !_isExporting;

    public bool IsDetecting
    {
        get => _isDetecting;
        private set
        {
            if (Set(ref _isDetecting, value)) RelayCommand.Refresh();
        }
    }

    public double OverallProgress { get => _overallProgress; private set => Set(ref _overallProgress, value); }
    public string ProgressText { get => _progressText; private set => Set(ref _progressText, value); }

    public string SourceCountText => $"{Sources.Count} ویدیوی اصلی";
    public string ReplacementCountText => $"{Replacements.Count} کلیپ جایگزین";

    public string CustomCountText
    {
        get
        {
            int n = Sources.Count(s => s.IsCustom);
            return n == 0 ? "همه ویدیوها از کادر مشترک استفاده می‌کنند." : $"{n} ویدیو کادر تکی دارند (کادر نارنجی).";
        }
    }

    // shared crop, as edge percentages for the sliders
    public double SharedTop { get => Math.Round(_shared.Y * 100, 2); set => SetShared(_shared.WithTop(value / 100.0), true); }
    public double SharedBottom { get => Math.Round(_shared.Bottom * 100, 2); set => SetShared(_shared.WithBottom(value / 100.0), true); }
    public double SharedLeft { get => Math.Round(_shared.X * 100, 2); set => SetShared(_shared.WithLeft(value / 100.0), true); }
    public double SharedRight { get => Math.Round(_shared.Right * 100, 2); set => SetShared(_shared.WithRight(value / 100.0), true); }

    // ------------------------------------------------------------------ startup / shutdown
    public async Task InitializeAsync()
    {
        try
        {
            _ = FFmpegPaths.FFmpeg;
            _ = FFmpegPaths.FFprobe;
        }
        catch (Exception ex)
        {
            EncoderStatus = "FFmpeg پیدا نشد.";
            ShowError(ex.Message);
            return;
        }

        try
        {
            _availableEncoders = await Task.Run(() => EncoderProbe.DetectAsync());
        }
        catch
        {
            _availableEncoders = new HashSet<EncoderKind> { EncoderKind.X264 };
        }
        var hw = _availableEncoders.Where(k => k != EncoderKind.X264).Select(EncoderProbe.DisplayName).ToList();
        EncoderStatus = hw.Count > 0
            ? "شتاب‌دهنده سخت‌افزاری فعال: " + string.Join("، ", hw)
            : "شتاب‌دهنده سخت‌افزاری پیدا نشد؛ از پردازنده با تنظیمات سریع استفاده می‌شود.";
        AppendLog(EncoderStatus);
    }

    public bool ConfirmClose()
    {
        if (IsExporting)
        {
            var answer = MessageBox.Show("خروجی‌گیری در حال انجام است. لغو شود و برنامه بسته شود؟", AppTitle,
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No, RtlOptions);
            if (answer != MessageBoxResult.Yes) return false;
            _exportCts?.Cancel();
        }
        Storage.SaveSettings(CaptureSettings());
        return true;
    }

    // ------------------------------------------------------------------ sources
    private void AddSourcesDialog()
    {
        var d = new OpenFileDialog { Title = "انتخاب ویدیوهای اصلی", Filter = MediaTools.FileDialogFilter, Multiselect = true };
        if (d.ShowDialog() == true) _ = AddSourcesAsync(d.FileNames);
    }

    private void AddSourceFolderDialog()
    {
        var d = new OpenFolderDialog { Title = "پوشه ویدیوهای اصلی" };
        if (d.ShowDialog() == true) _ = AddSourcesAsync(MediaTools.ExpandPaths(new[] { d.FolderName }));
    }

    public async Task AddSourcesAsync(IEnumerable<string> paths)
    {
        var added = CreateSources(paths);
        if (added.Count == 0) return;
        AppendLog($"{added.Count} ویدیوی اصلی اضافه شد.");
        await LoadSourcesAsync(added, AutoDetect);
    }

    private List<SourceVideo> CreateSources(IEnumerable<string> paths)
    {
        var existing = new HashSet<string>(Sources.Select(s => s.Path), StringComparer.OrdinalIgnoreCase);
        var added = new List<SourceVideo>();
        foreach (var p in paths)
        {
            if (!MediaTools.IsVideoFile(p) || !existing.Add(p)) continue;
            var v = new SourceVideo(p);
            v.ClearCustom(_shared);
            v.ManualChanged = OnManualChanged;
            Sources.Add(v);
            added.Add(v);
        }
        if (added.Count > 0)
        {
            PlanMissing();
            UpdateCounts();
        }
        return added;
    }

    private async Task LoadSourcesAsync(List<SourceVideo> videos, bool detect)
    {
        if (videos.Count == 0) return;
        await Task.WhenAll(videos.Select(v => LoadSourceAsync(v, detect)));
        AppendLog(detect ? "خواندن و تشخیص کادر ویدیوها تمام شد." : "خواندن ویدیوها تمام شد.");
    }

    private async Task LoadSourceAsync(SourceVideo v, bool detect)
    {
        await _loadGate.WaitAsync();
        try
        {
            var info = await Task.Run(() => MediaTools.ProbeAsync(v.Path));
            v.Info = info;
            v.Thumbnail = await Task.Run(() => MediaTools.GrabFrameAsync(v.Path, info.Duration * 0.18, 360));
            v.Status = "آماده";
            if (detect) await DetectOneAsync(v);
        }
        catch (Exception ex)
        {
            v.Status = "خطا در خواندن فایل";
            v.HasError = true;
            AppendLog($"✘ {v.FileName}: {ex.Message}");
        }
        finally
        {
            _loadGate.Release();
        }
    }

    private void RemoveVideo(SourceVideo? v)
    {
        if (v == null) return;
        Sources.Remove(v);
        UpdateCounts();
    }

    private void ClearSources()
    {
        var answer = MessageBox.Show("همه ویدیوهای اصلی از فهرست حذف شوند؟", AppTitle,
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No, RtlOptions);
        if (answer != MessageBoxResult.Yes) return;
        Sources.Clear();
        UpdateCounts();
        AppendLog("فهرست ویدیوهای اصلی پاک شد.");
    }

    // ------------------------------------------------------------------ replacements
    private void AddReplacementsDialog()
    {
        var d = new OpenFileDialog { Title = "انتخاب کلیپ‌های جایگزین", Filter = MediaTools.FileDialogFilter, Multiselect = true };
        if (d.ShowDialog() == true) _ = AddReplacementsAsync(d.FileNames);
    }

    private void AddReplacementFolderDialog()
    {
        var d = new OpenFolderDialog { Title = "پوشه کلیپ‌های جایگزین" };
        if (d.ShowDialog() == true) _ = AddReplacementsAsync(MediaTools.ExpandPaths(new[] { d.FolderName }));
    }

    public async Task AddReplacementsAsync(IEnumerable<string> paths)
    {
        var added = CreateReplacements(paths);
        if (added.Count == 0) return;
        AppendLog($"{added.Count} کلیپ جایگزین اضافه شد.");
        await LoadReplacementsAsync(added);
    }

    private List<ReplacementClip> CreateReplacements(IEnumerable<string> paths)
    {
        var existing = new HashSet<string>(Replacements.Select(r => r.Path), StringComparer.OrdinalIgnoreCase);
        var added = new List<ReplacementClip>();
        foreach (var p in paths)
        {
            if (!MediaTools.IsVideoFile(p) || !existing.Add(p)) continue;
            var c = new ReplacementClip(p);
            Replacements.Add(c);
            ReplacementChoices.Add(c);
            added.Add(c);
        }
        if (added.Count > 0)
        {
            _bag.Clear();
            PlanMissing();
            UpdateCounts();
        }
        return added;
    }

    private async Task LoadReplacementsAsync(List<ReplacementClip> clips)
    {
        if (clips.Count == 0) return;
        await Task.WhenAll(clips.Select(LoadReplacementAsync));
    }

    private async Task LoadReplacementAsync(ReplacementClip c)
    {
        await _loadGate.WaitAsync();
        try
        {
            var info = await Task.Run(() => MediaTools.ProbeAsync(c.Path));
            c.Info = info;
            c.Thumbnail = await Task.Run(() => MediaTools.GrabFrameAsync(c.Path, Math.Min(1.0, info.Duration / 2), 360));
            c.Status = "آماده";
        }
        catch (Exception ex)
        {
            c.Status = "خطا در خواندن فایل";
            AppendLog($"✘ {c.FileName}: {ex.Message}");
        }
        finally
        {
            _loadGate.Release();
        }
    }

    private void RemoveReplacement(ReplacementClip? clip)
    {
        if (clip == null || clip.IsAuto) return;
        foreach (var v in Sources)
        {
            if (ReferenceEquals(v.ManualReplacement, clip)) v.SetManualSilently(ReplacementClip.Auto);
            if (ReferenceEquals(v.PlannedReplacement, clip)) v.PlannedReplacement = null;
        }
        Replacements.Remove(clip);
        ReplacementChoices.Remove(clip);
        _bag.Remove(clip);
        PlanMissing();
        UpdateCounts();
    }

    private void ClearReplacements()
    {
        foreach (var v in Sources)
        {
            v.SetManualSilently(ReplacementClip.Auto);
            v.PlannedReplacement = null;
        }
        Replacements.Clear();
        ReplacementChoices.Clear();
        ReplacementChoices.Add(ReplacementClip.Auto);
        _bag.Clear();
        UpdateCounts();
    }

    // ------------------------------------------------------------------ assignment plan
    private ReplacementClip? NextRandom()
    {
        if (Replacements.Count == 0) return null;
        if (_bag.Count == 0)
        {
            // shuffled bag: every clip is used once before any clip repeats
            _bag.AddRange(Replacements.OrderBy(_ => _rng.Next()));
        }
        var clip = _bag[^1];
        _bag.RemoveAt(_bag.Count - 1);
        return clip;
    }

    private void PlanOne(SourceVideo v, int index)
    {
        var manual = v.ManualReplacement is { IsAuto: false } m && Replacements.Contains(m) ? m : null;
        v.PlannedReplacement = _mode switch
        {
            AssignMode.Random => NextRandom(),
            AssignMode.Cycle => Replacements.Count > 0 ? Replacements[index % Replacements.Count] : null,
            AssignMode.Manual => manual,
            _ => manual ?? NextRandom(),
        };
    }

    private void RebuildPlan()
    {
        _bag.Clear();
        for (int i = 0; i < Sources.Count; i++) PlanOne(Sources[i], i);
    }

    private void PlanMissing()
    {
        for (int i = 0; i < Sources.Count; i++)
        {
            var v = Sources[i];
            if (v.PlannedReplacement == null || !Replacements.Contains(v.PlannedReplacement)) PlanOne(v, i);
        }
    }

    private void OnManualChanged(SourceVideo v)
    {
        if (v.ManualReplacement is { IsAuto: false } && _mode is AssignMode.Random or AssignMode.Cycle)
        {
            // a clip picked by hand must be honoured: switch to mixed without reshuffling the others
            _mode = AssignMode.Mixed;
            OnPropertyChanged(nameof(SelectedMode));
            AppendLog("روش تخصیص به «ترکیبی» تغییر کرد تا انتخاب دستی اعمال شود.");
        }
        PlanOne(v, Sources.IndexOf(v));
    }

    // ------------------------------------------------------------------ crop editing
    private void SetShared(CropRect crop, bool byUser)
    {
        crop = crop.Normalize();
        if (byUser) _userEditedShared = true;
        _shared = crop;
        foreach (var v in Sources)
        {
            if (!v.IsCustom) v.EffectiveCrop = crop;
        }
        OnPropertyChanged(nameof(SharedTop));
        OnPropertyChanged(nameof(SharedBottom));
        OnPropertyChanged(nameof(SharedLeft));
        OnPropertyChanged(nameof(SharedRight));
    }

    public void ApplyCrop(SourceVideo video, CropRect crop, bool single)
    {
        if (IsExporting) return;
        if (single)
        {
            video.SetCustom(crop.Normalize(), CustomKind.User);
            video.DetectedCut = null;
        }
        else
        {
            if (video.IsCustom)
            {
                video.ClearCustom(_shared);
                video.DetectedCut = null;
            }
            SetShared(crop, true);
        }
    }

    public void EndCropEdit()
    {
        UpdateCounts();
        RelayCommand.Refresh();
    }

    private void ApplyPreset(double cutY)
    {
        SetShared(CropRect.FromEdges(_shared.X, cutY, _shared.Right, 1.0), true);
        AppendLog($"کادر مشترک: شروع ناحیه جایگزین از {cutY * 100:0.0}٪ ارتفاع.");
    }

    private void ResetVideoCrop(SourceVideo? v)
    {
        if (v == null) return;
        v.ClearCustom(_shared);
        v.DetectedCut = null;
        UpdateCounts();
    }

    private void ResetAllCustom()
    {
        foreach (var v in Sources)
        {
            v.ClearCustom(_shared);
            v.DetectedCut = null;
        }
        UpdateCounts();
        AppendLog("همه ویدیوها به کادر مشترک برگشتند.");
    }

    private async Task DetectOneAsync(SourceVideo v)
    {
        if (v.Info is not { } info) return;
        v.DetectionNote = "در حال تشخیص کادر…";
        LayoutResult? r;
        try
        {
            r = await Task.Run(() => LayoutDetector.DetectAsync(v.Path, info));
        }
        catch
        {
            r = null;
        }
        if (r == null)
        {
            v.DetectedCut = null;
            v.DetectionNote = "تشخیص: مرز مطمئنی پیدا نشد (کادر مشترک)";
        }
        else
        {
            v.DetectedCut = r.CutY;
            v.DetectionNote = r.HasSubtitle
                ? $"تشخیص: زیر متن · {r.CutY * 100:0.0}٪"
                : $"تشخیص: بالای سر شخص · {r.CutY * 100:0.0}٪";
        }
        RecomputeAutoCrops();
    }

    /// <summary>
    /// The most common detected cut becomes the shared frame (unless the user has
    /// edited it); videos whose own cut differs get an automatic individual frame.
    /// </summary>
    private void RecomputeAutoCrops()
    {
        var cuts = Sources.Where(v => v.DetectedCut.HasValue).Select(v => v.DetectedCut!.Value).ToList();
        if (cuts.Count == 0) return;

        if (!_userEditedShared)
        {
            double common = cuts
                .GroupBy(c => Math.Round(c * 200))
                .OrderByDescending(g => g.Count())
                .ThenByDescending(g => g.Key)
                .First()
                .Average();
            if (Math.Abs(common - _shared.Y) > 0.0005)
            {
                SetShared(CropRect.FromEdges(_shared.X, common, _shared.Right, _shared.Bottom), false);
            }
        }

        foreach (var v in Sources)
        {
            if (v.Custom == CustomKind.User) continue;
            if (v.DetectedCut is double cut && Math.Abs(cut - _shared.Y) > 0.008)
            {
                v.SetCustom(CropRect.FromEdges(_shared.X, cut, _shared.Right, _shared.Bottom), CustomKind.Auto);
            }
            else if (v.Custom == CustomKind.Auto)
            {
                v.ClearCustom(_shared);
            }
        }
        UpdateCounts();
    }

    private async void DetectAll()
    {
        var list = Sources.Where(v => v.Info != null).ToList();
        if (list.Count == 0) return;
        _userEditedShared = false;
        foreach (var v in list)
        {
            if (v.Custom == CustomKind.Auto) v.ClearCustom(_shared);
        }
        IsDetecting = true;
        AppendLog("تشخیص خودکار کادر برای همه ویدیوها…");
        try
        {
            await Task.WhenAll(list.Select(async v =>
            {
                await _loadGate.WaitAsync();
                try
                {
                    await DetectOneAsync(v);
                }
                finally
                {
                    _loadGate.Release();
                }
            }));
        }
        finally
        {
            IsDetecting = false;
        }
        AppendLog("تشخیص خودکار تمام شد.");
    }

    // ------------------------------------------------------------------ output
    private void BrowseOutput()
    {
        var d = new OpenFolderDialog { Title = "پوشه ذخیره خروجی‌ها" };
        if (Directory.Exists(OutputFolder)) d.InitialDirectory = OutputFolder;
        if (d.ShowDialog() == true) OutputFolder = d.FolderName;
    }

    private void OpenOutput()
    {
        try
        {
            Directory.CreateDirectory(OutputFolder);
            Process.Start(new ProcessStartInfo { FileName = OutputFolder, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    private async void StartExport()
    {
        if (IsExporting) return;
        if (Sources.Count == 0) { ShowWarning("ابتدا ویدیوهای اصلی را اضافه کنید."); return; }
        if (Replacements.Count == 0) { ShowWarning("ابتدا حداقل یک کلیپ جایگزین اضافه کنید."); return; }
        if (string.IsNullOrWhiteSpace(OutputFolder)) { ShowWarning("پوشه ذخیره خروجی را انتخاب کنید."); return; }
        if (Sources.Any(s => s.Info == null && !s.HasError) || Replacements.Any(r => r.Info == null && r.Status != "خطا در خواندن فایل"))
        {
            ShowWarning("هنوز بعضی فایل‌ها در حال خواندن هستند. چند لحظه صبر کنید.");
            return;
        }

        PlanMissing();
        int missing = Sources.Count(s => s.Info != null && !s.HasError && s.PlannedReplacement?.Info == null);
        if (missing > 0)
        {
            ShowWarning($"برای {missing} ویدیو کلیپ جایگزین قابل استفاده تعیین نشده است.\n" +
                        "در حالت دستی برای هر ویدیو یک کلیپ انتخاب کنید یا روش «ترکیبی» را بزنید.");
            return;
        }

        var encoder = Encoder == EncoderKind.Auto ? EncoderProbe.Best(_availableEncoders) : Encoder;
        if (encoder != EncoderKind.X264 && !_availableEncoders.Contains(encoder))
        {
            AppendLog($"⚠ {EncoderProbe.DisplayName(encoder)} روی این سیستم در دسترس نیست؛ از پردازنده استفاده می‌شود.");
            encoder = EncoderKind.X264;
        }
        int cores = Math.Max(1, Environment.ProcessorCount);
        int parallel = Parallel > 0
            ? Parallel
            : encoder == EncoderKind.X264 ? Math.Clamp(cores / 4, 1, 4) : Math.Clamp(cores / 4, 2, 3);
        int threads = Math.Clamp(cores / parallel, 1, encoder == EncoderKind.X264 ? 16 : 4);

        var settings = new ExportSettings
        {
            Width = OutputWidth,
            Height = OutputHeight,
            Fps = Fps,
            Encoder = encoder,
            Quality = Quality,
            Audio = Audio,
            Parallel = parallel,
            ThreadsPerJob = threads,
            LowPriority = LowPriority,
        };

        var jobs = new List<ExportJob>();
        try
        {
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var v in Sources)
            {
                if (v.HasError || v.Info is not { } info || v.PlannedReplacement is not { Info: { } rinfo } rep) continue;
                bool loop = rinfo.Duration < info.Duration + 0.05;
                double start = 0;
                if (!loop && RandomStart)
                {
                    double spare = rinfo.Duration - info.Duration - 0.25;
                    if (spare > 0.5) start = Math.Round(_rng.NextDouble() * spare, 2);
                }
                jobs.Add(new ExportJob
                {
                    SourcePath = v.Path,
                    SourceInfo = info,
                    ReplacementPath = rep.Path,
                    ReplacementInfo = rinfo,
                    Crop = v.EffectiveCrop,
                    ReplacementStart = start,
                    LoopReplacement = loop,
                    OutputPath = OutputNaming.Reserve(OutputFolder, v.Path, Suffix, reserved),
                    Tag = v,
                });
                v.Progress = 0;
                v.State = JobState.Waiting;
                v.Status = "در صف";
            }
        }
        catch (Exception ex)
        {
            ShowError("آماده‌سازی خروجی ناموفق بود:\n" + ex.Message);
            return;
        }
        if (jobs.Count == 0)
        {
            ShowWarning("ویدیوی قابل پردازشی وجود ندارد.");
            return;
        }

        IsExporting = true;
        OverallProgress = 0;
        var cts = new CancellationTokenSource();
        _exportCts = cts;
        var fractions = new double[jobs.Count];
        var index = new Dictionary<ExportJob, int>();
        for (int i = 0; i < jobs.Count; i++) index[jobs[i]] = i;
        double totalDuration = Math.Max(0.001, jobs.Sum(j => j.SourceInfo.Duration));
        int finished = 0;
        var sw = Stopwatch.StartNew();

        AppendLog($"شروع خروجی‌گیری {jobs.Count} ویدیو · {EncoderProbe.DisplayName(encoder)} · {parallel} پردازش همزمان · {OutputWidth}×{OutputHeight}");
        ProgressText = "در حال شروع…";

        void UpdateOverall()
        {
            double done = 0;
            for (int i = 0; i < jobs.Count; i++) done += fractions[i] * jobs[i].SourceInfo.Duration;
            double p = Math.Clamp(done / totalDuration, 0, 1);
            OverallProgress = p * 100;
            double elapsed = sw.Elapsed.TotalSeconds;
            string eta = p > 0.02 ? MediaTools.FormatDuration(elapsed * (1 - p) / p) : "…";
            ProgressText = string.Format(CultureInfo.InvariantCulture,
                "{0:0}٪ · {1} از {2} فایل · زمان سپری‌شده {3} · باقی‌مانده حدود {4}",
                p * 100, finished, jobs.Count, MediaTools.FormatDuration(elapsed), eta);
        }

        void OnProgress(ExportJob job, double f, double speed)
        {
            _ui.InvokeAsync(() =>
            {
                if (job.Tag is SourceVideo v && v.State == JobState.Running)
                {
                    v.Progress = f * 100;
                    v.Status = speed > 0
                        ? string.Format(CultureInfo.InvariantCulture, "{0:0}٪ · سرعت {1:0.0}x", f * 100, speed)
                        : string.Format(CultureInfo.InvariantCulture, "{0:0}٪", f * 100);
                }
                fractions[index[job]] = f;
                UpdateOverall();
            });
        }

        void OnState(ExportJob job, JobState state, string? error)
        {
            _ui.InvokeAsync(() =>
            {
                if (job.Tag is not SourceVideo v) return;
                v.State = state;
                switch (state)
                {
                    case JobState.Running:
                        v.Status = "در حال پردازش…";
                        break;
                    case JobState.Done:
                        v.Progress = 100;
                        v.Status = "ذخیره شد ✓";
                        fractions[index[job]] = 1;
                        finished++;
                        AppendLog("✔ " + Path.GetFileName(job.OutputPath));
                        break;
                    case JobState.Failed:
                        v.Status = "خطا در خروجی";
                        finished++;
                        AppendLog($"✘ {v.FileName}: {error}");
                        break;
                    case JobState.Cancelled:
                        v.Status = "لغو شد";
                        break;
                }
                UpdateOverall();
            });
        }

        ExportEngine.Summary summary;
        try
        {
            var engine = new ExportEngine(settings, msg => _ui.InvokeAsync(() => AppendLog(msg)));
            summary = await engine.RunAsync(jobs, OnProgress, OnState, cts.Token);
        }
        catch (Exception ex)
        {
            AppendLog("✘ " + ex.Message);
            summary = new ExportEngine.Summary(0, jobs.Count, false);
        }

        // let queued UI updates run before the summary
        await _ui.InvokeAsync(() => { }, DispatcherPriority.Background);
        _exportCts = null;
        cts.Dispose();
        IsExporting = false;

        foreach (var j in jobs)
        {
            if (j.Tag is SourceVideo v && v.State == JobState.Waiting && summary.Cancelled) v.Status = "لغو شد";
        }

        string total = MediaTools.FormatDuration(sw.Elapsed.TotalSeconds);
        if (summary.Cancelled)
        {
            ProgressText = $"لغو شد · {summary.Succeeded} فایل ذخیره شد.";
            AppendLog("خروجی‌گیری لغو شد.");
            return;
        }
        if (summary.Failed == 0) OverallProgress = 100;
        ProgressText = $"تمام شد: {summary.Succeeded} موفق، {summary.Failed} ناموفق · زمان کل {total}";
        AppendLog(ProgressText);
        if (summary.Failed == 0)
        {
            MessageBox.Show($"{summary.Succeeded} ویدیو در این پوشه ذخیره شد:\n{OutputFolder}\n\nزمان کل: {total}",
                AppTitle, MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK, RtlOptions);
        }
        else
        {
            ShowWarning($"{summary.Succeeded} ویدیو ذخیره شد و {summary.Failed} مورد با خطا روبه‌رو شد.\nجزئیات در گزارش پایین صفحه است.");
        }
    }

    private void CancelExport()
    {
        if (_exportCts == null) return;
        _exportCts.Cancel();
        ProgressText = "در حال لغو…";
    }

    // ------------------------------------------------------------------ project & settings
    private SettingsDto CaptureSettings() => new()
    {
        OutputFolder = OutputFolder,
        Resolution = Resolution,
        Width = OutputWidth,
        Height = OutputHeight,
        Fps = Fps,
        Encoder = Encoder,
        Quality = Quality,
        Audio = Audio,
        Parallel = Parallel,
        LowPriority = LowPriority,
        Suffix = Suffix,
        RandomStart = RandomStart,
        AutoDetect = AutoDetect,
        Mode = SelectedMode,
        TileWidth = TileWidth,
        SharedCrop = _shared.ToEdges(),
    };

    private void ApplySettings(SettingsDto s)
    {
        if (!string.IsNullOrWhiteSpace(s.OutputFolder)) OutputFolder = s.OutputFolder;
        Resolution = ResolutionOptions.Any(o => o.Value == s.Resolution) ? s.Resolution : "1080x1920";
        if (IsCustomResolution)
        {
            OutputWidth = s.Width;
            OutputHeight = s.Height;
        }
        Fps = s.Fps;
        Encoder = s.Encoder;
        Quality = s.Quality;
        Audio = s.Audio;
        Parallel = s.Parallel;
        LowPriority = s.LowPriority;
        Suffix = s.Suffix;
        RandomStart = s.RandomStart;
        AutoDetect = s.AutoDetect;
        SelectedMode = s.Mode;
        TileWidth = s.TileWidth;
        SetShared(CropRect.FromEdgesArray(s.SharedCrop, CropRect.Default), false);
    }

    private void SaveProject()
    {
        string? path = _projectPath;
        if (path == null)
        {
            var d = new SaveFileDialog
            {
                Title = "ذخیره پروژه",
                Filter = "پروژه Batch Video Studio|*.bvsproj",
                FileName = "project.bvsproj",
            };
            if (d.ShowDialog() != true) return;
            path = d.FileName;
        }
        var dto = new ProjectDto
        {
            Settings = CaptureSettings(),
            Replacements = Replacements.Select(r => r.Path).ToList(),
            Sources = Sources.Select(v => new ProjectSourceDto
            {
                Path = v.Path,
                UserCrop = v.Custom == CustomKind.User ? v.OwnCrop.ToEdges() : null,
                Manual = v.ManualReplacement is { IsAuto: false } m ? m.Path : null,
            }).ToList(),
        };
        try
        {
            Storage.SaveProject(path, dto);
            _projectPath = path;
            AppendLog("پروژه ذخیره شد: " + path);
        }
        catch (Exception ex)
        {
            ShowError("ذخیره پروژه ناموفق بود:\n" + ex.Message);
        }
    }

    private async void OpenProject()
    {
        var d = new OpenFileDialog { Title = "باز کردن پروژه", Filter = "پروژه Batch Video Studio|*.bvsproj|JSON|*.json" };
        if (d.ShowDialog() != true) return;
        ProjectDto dto;
        try
        {
            dto = Storage.LoadProject(d.FileName);
        }
        catch (Exception ex)
        {
            ShowError("فایل پروژه قابل خواندن نیست:\n" + ex.Message);
            return;
        }

        Sources.Clear();
        Replacements.Clear();
        ReplacementChoices.Clear();
        ReplacementChoices.Add(ReplacementClip.Auto);
        _bag.Clear();
        ApplySettings(dto.Settings);
        _userEditedShared = dto.Settings.SharedCrop != null;
        _projectPath = d.FileName;

        var reps = CreateReplacements(dto.Replacements.Where(File.Exists));
        var srcs = CreateSources(dto.Sources.Select(s => s.Path).Where(File.Exists));
        var byPath = new Dictionary<string, ProjectSourceDto>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in dto.Sources) byPath.TryAdd(s.Path, s);
        foreach (var v in srcs)
        {
            if (!byPath.TryGetValue(v.Path, out var s)) continue;
            if (s.UserCrop != null) v.SetCustom(CropRect.FromEdgesArray(s.UserCrop, _shared), CustomKind.User);
            if (s.Manual != null)
            {
                var m = Replacements.FirstOrDefault(r => string.Equals(r.Path, s.Manual, StringComparison.OrdinalIgnoreCase));
                if (m != null) v.SetManualSilently(m);
            }
        }
        RebuildPlan();
        UpdateCounts();
        int missingFiles = dto.Sources.Count - srcs.Count + dto.Replacements.Count - reps.Count;
        AppendLog("پروژه باز شد: " + d.FileName + (missingFiles > 0 ? $" ({missingFiles} فایل پیدا نشد)" : ""));
        await Task.WhenAll(LoadReplacementsAsync(reps), LoadSourcesAsync(srcs, AutoDetect));
    }

    // ------------------------------------------------------------------ helpers
    private const MessageBoxOptions RtlOptions = MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign;

    private void UpdateCounts()
    {
        OnPropertyChanged(nameof(SourceCountText));
        OnPropertyChanged(nameof(ReplacementCountText));
        OnPropertyChanged(nameof(CustomCountText));
        RelayCommand.Refresh();
    }

    public void AppendLog(string message)
    {
        Log.Add($"{DateTime.Now:HH:mm:ss}  {message}");
        while (Log.Count > 500) Log.RemoveAt(0);
    }

    private static void ShowWarning(string message) =>
        MessageBox.Show(message, AppTitle, MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK, RtlOptions);

    private static void ShowError(string message) =>
        MessageBox.Show(message, AppTitle, MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK, RtlOptions);

    private static bool TryParseResolution(string value, out int w, out int h)
    {
        w = h = 0;
        var parts = value.Split('x');
        return parts.Length == 2 &&
               int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out w) &&
               int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out h);
    }
}
