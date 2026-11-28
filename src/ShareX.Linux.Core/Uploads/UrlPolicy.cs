using System.Net;

namespace ShareX.Linux.Core.Uploads;

/// <summary>Allows HTTPS everywhere and plain HTTP only for loopback development endpoints.</summary>
public static class UrlPolicy
{
    public static bool IsAllowed(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri)
        {
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        if (uri.Scheme == Uri.UriSchemeHttps)
        {
            return true;
        }

        return uri.Scheme == Uri.UriSchemeHttp && IsLoopbackHost(uri.Host);
    }

    public static bool IsAllowed(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) && IsAllowed(uri);

    public static bool IsLoopbackHost(string host)
    {
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string bareHost = host.Trim('[', ']');
        if (!IPAddress.TryParse(bareHost, out IPAddress? address))
        {
            return false;
        }

        return IPAddress.IsLoopback(address);
    }

    public static Uri ParseAndValidate(string value, string parameterName)
    {
        if (!Uri.TryCreate(value?.Trim(), UriKind.Absolute, out Uri? uri))
        {
            throw new ArgumentException("Endpoint must be an absolute URL.", parameterName);
        }

        if (!IsAllowed(uri))
        {
            throw new ArgumentException("Endpoint must use HTTPS (plain HTTP is allowed only for loopback).", parameterName);
        }

        return uri;
    }
}
