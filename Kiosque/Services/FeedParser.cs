using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Kiosque.Services;

public sealed class FeedFormatException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record ParsedItem(
    string? Id,
    string? Title,
    string? Link,
    string? Author,
    string? ContentHtml,
    string? SummaryHtml,
    string? ImageUrl,
    DateTime? PublishedUtc);

public sealed record ParsedFeed(
    string Title,
    string? SiteUrl,
    string? Description,
    string? ImageUrl,
    IReadOnlyList<ParsedItem> Items)
{
    /// <summary>Vrai si le flux était abîmé et que seuls ses articles lisibles ont été récupérés.</summary>
    public bool IsPartial { get; init; }
}

/// <summary>
/// Analyseur tolérant RSS 2.0 / RSS 0.9x, RSS 1.0 (RDF) et Atom 1.0 / 0.3.
/// Gère les extensions courantes : content:encoded, dc:creator, dc:date, media:*, itunes:image.
/// Trois tentatives : lecture stricte, lecture après réparation des défauts courants,
/// puis récupération article par article (flux tronqué, balise mal fermée…).
/// </summary>
public sealed partial class FeedParser
{
    private static readonly XmlReaderSettings ReaderSettings = new()
    {
        DtdProcessing = DtdProcessing.Ignore,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        CheckCharacters = false,
    };

    public ParsedFeed Parse(byte[] data, Uri source)
    {
        var text = DecodeText(data);
        var partial = false;
        XDocument doc;
        try
        {
            doc = Load(text);
        }
        catch (XmlException first)
        {
            var repaired = Repair(text) ?? throw NotAFeed(first);
            try
            {
                doc = Load(repaired);
            }
            catch (XmlException)
            {
                doc = Salvage(repaired) ?? throw NotAFeed(first);
                partial = true;
            }
        }

        var root = doc.Root ?? throw new FeedFormatException("Document vide.");
        var feed = root.Name.LocalName.ToLowerInvariant() switch
        {
            "rss" => ParseRss(root, source),
            "rdf" => ParseRdf(root, source),
            "feed" => ParseAtom(root, source),
            _ => throw new FeedFormatException("Format de flux non reconnu."),
        };
        return partial ? feed with { IsPartial = true } : feed;
    }

    private static FeedFormatException NotAFeed(Exception inner) =>
        new("Le contenu n'est pas un flux XML valide.", inner);

    // ===================================================================== RSS

    private static ParsedFeed ParseRss(XElement root, Uri source)
    {
        var ns = root.Name.Namespace;
        var channel = root.Element(ns + "channel") ?? throw new FeedFormatException("Flux RSS sans <channel>.");
        return ParseRssLike(channel, channel.Elements(ns + "item"), ns, source);
    }

    private static ParsedFeed ParseRdf(XElement root, Uri source)
    {
        var channel = root.Elements().FirstOrDefault(e => e.Name.LocalName == "channel")
                      ?? throw new FeedFormatException("Flux RDF sans <channel>.");
        var ns = channel.Name.Namespace;
        // En RSS 1.0, les <item> sont des enfants de la racine.
        var items = root.Elements(ns + "item").ToList();
        if (items.Count == 0) items = channel.Elements(ns + "item").ToList();
        return ParseRssLike(channel, items, ns, source);
    }

    private static ParsedFeed ParseRssLike(XElement channel, IEnumerable<XElement> items, XNamespace ns, Uri source)
    {
        var site = Resolve(Text(channel.Element(ns + "link")), source);
        var baseUri = TryUri(site) ?? source;

        var title = Plain(Text(channel.Element(ns + "title"))) ?? source.Host;
        var description = Plain(Text(channel.Element(ns + "description")));
        var image = Resolve(Text(channel.Element(ns + "image")?.Element(ns + "url")), baseUri)
                    ?? Resolve(Attr(Ext(channel, "image"), "href"), baseUri);

        var parsed = items.Select(i => ParseRssItem(i, ns, baseUri)).ToList();
        return new ParsedFeed(title, site, description, image, parsed);
    }

