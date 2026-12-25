using System.Xml;
using System.Xml.Linq;

namespace Kiosque.Services;

/// <summary>Import / export des abonnements au format standard OPML.</summary>
public sealed class OpmlService(AppDatabase db)
{
    public async Task<string> ExportToFileAsync()
    {
        var feeds = await db.GetFeedsAsync();

        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("opml", new XAttribute("version", "2.0"),
                new XElement("head",
                    new XElement("title", "Abonnements Kiosque"),
                    new XElement("dateCreated", DateTime.UtcNow.ToString("R"))),
                new XElement("body",
                    feeds.Select(f => new XElement("outline",
                        new XAttribute("type", "rss"),
                        new XAttribute("text", f.Title),
                        new XAttribute("title", f.Title),
                        new XAttribute("xmlUrl", f.Url),
                        f.SiteUrl is null ? null : new XAttribute("htmlUrl", f.SiteUrl))))));

        var path = Path.Combine(FileSystem.CacheDirectory, $"kiosque-abonnements-{DateTime.Now:yyyyMMdd}.opml");
        await using var stream = File.Create(path);
        await doc.SaveAsync(stream, SaveOptions.None, CancellationToken.None);
        return path;
    }

    /// <summary>Importe les flux d'un fichier OPML (dossiers compris). Renvoie le nombre de flux ajoutés.</summary>
    public async Task<int> ImportAsync(Stream stream)
    {
        XDocument doc;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
            using var reader = XmlReader.Create(stream, settings);
            doc = XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            throw new FeedException("Ce fichier n'est pas un OPML valide.", ex);
        }

        var known = (await db.GetFeedsAsync()).Select(f => f.Url).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = 0;

        foreach (var outline in doc.Descendants().Where(e => e.Name.LocalName == "outline"))
        {
            var xmlUrl = Attr(outline, "xmlUrl");
            if (FeedService.NormalizeUrl(xmlUrl) is not { } uri) continue;

            var url = uri.ToString();
            if (!known.Add(url)) continue;

            await db.SaveFeedAsync(new Feed
            {
                Url = url,
                Title = Attr(outline, "title") ?? Attr(outline, "text") ?? uri.Host,
                SiteUrl = Attr(outline, "htmlUrl"),
            });
            added++;
        }
        return added;
    }

    private static string? Attr(XElement e, string name)
    {
        var v = e.Attributes()
            .FirstOrDefault(a => a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?.Value.Trim();
        return string.IsNullOrEmpty(v) ? null : v;
    }
}
