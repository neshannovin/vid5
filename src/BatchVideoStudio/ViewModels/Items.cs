using System.Windows.Media;
using BatchVideoStudio.Models;
using BatchVideoStudio.Services;

namespace BatchVideoStudio.ViewModels;

public sealed class ReplacementClip : ObservableObject
{
    /// <summary>Sentinel item shown first in every per-video combo box.</summary>
    public static readonly ReplacementClip Auto = new("", isAuto: true);

    private MediaInfo? _info;
    private ImageSource? _thumbnail;
    private string _status = "در حال خواندن…";

    public ReplacementClip(string path, bool isAuto = false)
    {
        Path = path;
        IsAuto = isAuto;
    }

    public string Path { get; }
    public bool IsAuto { get; }
    public string FileName => IsAuto ? "خودکار (طبق روش تخصیص)" : System.IO.Path.GetFileName(Path);

    public MediaInfo? Info
    {
        get => _info;
        set
        {
            if (Set(ref _info, value)) OnPropertyChanged(nameof(Details));
        }
    }

    public ImageSource? Thumbnail { get => _thumbnail; set => Set(ref _thumbnail, value); }

    public string Status { get => _status; set { if (Set(ref _status, value)) OnPropertyChanged(nameof(Details)); } }

    public string Details => Info is { } i
        ? $"{MediaTools.FormatDuration(i.Duration)} · {i.Width}×{i.Height}"
        : Status;

    public override string ToString() => FileName;
}

public sealed class SourceVideo : ObservableObject
{
    private MediaInfo? _info;
    private ImageSource? _thumbnail;
    private CropRect _effectiveCrop = CropRect.Default;
    private CropRect _ownCrop = CropRect.Default;
    private CustomKind _custom = CustomKind.None;
    private ReplacementClip? _manual = ReplacementClip.Auto;
    private ReplacementClip? _planned;
    private double? _detectedCut;
    private string _detectionNote = "";
    private string _status = "در حال خواندن…";
    private double _progress;
    private JobState _state = JobState.Waiting;
    private bool _hasError;

    public SourceVideo(string path)
    {
        Path = path;
    }

    /// <summary>Called by the main view model when the user picks a clip for this video.</summary>
    public Action<SourceVideo>? ManualChanged { get; set; }

    public string Path { get; }
    public string FileName => System.IO.Path.GetFileName(Path);

    public MediaInfo? Info
    {
        get => _info;
        set
        {
            if (Set(ref _info, value))
            {
                OnPropertyChanged(nameof(HeightRatio));
                OnPropertyChanged(nameof(Details));
            }
        }
    }

    public double HeightRatio => Info?.HeightRatio ?? 16.0 / 9.0;

    public string Details => Info is { } i
        ? $"{MediaTools.FormatDuration(i.Duration)} · {i.Width}×{i.Height}"
        : "";

    public ImageSource? Thumbnail { get => _thumbnail; set => Set(ref _thumbnail, value); }

    /// <summary>The crop used for this video (its own one when custom, otherwise the shared one).</summary>
    public CropRect EffectiveCrop
    {
        get => _effectiveCrop;
        set
        {
            if (Set(ref _effectiveCrop, value)) OnPropertyChanged(nameof(CropText));
        }
    }

    public string CropText => EffectiveCrop.Describe();

    public CustomKind Custom
    {
        get => _custom;
        private set
        {
            if (Set(ref _custom, value))
            {
                OnPropertyChanged(nameof(IsCustom));
                OnPropertyChanged(nameof(CustomLabel));
            }
        }
    }

    public bool IsCustom => Custom != CustomKind.None;

    public string CustomLabel => Custom switch
    {
        CustomKind.User => "کادر تکی (Ctrl)",
        CustomKind.Auto => "کادر تکی (تشخیص خودکار)",
        _ => "",
    };

    public CropRect OwnCrop => _ownCrop;

    public void SetCustom(CropRect crop, CustomKind kind)
    {
        _ownCrop = crop;
        Custom = kind;
        EffectiveCrop = crop;
    }

    public void ClearCustom(CropRect shared)
    {
        Custom = CustomKind.None;
        EffectiveCrop = shared;
    }

    public ReplacementClip? ManualReplacement
    {
        get => _manual;
        set
        {
            if (Set(ref _manual, value ?? ReplacementClip.Auto)) ManualChanged?.Invoke(this);
        }
    }

    public void SetManualSilently(ReplacementClip? clip)
    {
        _manual = clip ?? ReplacementClip.Auto;
        OnPropertyChanged(nameof(ManualReplacement));
    }

    public ReplacementClip? PlannedReplacement
    {
        get => _planned;
        set
        {
            if (Set(ref _planned, value)) OnPropertyChanged(nameof(PlannedText));
        }
    }

    public string PlannedText => PlannedReplacement is { } p ? "جایگزین: " + p.FileName : "جایگزین: تعیین نشده";

    public double? DetectedCut { get => _detectedCut; set => Set(ref _detectedCut, value); }

    public string DetectionNote { get => _detectionNote; set => Set(ref _detectionNote, value); }

    public string Status { get => _status; set => Set(ref _status, value); }

    public double Progress { get => _progress; set => Set(ref _progress, value); }

    public JobState State { get => _state; set => Set(ref _state, value); }

    public bool HasError { get => _hasError; set => Set(ref _hasError, value); }

    public bool IsReady => Info != null && Thumbnail != null;
}
