using System.Net;
using System.Text.RegularExpressions;

namespace Kiosque.Services;

/// <summary>Outils HTML : texte brut, nettoyage, première image, page du lecteur.</summary>
public static partial class HtmlUtil
{
    // ------------------------------------------------------------ Texte brut

    public static string ToPlainText(string? html, int maxLength = 0)
    {
        if (string.IsNullOrWhiteSpace(html)) return string.Empty;

        var s = ScriptOrStyleBlock().Replace(html, " ");
        s = AnyTag().Replace(s, " ");
        s = WebUtility.HtmlDecode(s);
        s = Whitespace().Replace(s, " ").Trim();

        if (maxLength > 0 && s.Length > maxLength)
        {
            var cut = s.LastIndexOf(' ', maxLength);
            s = s[..(cut > maxLength / 2 ? cut : maxLength)].TrimEnd(' ', ',', ';', ':', '.', '-') + "…";
        }
        return s;
    }

    // -------------------------------------------------------------- Nettoyage

    /// <summary>
    /// Retire scripts, styles, formulaires, gestionnaires d'événements et liens javascript:.
    /// Les iframes (vidéos…) sont remplacées par un lien. Le JavaScript est de toute façon
    /// désactivé dans le lecteur : c'est une défense en profondeur.
    /// </summary>
    public static string Sanitize(string html)
    {
        var s = DangerousBlock().Replace(html, string.Empty);
        s = DangerousVoidTag().Replace(s, string.Empty);
        s = IframeOpen().Replace(s, m =>
        {
            var src = SrcAttribute().Match(m.Value);
            if (!src.Success) return string.Empty;
            var url = WebUtility.HtmlEncode(WebUtility.HtmlDecode(src.Groups[1].Value));
            if (url.StartsWith("//")) url = "https:" + url;
            return $"<p class=\"embed\"><a href=\"{url}\">▶ Ouvrir le contenu intégré</a></p>";
        });
        s = IframeClose().Replace(s, string.Empty);
        s = EventAttribute().Replace(s, string.Empty);
        s = ImgTag().Replace(s, m => FixLazyImage(m.Value));
        s = SrcsetAttribute().Replace(s, string.Empty);
        s = JavascriptUrl().Replace(s, "$1=\"#\"");
        return s;
    }

    // ---------------------------------------------------------------- Images

    /// <summary>
    /// Images à chargement différé (WordPress &amp; co) : la vraie adresse est dans data-src et src ne
    /// contient qu'un espace réservé. On remet la vraie adresse dans src.
    /// </summary>
    private static string FixLazyImage(string tag)
    {
        var lazy = LazySrcAttribute().Match(tag);
        if (!lazy.Success) return tag;
        var real = lazy.Groups[1].Value;
        var withoutSrc = SrcAttribute().Replace(tag, string.Empty, 1);
        return withoutSrc.Insert(4, $" src=\"{real}\"");
    }

    /// <summary>Première image « utile » du contenu (ignore pixels de suivi et data:).</summary>
    public static string? FirstImage(string? html, Uri? baseUri) =>
        AllImages(html, baseUri, 1).FirstOrDefault();

