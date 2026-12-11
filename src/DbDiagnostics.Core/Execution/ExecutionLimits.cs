namespace DbDiagnostics.Core.Execution;

public sealed class ExecutionLimits
{
    public const int DefaultTimeoutSeconds = 15;
    public const int DefaultMaxRows = 100;
    public const int HardMaxRows = 10_000;

    public int CommandTimeoutSeconds { get; set; } = DefaultTimeoutSeconds;

    public int MaxRows { get; set; } = DefaultMaxRows;

    /// <summary>Characters kept per text cell of a sample; longer values are cut and marked.</summary>
    public int MaxCellLength { get; set; } = 4096;

    /// <summary>Characters a whole sample may hold; reading stops (marked truncated) once it is spent.</summary>
    public int MaxResultCharacters { get; set; } = 1_000_000;

    public const int MaxTimeoutSeconds = 3600;

    /// <summary>The configured timeout, clamped to 1 s .. 1 h.</summary>
    public int TimeoutSeconds => Math.Clamp(CommandTimeoutSeconds, 1, MaxTimeoutSeconds);

    public TimeSpan CommandTimeout => TimeSpan.FromSeconds(TimeoutSeconds);

    /// <summary>Clamps a caller-requested row count to the configured and hard limits.</summary>
    public int EffectiveRowLimit(int? requested)
    {
        var configured = Math.Clamp(MaxRows, 1, HardMaxRows);
        return requested is > 0 ? Math.Min(requested.Value, configured) : configured;
    }
}
