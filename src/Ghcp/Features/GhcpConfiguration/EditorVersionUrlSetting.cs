using Ghcp.Platform;

namespace Ghcp.Features.GhcpConfiguration;

/// <summary>
/// `editorVersionUrl` (`GHCP_EDITOR_VERSION_URL`): the literal `off` disables the remote probe, otherwise
/// an absolute `https` URL or `http` to a loopback host. The query is allowed (the default is an AUR
/// `PKGBUILD?h=` URL); user info and fragments are not. The error never repeats the value.
/// </summary>
public static class EditorVersionUrlSetting
{
    public const string Off = "off";

    public static bool TryParse(string text, out Uri? uri, out string? error)
    {
        ArgumentNullException.ThrowIfNull(text);

        uri = null;
        error = null;

        string trimmed = text.Trim();
        if (string.Equals(trimmed, Off, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? parsed))
        {
            error = "invalid editor version URL: not an absolute URL";
            return false;
        }

        if (parsed.UserInfo.Length > 0 || parsed.Fragment.Length > 0)
        {
            error = "invalid editor version URL: user info and fragment are not allowed";
            return false;
        }

        bool https = parsed.Scheme == Uri.UriSchemeHttps;
        bool loopbackHttp = parsed.Scheme == Uri.UriSchemeHttp && OpenUrlValidation.IsLoopbackHost(parsed.Host);

        if (!https && !loopbackHttp)
        {
            error = "invalid editor version URL: https is required unless the host is loopback";
            return false;
        }

        uri = parsed;
        return true;
    }
}