    private static ParsedItem ParseRssItem(XElement item, XNamespace ns, Uri baseUri)
    {
        var link = Text(item.Element(ns + "link"));
        var guidElement = item.Element(ns + "guid");
        var guid = Text(guidElement);

        // guid permalien utilisable comme lien
        if (link is null && guid is not null &&
            !string.Equals(Attr(guidElement, "isPermaLink"), "false", StringComparison.OrdinalIgnoreCase) &&
            guid.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            link = guid;

        // atom:link dans un item RSS
        link ??= Attr(item.Elements().FirstOrDefault(e => e.Name.LocalName == "link" && e.Attribute("href") is not null), "href");

        var content = Text(Ext(item, "encoded"));
        var description = Text(item.Element(ns + "description"));

        var published = ParseDate(
            Text(item.Element(ns + "pubDate")) ??
            Text(Ext(item, "date")) ??
            Text(Ext(item, "published")) ??
            Text(Ext(item, "updated")));

        var author = CleanAuthor(Text(Ext(item, "creator")) ?? Text(item.Element(ns + "author")));
        var resolvedLink = Resolve(link, baseUri);

        return new ParsedItem(
            guid,
            Text(item.Element(ns + "title")),
            resolvedLink,
            author,
            content ?? description,
            description ?? content,
            FindMediaImage(item, TryUri(resolvedLink) ?? baseUri),
            published);
    }

    // ==================================================================== Atom

    private static ParsedFeed ParseAtom(XElement root, Uri source)
    {
        var ns = root.Name.Namespace;
        var site = Resolve(AlternateLink(root, ns), source);
        var baseUri = TryUri(site) ?? source;

        var title = Plain(AtomText(root.Element(ns + "title"), asHtml: false)) ?? source.Host;
        var description = Plain(AtomText(root.Element(ns + "subtitle") ?? root.Element(ns + "tagline"), asHtml: false));
        var icon = Resolve(Text(root.Element(ns + "icon")) ?? Text(root.Element(ns + "logo")), baseUri);

        var items = root.Elements(ns + "entry").Select(e => ParseAtomEntry(e, ns, baseUri)).ToList();
        return new ParsedFeed(title, site, description, icon, items);
    }

    private static ParsedItem ParseAtomEntry(XElement entry, XNamespace ns, Uri baseUri)
    {
        var link = Resolve(AlternateLink(entry, ns), baseUri);
        var content = AtomText(entry.Element(ns + "content"), asHtml: true);
        var summary = AtomText(entry.Element(ns + "summary"), asHtml: true);

        // YouTube & co : description dans media:group/media:description
        summary ??= Text(entry.Descendants().FirstOrDefault(d => d.Name.LocalName == "description"));

        var published = ParseDate(
            Text(entry.Element(ns + "published")) ??
            Text(entry.Element(ns + "issued")) ??
            Text(entry.Element(ns + "updated")) ??
            Text(entry.Element(ns + "modified")));

        var author = Text(entry.Element(ns + "author")?.Element(ns + "name")) ?? Text(Ext(entry, "creator"));

        var image = FindMediaImage(entry, TryUri(link) ?? baseUri)
                    ?? Resolve(Attr(entry.Elements(ns + "link").FirstOrDefault(l =>
                           Attr(l, "rel") == "enclosure" &&
                           (Attr(l, "type")?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ?? false)), "href"), baseUri);

        return new ParsedItem(
            Text(entry.Element(ns + "id")),
            Plain(AtomText(entry.Element(ns + "title"), asHtml: false)),
            link,
            author,
            content ?? summary,
            summary ?? content,
            image,
            published);
    }

    private static string? AlternateLink(XElement parent, XNamespace ns)
    {
        var links = parent.Elements(ns + "link").ToList();
        var alternate = links.FirstOrDefault(l =>
                            (Attr(l, "rel") ?? "alternate") == "alternate" &&
                            (Attr(l, "type") is not { } t || t.Contains("html", StringComparison.OrdinalIgnoreCase)))
                        ?? links.FirstOrDefault(l => Attr(l, "rel") is null or "alternate");
        return Attr(alternate, "href");
    }

    /// <summary>Construction textuelle Atom (text / html / xhtml).</summary>
    private static string? AtomText(XElement? e, bool asHtml)
    {
        if (e is null) return null;
        var type = Attr(e, "type")?.ToLowerInvariant();

        if (type == "xhtml")
        {
            var div = e.Elements().FirstOrDefault();
            var nodes = div?.Name.LocalName == "div" ? div.Nodes() : e.Nodes();
            var xhtml = string.Concat(nodes.Select(n => n.ToString(SaveOptions.DisableFormatting))).Trim();
            return xhtml.Length == 0 ? null : xhtml;
        }

        var value = Text(e);
        if (value is null) return null;

        // type="text" (défaut) : texte brut à encoder si on veut du HTML
        if (asHtml && (type is null or "text" or "text/plain"))
            return WebUtility.HtmlEncode(value).Replace("\n", "<br>");

        return value;
    }

    // ================================================================== Médias

    private static string? FindMediaImage(XElement item, Uri baseUri)
    {
        var all = item.Descendants().ToList();

        // 1. media:thumbnail
        var thumb = all.FirstOrDefault(e => e.Name.LocalName == "thumbnail" && Attr(e, "url") is not null);
        if (thumb is not null) return Resolve(Attr(thumb, "url"), baseUri);

        // 2. media:content de type image
        var media = all.FirstOrDefault(e =>
            e.Name.LocalName == "content" &&
            e.Name.NamespaceName.Contains("search.yahoo.com/mrss", StringComparison.OrdinalIgnoreCase) &&
            Attr(e, "url") is { } u &&
            (Attr(e, "medium") == "image" ||
             (Attr(e, "type")?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ?? false) ||
             LooksLikeImage(u)));
        if (media is not null) return Resolve(Attr(media, "url"), baseUri);

        // 3. enclosure image
        var enclosure = all.FirstOrDefault(e =>
            e.Name.LocalName == "enclosure" &&
            Attr(e, "url") is { } u &&
            ((Attr(e, "type")?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ?? false) || LooksLikeImage(u)));
        if (enclosure is not null) return Resolve(Attr(enclosure, "url"), baseUri);

        // 4. itunes:image
        var itunes = all.FirstOrDefault(e => e.Name.LocalName == "image" && Attr(e, "href") is not null);
        return itunes is null ? null : Resolve(Attr(itunes, "href"), baseUri);
    }

    private static bool LooksLikeImage(string url) =>
        ImageExtension().IsMatch(url);

    // ================================================================== Dates

    private static readonly Dictionary<string, string> TimeZones = new(StringComparer.OrdinalIgnoreCase)
    {
        ["UT"] = "+00:00", ["UTC"] = "+00:00", ["GMT"] = "+00:00", ["Z"] = "+00:00",
        ["EST"] = "-05:00", ["EDT"] = "-04:00", ["CST"] = "-06:00", ["CDT"] = "-05:00",
        ["MST"] = "-07:00", ["MDT"] = "-06:00", ["PST"] = "-08:00", ["PDT"] = "-07:00",
        ["CET"] = "+01:00", ["CEST"] = "+02:00", ["MET"] = "+01:00", ["MEST"] = "+02:00",
        ["WET"] = "+00:00", ["WEST"] = "+01:00", ["BST"] = "+01:00", ["EET"] = "+02:00",
        ["EEST"] = "+03:00", ["IST"] = "+05:30", ["JST"] = "+09:00", ["KST"] = "+09:00",
        ["AEST"] = "+10:00", ["AEDT"] = "+11:00",
    };

    private static readonly string[] DateFormats =
    [
        "d MMM yyyy HH:mm:ss zzz", "d MMM yyyy HH:mm zzz", "d MMM yy HH:mm:ss zzz", "d MMM yy HH:mm zzz",
        "d MMMM yyyy HH:mm:ss zzz", "d MMM yyyy HH:mm:ss", "d MMM yyyy HH:mm", "d MMM yyyy",
        "yyyy-MM-dd HH:mm:ss zzz", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd",
    ];

    /// <summary>Analyse RFC 822 (RSS), ISO 8601 (Atom) et leurs nombreuses variantes « sauvages ».</summary>
    public static DateTime? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var s = value.Trim();

        const DateTimeStyles styles = DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal;

        if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, styles, out var dto))
            return dto.UtcDateTime;

        // Supprime le jour de la semaine (« Mon, »), remplace les fuseaux nommés, normalise +0100 → +01:00
        var t = WeekdayPrefix().Replace(s, string.Empty);
        var tz = TrailingZoneName().Match(t);
        if (tz.Success && TimeZones.TryGetValue(tz.Groups[1].Value, out var offset))
            t = t[..tz.Index] + " " + offset;
        t = CompactOffset().Replace(t, "$1$2:$3");
        t = t.Replace("Sept ", "Sep ", StringComparison.OrdinalIgnoreCase);

        if (DateTimeOffset.TryParseExact(t, DateFormats, CultureInfo.InvariantCulture, styles, out dto) ||
            DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, styles, out dto))
            return dto.UtcDateTime;

        return null;
    }

    // ================================================================ Encodage

    /// <summary>
    /// Décode des octets en texte : BOM, déclaration XML / meta charset, sinon UTF-8.
    /// L'encodage annoncé est vérifié : beaucoup de flux annoncent UTF-8 et envoient du windows-1252, ou l'inverse.
    /// </summary>
    public static string DecodeText(byte[] data, string? charsetHint = null)
    {
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
            return DecodeUtf8(data.AsSpan(3));
        if (data.Length >= 2)
        {
            if (data[0] == 0xFF && data[1] == 0xFE) return Encoding.Unicode.GetString(data, 2, data.Length - 2);
            if (data[0] == 0xFE && data[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
            // UTF-16 sans BOM
            if (data[0] == (byte)'<' && data[1] == 0) return Encoding.Unicode.GetString(data);
            if (data[0] == 0 && data[1] == (byte)'<') return Encoding.BigEndianUnicode.GetString(data);
        }

        var head = Encoding.ASCII.GetString(data, 0, Math.Min(data.Length, 2048));
        var declared = DeclaredEncoding().Match(head);
        var name = (declared.Success ? declared.Groups[1].Value : charsetHint)?.Trim().ToLowerInvariant();

        switch (name)
        {
            // UTF-16 annoncé mais déclaration lisible en ASCII : c'est en réalité de l'UTF-8
            case null or "" or "utf-8" or "utf8" or "utf-16" or "utf-16le" or "utf-16be" or "unicode":
                return DecodeUtf8(data);
            // Comme les navigateurs : ISO-8859-1 est lu en windows-1252 (apostrophes courbes, œ, €)
            case "iso-8859-1" or "latin1" or "latin-1" or "us-ascii" or "ascii" or "windows-1252" or "cp1252":
                var (valid, invalid) = CountUtf8Sequences(data);
                return valid > 0 && invalid == 0 ? Encoding.UTF8.GetString(data) : Windows1252().GetString(data);
        }

        try { return Encoding.GetEncoding(name).GetString(data); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return DecodeUtf8(data); // encodage inconnu ou désactivé par .NET (utf-7)
        }
    }

    private static string DecodeUtf8(ReadOnlySpan<byte> data)
    {
        var (valid, invalid) = CountUtf8Sequences(data);
        if (invalid == 0) return Encoding.UTF8.GetString(data);
        // Plus d'octets invalides que de caractères UTF-8 : le texte est en windows-1252
        if (invalid > valid) return Windows1252().GetString(data);
        // UTF-8 avec quelques caractères coupés : on retire les débris
        return Encoding.UTF8.GetString(data).Replace("\uFFFD", string.Empty);
    }

    /// <summary>Nombre de caractères UTF-8 non ASCII valides, et de séquences invalides.</summary>
    private static (int Valid, int Invalid) CountUtf8Sequences(ReadOnlySpan<byte> data)
    {
        int valid = 0, invalid = 0;
        while (!data.IsEmpty)
        {
            if (data[0] < 0x80) { data = data[1..]; continue; }
            var status = Rune.DecodeFromUtf8(data, out _, out var length);
            if (status == System.Buffers.OperationStatus.Done) valid++; else invalid++;
            data = data[Math.Max(1, length)..];
        }
        return (valid, invalid);
    }

    private static Encoding Windows1252()
    {
        try { return Encoding.GetEncoding(1252); }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException) { return Encoding.Latin1; }
    }

    // ============================================================== Réparation

    /// <summary>Espaces de noms des extensions courantes, pour les préfixes que le flux oublie de déclarer.</summary>
    private static readonly Dictionary<string, string> KnownNamespaces = new()
    {
        ["atom"] = "http://www.w3.org/2005/Atom",
        ["content"] = "http://purl.org/rss/1.0/modules/content/",
        ["dc"] = "http://purl.org/dc/elements/1.1/",
        ["itunes"] = "http://www.itunes.com/dtds/podcast-1.0.dtd",
        ["media"] = "http://search.yahoo.com/mrss/",
        ["rdf"] = "http://www.w3.org/1999/02/22-rdf-syntax-ns#",
    };

    private static XDocument Load(string xml)
    {
        using var text = new StringReader(xml);
        using var reader = XmlReader.Create(text, ReaderSettings);
        return XDocument.Load(reader);
    }

    /// <summary>
    /// Isole le flux de ce qui l'entoure et corrige les défauts courants.
    /// Renvoie null si le texte ne contient pas de flux (page HTML, JSON…).
    /// </summary>
    private static string? Repair(string text)
    {
        var root = RootTag().Match(text);
        if (!root.Success || text.AsSpan(0, root.Index).Contains("<html", StringComparison.OrdinalIgnoreCase)) return null;

        // Texte avant la racine (ligne vide, avertissement PHP…) et après sa fermeture (script, commentaire de cache…)
        var closing = "</" + root.Groups[1].Value + ">";
        var end = text.LastIndexOf(closing, StringComparison.Ordinal);
        text = end > root.Index ? text[root.Index..(end + closing.Length)] : text[root.Index..];

        text = InvalidXmlChars().Replace(text, string.Empty);
        text = FixMarkup(text);
        return DeclareMissingPrefixes(text);
    }

    /// <summary>
    /// Entités HTML (&amp;nbsp;, &amp;eacute;…) en références numériques, « &amp; » et « &lt; » isolés échappés,
    /// commentaires retirés. Les sections CDATA sont laissées intactes.
    /// </summary>
    private static string FixMarkup(string text) =>
        MarkupToFix().Replace(text, m =>
        {
            if (m.Value.StartsWith("<![CDATA[", StringComparison.Ordinal)) return m.Value;
            if (m.Value.StartsWith("<!--", StringComparison.Ordinal)) return string.Empty;
            if (m.Value == "<") return "&lt;";
            if (!m.Groups[1].Success) return "&amp;";

            var name = m.Groups[1].Value;
            if (name is "amp" or "lt" or "gt" or "quot" or "apos") return m.Value;
            if (name[0] == '#')
            {
                var hex = name[1] is 'x' or 'X';
                var ok = int.TryParse(name.AsSpan(hex ? 2 : 1), hex ? NumberStyles.HexNumber : NumberStyles.None,
                    CultureInfo.InvariantCulture, out var code);
                return ok && Rune.IsValid(code) && (code >= 0x20 || code is 9 or 10 or 13) ? $"&#{code};" : string.Empty;
            }

            var decoded = WebUtility.HtmlDecode(m.Value);
            if (decoded == m.Value) return "&amp;" + name + ";";

            var sb = new StringBuilder();
            foreach (var rune in decoded.EnumerateRunes())
                sb.Append("&#").Append(rune.Value).Append(';');
            return sb.ToString();
        });

    /// <summary>Déclare sur la racine les préfixes utilisés sans l'être (media:, dc:…).</summary>
    private static string DeclareMissingPrefixes(string text)
    {
        var root = RootTag().Match(text);
        var missing = UsedPrefix().Matches(text)
            .Select(m => m.Groups[1].Value)
            .Where(prefix => prefix.Length > 0 && prefix is not ("xml" or "xmlns"))
            .Distinct()
            .Where(prefix => !Regex.IsMatch(root.Value, $@"\sxmlns:{Regex.Escape(prefix)}\s*="));

        var declarations = string.Concat(missing.Select(prefix =>
            $" xmlns:{prefix}=\"{KnownNamespaces.GetValueOrDefault(prefix, "urn:kiosque:" + prefix)}\""));
        return text.Insert(root.Index + 1 + root.Groups[1].Length, declarations);
    }

    // ============================================================ Récupération

    /// <summary>
    /// Dernier recours : relit chaque article séparément et garde ceux qui sont valides.
    /// Renvoie null si aucun article n'est lisible.
    /// </summary>
    private static XDocument? Salvage(string text)
    {
        var root = RootTag().Match(text);
        var rootName = root.Groups[1].Value;
        var isAtom = rootName.EndsWith("feed", StringComparison.OrdinalIgnoreCase);
        var isRss = rootName.EndsWith("rss", StringComparison.OrdinalIgnoreCase);
        var closeRoot = $"</{rootName}>";

        var items = new List<XElement>();
        var headerEnd = -1;
        var start = -1;
        foreach (Match tag in ItemTag().Matches(text))
        {
            var name = tag.Groups[2].Value;
            if (name != (isAtom ? "entry" : "item")) continue; // autre balise, ou section CDATA

            if (tag.Groups[1].Length == 0)
            {
                if (headerEnd < 0) headerEnd = tag.Index;
                start = tag.Index; // un article jamais refermé est abandonné ici
                continue;
            }
            if (start < 0) continue;

            if (TryLoad(root.Value + text[start..(tag.Index + tag.Length)] + closeRoot)?.Root?.Elements().FirstOrDefault() is { } item)
                items.Add(item);
            start = -1;
        }
        if (items.Count == 0) return null;

        // En-tête (titre et lien du site). S'il est lui-même abîmé, on ne garde que le titre.
        var header = text[root.Length..headerEnd];
        var title = HeaderTitle().Match(header).Value;
        XDocument? doc;
        if (isAtom)
            doc = TryLoad(root.Value + header + closeRoot) ?? TryLoad(root.Value + title + closeRoot) ?? Load(root.Value + closeRoot);
        else
        {
            var closeChannel = header.Contains("</channel>", StringComparison.Ordinal) ? string.Empty : "</channel>";
            doc = TryLoad(root.Value + header + closeChannel + closeRoot)
                  ?? TryLoad($"{root.Value}<channel>{title}</channel>{closeRoot}")
                  ?? Load($"{root.Value}<channel/>{closeRoot}");
        }

        var parent = isRss ? doc.Root!.Elements().FirstOrDefault(e => e.Name.LocalName == "channel") : doc.Root;
        if (parent is null) return null;
        parent.Add(items);
        return doc;
    }

    private static XDocument? TryLoad(string xml)
    {
        try { return Load(xml); }
        catch (XmlException) { return null; }
    }

    // ============================================================== Utilitaires

    private static XElement? Ext(XElement parent, string localName) =>
        parent.Elements().FirstOrDefault(e => e.Name.LocalName == localName);

    private static string? Text(XElement? e)
    {
        var v = e?.Value.Trim();
        return string.IsNullOrEmpty(v) ? null : v;
    }

    private static string? Attr(XElement? e, string name)
    {
        var v = e?.Attributes()
            .FirstOrDefault(a => a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?.Value.Trim();
        return string.IsNullOrEmpty(v) ? null : v;
    }

    private static string? Plain(string? html)
    {
        var s = HtmlUtil.ToPlainText(html);
        return s.Length == 0 ? null : s;
    }

    private static string? CleanAuthor(string? author)
    {
        if (author is null) return null;
        // « jean@exemple.fr (Jean Dupont) » → « Jean Dupont »
        var m = AuthorInParentheses().Match(author);
        if (m.Success) return m.Groups[1].Value.Trim();
        return author.Contains('@') && !author.Contains(' ') ? null : author;
    }

    private static Uri? TryUri(string? url) =>
        url is not null && Uri.TryCreate(url, UriKind.Absolute, out var u) ? u : null;

    /// <summary>Rend une URL absolue (http/https uniquement).</summary>
    internal static string? Resolve(string? url, Uri baseUri)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        url = url.Trim();
        if (url.StartsWith("//")) url = baseUri.Scheme + ":" + url;

        if (Uri.TryCreate(url, UriKind.Absolute, out var abs) && abs.Scheme is "http" or "https")
            return abs.ToString();
        if (Uri.TryCreate(baseUri, url, out var rel) && rel.Scheme is "http" or "https")
            return rel.ToString();
        return null;
    }

    [GeneratedRegex(@"^\s*[A-Za-z]{2,9}\.?,\s*")]
    private static partial Regex WeekdayPrefix();

    [GeneratedRegex(@"\s([A-Za-z]{1,5})$")]
    private static partial Regex TrailingZoneName();

    [GeneratedRegex(@"([+-])(\d{2})(\d{2})$")]
    private static partial Regex CompactOffset();

    [GeneratedRegex(@"(?:encoding|charset)\s*=\s*[""']?([A-Za-z0-9_\-:.]+)", RegexOptions.IgnoreCase)]
    private static partial Regex DeclaredEncoding();

    /// <summary>Section CDATA, commentaire, entité (groupe 1), « &amp; » isolé ou « &lt; » qui n'ouvre pas une balise.</summary>
    [GeneratedRegex(@"<!\[CDATA\[.*?(?:\]\]>|\z)|<!--.*?(?:-->|\z)|&(?:(#\d+|#[xX][0-9a-fA-F]+|[A-Za-z][A-Za-z0-9]{1,31});)?|<(?![A-Za-z_/!?])", RegexOptions.Singleline)]
    private static partial Regex MarkupToFix();

    /// <summary>Balise racine d'un flux ; groupe 1 : son nom, préfixe compris.</summary>
    [GeneratedRegex(@"<((?:[A-Za-z_][\w.-]*:)?(?:rss|rdf|feed))(?=[\s>])(?:""[^""<]*""|'[^'<]*'|[^>""'])*>", RegexOptions.IgnoreCase)]
    private static partial Regex RootTag();

    /// <summary>Section CDATA (ignorée), ou préfixe (groupe 1) d'une balise ou d'un attribut.</summary>
    [GeneratedRegex(@"<!\[CDATA\[.*?(?:\]\]>|\z)|(?:</?|\s)([A-Za-z_][\w.-]*):[A-Za-z_][\w.-]*(?=[\s=/>])", RegexOptions.Singleline)]
    private static partial Regex UsedPrefix();

    /// <summary>Section CDATA (ignorée), ou balise item / entry ; groupe 1 : « / » si fermante, groupe 2 : nom.</summary>
    [GeneratedRegex(@"<!\[CDATA\[.*?(?:\]\]>|\z)|<(/?)(item|entry)(?=[\s>])[^>]*>", RegexOptions.Singleline)]
    private static partial Regex ItemTag();

    [GeneratedRegex(@"<title(?=[\s>])[^>]*>.*?</title>", RegexOptions.Singleline)]
    private static partial Regex HeaderTitle();

    [GeneratedRegex(@"[\x00-\x08\x0B\x0C\x0E-\x1F\uFFFE\uFFFF]")]
    private static partial Regex InvalidXmlChars();

    [GeneratedRegex(@"\(([^)]+)\)")]
    private static partial Regex AuthorInParentheses();

    [GeneratedRegex(@"\.(jpe?g|png|gif|webp|avif)(\?|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ImageExtension();
}
