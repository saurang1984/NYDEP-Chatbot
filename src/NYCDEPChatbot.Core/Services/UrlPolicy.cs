using Microsoft.Extensions.Options;
using NYCDEPChatbot.Core.Options;

namespace NYCDEPChatbot.Core.Services;

public enum UrlClassification
{
    /// <summary>Not part of the approved knowledge source.</summary>
    Disallowed,

    /// <summary>An approved DEP HTML page.</summary>
    Page,

    /// <summary>An allowlisted downloadable document (only valid when linked from an approved page).</summary>
    Document,

    /// <summary>A short link that may redirect into the approved section; the final URL must be re-validated.</summary>
    Redirect,
}

/// <summary>
/// Single source of truth for which URLs belong to the approved NYC DEP knowledge source.
/// Used by the crawler (what may be fetched) and by citation validation (what may be cited).
/// </summary>
public sealed class UrlPolicy
{
    private static readonly HashSet<string> PageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        string.Empty, ".page", ".html", ".htm", ".shtml",
    };

    private readonly KnowledgeSourceOptions _options;
    private readonly HashSet<string> _hosts;

    public UrlPolicy(IOptions<KnowledgeSourceOptions> options)
    {
        _options = options.Value;
        _hosts = new HashSet<string>(_options.AllowedHosts.Append(_options.CanonicalHost), StringComparer.OrdinalIgnoreCase);
    }

    public Uri StartUri => new(_options.StartUrl);

    /// <summary>
    /// Canonicalizes a URL: https scheme, canonical host, no fragment, no query string,
    /// lower-case path for comparison, and default document normalisation.
    /// Returns null for URLs that cannot be canonicalized (mailto:, javascript:, malformed).
    /// </summary>
    public string? Canonicalize(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri)
        {
            return null;
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            return null;
        }

        var host = uri.Host.ToLowerInvariant();
        if (_hosts.Contains(host))
        {
            host = _options.CanonicalHost.ToLowerInvariant();
        }

        var path = Uri.UnescapeDataString(uri.AbsolutePath);
        if (string.IsNullOrEmpty(path))
        {
            path = "/";
        }

        // Collapse duplicate slashes and normalise trailing "index" documents.
        while (path.Contains("//", StringComparison.Ordinal))
        {
            path = path.Replace("//", "/", StringComparison.Ordinal);
        }

        path = path.ToLowerInvariant();
        if (path.Length > 1 && path.EndsWith('/'))
        {
            path = path.TrimEnd('/');
        }

        var builder = new UriBuilder(Uri.UriSchemeHttps, host) { Path = path, Port = -1 };
        return builder.Uri.AbsoluteUri;
    }

    public string? Canonicalize(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? Canonicalize(uri) : null;

    public UrlClassification Classify(Uri? uri)
    {
        var canonical = Canonicalize(uri);
        if (canonical is null)
        {
            return UrlClassification.Disallowed;
        }

        var c = new Uri(canonical);
        if (!string.Equals(c.Host, _options.CanonicalHost, StringComparison.OrdinalIgnoreCase))
        {
            return UrlClassification.Disallowed;
        }

        var path = c.AbsolutePath;
        if (_options.ExcludedPathPatterns.Any(p => path.Contains(p, StringComparison.OrdinalIgnoreCase)))
        {
            return UrlClassification.Disallowed;
        }

        var extension = Path.GetExtension(path);

        if (_options.AllowedPagePathPrefixes.Any(p => path.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
        {
            if (PageExtensions.Contains(extension))
            {
                return UrlClassification.Page;
            }

            if (_options.AllowedDocumentExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            {
                return UrlClassification.Document;
            }

            return UrlClassification.Disallowed;
        }

        if (_options.AllowedDocumentPathPrefixes.Any(p => path.StartsWith(p, StringComparison.OrdinalIgnoreCase))
            && _options.AllowedDocumentExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            return UrlClassification.Document;
        }

        if (_options.RedirectPathPrefixes.Any(p => path.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
        {
            return UrlClassification.Redirect;
        }

        return UrlClassification.Disallowed;
    }

    public UrlClassification Classify(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? Classify(uri) : UrlClassification.Disallowed;

    /// <summary>True when the URL is an approved page or allowlisted document that may be cited.</summary>
    public bool IsCitable(string? url)
    {
        var classification = Classify(url);
        return classification is UrlClassification.Page or UrlClassification.Document;
    }

    /// <summary>Derives a readable section name ("Water", "Pay My Bills") from the URL path.</summary>
    public static string DeriveSection(string canonicalUrl)
    {
        if (!Uri.TryCreate(canonicalUrl, UriKind.Absolute, out var uri))
        {
            return "General";
        }

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);

        // /site/dep/{section}/page.page  |  /assets/dep/downloads/pdf/{section}/file.pdf  |  /html/dep/html/{section}/...
        string? candidate = null;
        var depIndex = Array.FindIndex(segments, s => s.Equals("dep", StringComparison.OrdinalIgnoreCase));
        if (depIndex >= 0)
        {
            var rest = segments.Skip(depIndex + 1)
                .Where(s => !s.Contains('.') && s is not "downloads" and not "pdf" and not "html" and not "pages" and not "content")
                .ToList();
            candidate = rest.FirstOrDefault();
        }

        if (string.IsNullOrWhiteSpace(candidate))
        {
            return "General";
        }

        var words = candidate.Split('-', '_', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => char.ToUpperInvariant(w[0]) + w[1..]);
        return string.Join(' ', words);
    }
}
