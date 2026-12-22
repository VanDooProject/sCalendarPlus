using NodaTime;

namespace SCalenderPlus.Core.Administration;

/// <summary>A switch set by an admin (<c>feature_flags</c>); features without a row have their default.</summary>
public sealed class FeatureFlag
{
    public const int KeyMaxLength = 50;

    public string Key { get; set; } = string.Empty;

    public bool Enabled { get; set; }

    public Guid UpdatedBy { get; set; }

    public Instant UpdatedAt { get; set; }
}
