using System.Security.Cryptography;
using System.Text;

namespace NoteFusion.Infrastructure.Geo;

/// <summary>
/// The shared secret Cloudflare's request-header Transform Rule stamps on every request it forwards
/// (<c>Edge__CloudflareSecret</c>, deploy variable <c>EDGE_CLOUDFLARE_SECRET</c>). A Cloudflare address alone proves
/// nothing: a Worker or WARP sends from Cloudflare's ranges straight to the origin. Only a request that also carries
/// this secret has been through our own zone's rule, so only then may the address read step one hop left.
/// </summary>
public sealed class EdgeSettings
{
    public const string Header = "X-NF-Edge";

    /// <summary>Empty switches the whole thing off: the chain is read exactly as it was before Cloudflare.</summary>
    public string? CloudflareSecret { get; set; }

    /// <summary>True only when a secret is configured and the header carries exactly it (constant-time compare).</summary>
    public bool Vouches(string? header)
    {
        if (string.IsNullOrEmpty(CloudflareSecret) || string.IsNullOrEmpty(header))
            return false;

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(header), Encoding.UTF8.GetBytes(CloudflareSecret));
    }
}
