namespace LiteWebApp.Shared.Filtering;

/// <summary>
/// Fast, zero-extension domain & asset filter for low-end devices.
/// Blocks common ad networks, analytics trackers, and optional heavy web fonts.
/// </summary>
public static class TrackerBlockList
{
    private static readonly HashSet<string> BlockedDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        // Google Ads & Analytics
        "doubleclick.net",
        "googlesyndication.com",
        "googleadservices.com",
        "google-analytics.com",
        "googletagmanager.com",
        "googletagservices.com",
        "adservice.google.com",
        "pagead2.googlesyndication.com",
        "fundingchoicesmessages.google.com",

        // Meta / Social Trackers
        "connect.facebook.net",
        "an.facebook.com",
        "pixel.facebook.com",
        "ads-twitter.com",
        "static.ads-twitter.com",
        "analytics.twitter.com",
        "analytics.tiktok.com",
        "ads.linkedin.com",
        "px.ads.linkedin.com",
        "snap.licdn.com",

        // Microsoft / Bing / Clarity / Telemetry
        "bat.bing.com",
        "clarity.ms",
        "c.bing.com",
        "ads.msn.com",

        // Major Ad Exchanges & Trackers
        "amazon-adsystem.com",
        "adnxs.com",
        "criteo.com",
        "criteo.net",
        "taboola.com",
        "outbrain.com",
        "pubmatic.com",
        "rubiconproject.com",
        "openx.net",
        "casalemedia.com",
        "smartadserver.com",
        "advertising.com",
        "adform.net",
        "adroll.com",
        "quantserve.com",
        "scorecardresearch.com",
        "chartbeat.com",
        "chartbeat.net",
        "hotjar.com",
        "hotjar.io",
        "mixpanel.com",
        "segment.io",
        "segment.com",
        "amplitude.com",
        "fullstory.com",
        "mouseflow.com",
        "crazyegg.com",
        "newrelic.com",
        "nr-data.net",
        "sentry.io",
        "browser-intake-datadoghq.com",
        "bugsnag.com",
        "onesignal.com",
        "omtrdc.net",
        "demdex.net",
        "2mdn.net",
        "moatads.com",
        "doubleverify.com",
        "adsafeprotected.com",
        "yieldmo.com",
        "sharethrough.com",
        "mediavine.com",
        "adthrive.com",
        "popads.net",
        "propellerads.com",
        "mgid.com",
        "revcontent.com",
        "zemanta.com",
        "branch.io",
        "appsflyer.com",
        "adjust.com"
    };

    private static readonly string[] FontExtensions = [".woff2", ".woff", ".ttf", ".otf", ".eot"];

    public static bool ShouldBlock(Uri uri, bool blockTrackers, bool blockWebFonts)
    {
        if (uri.Scheme is not ("http" or "https"))
        {
            return false;
        }

        if (blockTrackers && IsBlockedHost(uri.Host))
        {
            return true;
        }

        if (blockWebFonts)
        {
            var path = uri.AbsolutePath;
            foreach (var ext in FontExtensions)
            {
                if (path.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            if (uri.Host.Equals("fonts.gstatic.com", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsBlockedHost(string host)
    {
        if (string.IsNullOrEmpty(host))
        {
            return false;
        }

        if (BlockedDomains.Contains(host))
        {
            return true;
        }

        // Suffix walk (e.g. a.b.doubleclick.net -> b.doubleclick.net -> doubleclick.net)
        int dotIndex = host.IndexOf('.');
        while (dotIndex > 0 && dotIndex < host.Length - 1)
        {
            var parent = host[(dotIndex + 1)..];
            if (BlockedDomains.Contains(parent))
            {
                return true;
            }
            dotIndex = host.IndexOf('.', dotIndex + 1);
        }

        return false;
    }
}
