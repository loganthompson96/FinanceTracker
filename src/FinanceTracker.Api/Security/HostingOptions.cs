namespace FinanceTracker.Api.Security;

/// <summary>Where the app runs: locally on 127.0.0.1, or on Render behind its TLS proxy.</summary>
public sealed record HostingOptions(int? Port, bool BehindProxy, Uri? PublicOrigin)
{
    /// <summary>Render sets RENDER, PORT and RENDER_EXTERNAL_URL for every web service.</summary>
    public static HostingOptions FromConfiguration(IConfiguration configuration)
    {
        var port = int.TryParse(configuration["PORT"], out var p) ? p : (int?)null;
        var behindProxy = !string.IsNullOrEmpty(configuration["RENDER"]);
        var url = configuration["RENDER_EXTERNAL_URL"] ?? configuration["App:PublicUrl"];
        var origin = Uri.TryCreate(url, UriKind.Absolute, out var u) ? new Uri(u.GetLeftPart(UriPartial.Authority)) : null;
        return new HostingOptions(port, behindProxy, origin);
    }

    /// <summary>
    /// Requests may come from this app's own pages: loopback when it runs locally, its public address when hosted.
    /// A hosted copy refuses loopback origins, so a page served from someone's localhost can't call it.
    /// </summary>
    public bool IsAllowedOrigin(string origin) =>
        Uri.TryCreate(origin, UriKind.Absolute, out var uri)
        && ((uri.IsLoopback && !BehindProxy) || (PublicOrigin is not null && Uri.Compare(uri, PublicOrigin, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0));
}
