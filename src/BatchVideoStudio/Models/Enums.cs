namespace BatchVideoStudio.Models;

public enum AssignMode { Random, Cycle, Manual, Mixed }

public enum QualityLevel { Fast, Balanced, High }

public enum AudioMode { Original, Replacement, None }

public enum EncoderKind { Auto, Nvenc, Qsv, Amf, X264 }

public enum CustomKind { None, Auto, User }

public enum JobState { Waiting, Running, Done, Failed, Cancelled }

/// <summary>Item for combo boxes: shows <see cref="Label"/>, carries <see cref="Value"/>.</summary>
public sealed record Option<T>(string Label, T Value)
{
    public override string ToString() => Label;
}
