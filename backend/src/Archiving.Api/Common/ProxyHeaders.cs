using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace Archiving.Api.Common;

/// <summary>
/// Trust for <c>X-Forwarded-For</c> / <c>X-Forwarded-Proto</c> from the data centre's WAF/load balancer.
///
/// <para>Behind the balancer every connection comes from the balancer itself, so without this the audit
/// log records the WAF's address for every user. The trusted sources are configuration only
/// (<c>ForwardedHeaders:KnownProxies</c> addresses, <c>ForwardedHeaders:KnownNetworks</c> CIDRs) and there
/// is no default that trusts everyone: an unlisted source cannot spoof a user's address by sending
/// the header itself.</para>
/// </summary>
public static class ProxyHeaders
{
    public const string Section = "ForwardedHeaders";

    /// <summary>Registers the options. Returns false (and registers nothing) when no proxy is configured.</summary>
    public static bool Configure(IServiceCollection services, IConfiguration config)
    {
        var proxies = Parse(config.GetSection($"{Section}:KnownProxies").Get<string[]>(), IPAddress.Parse);
        var networks = Parse(config.GetSection($"{Section}:KnownNetworks").Get<string[]>(), s => System.Net.IPNetwork.Parse(s));
        if (proxies.Count == 0 && networks.Count == 0) return false;

        services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            // Only the listed devices; the loopback defaults are dropped so the list is exactly what is configured.
            o.KnownProxies.Clear();
            o.KnownIPNetworks.Clear();
            foreach (var p in proxies) o.KnownProxies.Add(p);
            foreach (var n in networks) o.KnownIPNetworks.Add(n);
            // One hop: the balancer appends the client; anything further left is client-supplied.
            o.ForwardLimit = 1;
        });
        return true;
    }

    private static List<T> Parse<T>(string[]? values, Func<string, T> parse)
    {
        var list = new List<T>();
        foreach (var v in values ?? [])
        {
            if (string.IsNullOrWhiteSpace(v)) continue;
            try { list.Add(parse(v.Trim())); }
            catch (FormatException ex)
            {
                throw new InvalidOperationException($"{Section}: '{v}' is not a valid address or CIDR.", ex);
            }
        }
        return list;
    }
}