    /// <summary>
    /// Images « utiles » du contenu, en adresses absolues, dans l'ordre (sans pixels de suivi ni data:).
    /// Les adresses sont normalisées comme le fait le lecteur (WebView), pour retrouver le cache.
    /// </summary>
    public static List<string> AllImages(string? html, Uri? baseUri, int max)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(html) || max <= 0) return result;

        foreach (Match m in ImgTag().Matches(html))
        {
            var tag = m.Value;
            if (TinyDimension().IsMatch(tag)) continue;

            var src = LazySrcAttribute().Match(tag) is { Success: true } lazy ? lazy : SrcAttribute().Match(tag);
            if (!src.Success) continue;

            var url = WebUtility.HtmlDecode(src.Groups[1].Value).Trim();
            if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
            if (url.Contains("feedburner", StringComparison.OrdinalIgnoreCase) ||
                url.Contains("/pixel", StringComparison.OrdinalIgnoreCase) ||
                url.Contains("tracking", StringComparison.OrdinalIgnoreCase)) continue;

            if (url.StartsWith("//")) url = "https:" + url;

            string? absolute = null;
            if (baseUri is not null && Uri.TryCreate(baseUri, url, out var resolved) && resolved.Scheme is "http" or "https")
                absolute = resolved.AbsoluteUri;
            else if (Uri.TryCreate(url, UriKind.Absolute, out var abs) && abs.Scheme is "http" or "https")
                absolute = abs.AbsoluteUri;

            if (absolute is not null && !result.Contains(absolute))
            {
                result.Add(absolute);
                if (result.Count >= max) break;
            }
        }
        return result;
    }

    // ----------------------------------------------------------------- Lecteur

    public static string BuildReaderPage(Article a, string feedTitle, string? sourceHost, bool dark, double fontSize, string accent)
    {
        var bg = dark ? "#121212" : "#FFFFFF";
        var fg = dark ? "#E6E6E6" : "#1B1B1F";
        var muted = dark ? "#9AA0A6" : "#6B6F76";
        var codeBg = dark ? "#1E1E20" : "#F4F3F1";
        var divider = dark ? "#2A2A2C" : "#E7E5E1";
        var size = fontSize.ToString("0", System.Globalization.CultureInfo.InvariantCulture);

        var body = !string.IsNullOrWhiteSpace(a.ContentHtml)
            ? a.ContentHtml
            : $"<p>{Enc(a.Summary)}</p>";

        var hero = string.Empty;
        if (!string.IsNullOrEmpty(a.ImageUrl) && !ContentContainsImage(body, a.ImageUrl))
            hero = $"<img class=\"hero\" src=\"{Enc(a.ImageUrl)}\" alt=\"\">";

        var meta = string.Join(" · ", new[] { string.IsNullOrWhiteSpace(a.Author) ? null : "Par " + a.Author, Format.Full(a.PublishedUtc) }
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => Enc(s!)));

        // Source de l'article (exigence Google Play pour les agrégateurs d'actualités)
        var origin = string.IsNullOrEmpty(sourceHost) ? string.Empty : $" ({Enc(sourceHost)})";
        var source = $"<p class=\"source\">Source : <strong>{Enc(feedTitle)}</strong>{origin}"
                     + (string.IsNullOrEmpty(a.Link)
                         ? "</p>"
                         : $"<br><a href=\"{Enc(a.Link)}\">Lire l'article original sur {Enc(sourceHost ?? "le site d'origine")}</a></p>");

        return $$"""
            <!DOCTYPE html>
            <html lang="fr">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <style>
              html { -webkit-text-size-adjust: 100%; }
              body {
                margin: 0; padding: 20px 18px 56px;
                font-family: 'Roboto', 'Noto Sans', sans-serif;
                font-size: {{size}}px; line-height: 1.62;
                color: {{fg}}; background: {{bg}};
                overflow-wrap: anywhere; word-wrap: break-word;
              }
              .feed { color: {{accent}}; font-size: .78em; font-weight: 700; letter-spacing: .06em; text-transform: uppercase; }
              h1.title { font-size: 1.55em; line-height: 1.25; margin: .3em 0 .35em; font-weight: 700; }
              .meta { color: {{muted}}; font-size: .85em; margin-bottom: 1.4em; }
              img, video, picture { max-width: 100%; height: auto; border-radius: 8px; }
              img.hero { width: 100%; margin-bottom: 1.2em; }
              figure { margin: 1.2em 0; }
              figcaption { color: {{muted}}; font-size: .85em; margin-top: .4em; }
              a { color: {{accent}}; text-decoration: none; }
              h2, h3, h4 { line-height: 1.3; margin-top: 1.6em; }
              blockquote { margin: 1.2em 0; padding: .2em 1em; border-left: 3px solid {{accent}}; color: {{muted}}; }
              pre, code { font-family: 'Roboto Mono', monospace; font-size: .88em; background: {{codeBg}}; border-radius: 6px; }
              code { padding: .1em .35em; }
              pre { padding: 12px 14px; overflow-x: auto; white-space: pre-wrap; }
              pre code { padding: 0; background: none; }
              table { display: block; overflow-x: auto; border-collapse: collapse; margin: 1em 0; }
              th, td { border: 1px solid {{divider}}; padding: 6px 10px; }
              hr { border: 0; border-top: 1px solid {{divider}}; margin: 2em 0; }
              .embed a { display: inline-block; padding: .5em .9em; border: 1px solid {{divider}}; border-radius: 8px; }
              .source { margin-top: 2.4em; padding-top: 1.2em; border-top: 1px solid {{divider}}; font-size: .92em; }
            </style>
            </head>
            <body>
              <div class="feed">{{Enc(feedTitle)}}</div>
              <h1 class="title">{{Enc(a.Title)}}</h1>
              <div class="meta">{{meta}}</div>
              {{hero}}
              <article>{{body}}</article>
              {{source}}
            </body>
            </html>
            """;
    }

    private static string Enc(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);

    private static bool ContentContainsImage(string html, string imageUrl)
    {
        if (!Uri.TryCreate(imageUrl, UriKind.Absolute, out var uri)) return false;
        var file = uri.Segments.LastOrDefault()?.Trim('/');
        return !string.IsNullOrEmpty(file) && html.Contains(file, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- Regex

    [GeneratedRegex(@"<(script|style)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ScriptOrStyleBlock();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex AnyTag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"<(script|style|noscript|form|object|svg|template)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex DangerousBlock();

    [GeneratedRegex(@"</?(script|style|link|meta|base|embed|object|form|input|button)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex DangerousVoidTag();

    [GeneratedRegex(@"<iframe\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex IframeOpen();

    [GeneratedRegex(@"</iframe\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex IframeClose();

    [GeneratedRegex(@"\s+on[a-z]+\s*=\s*(?:""[^""]*""|'[^']*'|[^\s>]+)", RegexOptions.IgnoreCase)]
    private static partial Regex EventAttribute();

    [GeneratedRegex(@"\b(href|src)\s*=\s*[""']\s*javascript:[^""']*[""']", RegexOptions.IgnoreCase)]
    private static partial Regex JavascriptUrl();

    [GeneratedRegex(@"<img\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex ImgTag();

    [GeneratedRegex(@"(?<![\w-])src\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex SrcAttribute();

    [GeneratedRegex(@"\bdata-(?:src|lazy-src|original)\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex LazySrcAttribute();

    [GeneratedRegex(@"\s(?:srcset|sizes|data-srcset)\s*=\s*(?:""[^""]*""|'[^']*')", RegexOptions.IgnoreCase)]
    private static partial Regex SrcsetAttribute();

    [GeneratedRegex(@"\b(?:width|height)\s*=\s*[""']?[01](?:px)?[""'\s/>]", RegexOptions.IgnoreCase)]
    private static partial Regex TinyDimension();
}
