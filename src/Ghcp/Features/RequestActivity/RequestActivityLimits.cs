namespace Ghcp.Features.RequestActivity;

/// <summary>Bounded metadata limits shared by the store, sanitizers and dashboard writers.</summary>
public static class RequestActivityLimits
{
    public const int MaxMethodLength = 12;
    public const int MaxModelIdLength = 128;
    public const int MaxTagLength = 64;
    public const int MaxErrorCategoryLength = 64;
    public const int MaxDynamicEffectLength = 128;
}
