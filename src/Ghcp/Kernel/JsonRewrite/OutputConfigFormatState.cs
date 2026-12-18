namespace Ghcp.Kernel.JsonRewrite;

/// <summary>Presence state of the effective `output_config.format` after the legacy upgrade.</summary>
public enum OutputConfigFormatState
{
    Absent,
    Null,
    Present,
}
