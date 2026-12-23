using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>
    /// Parses the XML flavour of the AppleCMS list protocol. Node names differ between forks
    /// (<c>&lt;video&gt;</c> vs <c>&lt;vod&gt;</c>, <c>&lt;des&gt;</c> vs <c>&lt;content&gt;</c>), so
    /// every lookup is case insensitive and tries the known aliases.
    /// </summary>
    public static class AppleCmsXmlParser
    {
        public static IReadOnlyList<VodItem> Parse(string payload, VodSite site)
        {
            XDocument document;
            try
            {
                document = XDocument.Parse(payload, LoadOptions.None);
            }
            catch (Exception ex)
            {
                throw new InvalidDataException("AppleCMS XML is not well formed: " + ex.Message, ex);
            }

            var root = document.Root ?? throw new InvalidDataException("AppleCMS XML has no root element");
            var nodes = root.Descendants()
                .Where(e => NameIs(e, "video") || NameIs(e, "vod") || NameIs(e, "item"))
                .ToList();

            var items = new List<VodItem>(nodes.Count);
            foreach (var node in nodes)
            {
                var title = VodText.Clean(Value(node, "vod_name", "name", "title"));
                if (title.Length == 0) continue;

                var vodId = Value(node, "vod_id", "id", "vid");
                var updateTime = VodText.Clean(Value(node, "vod_time", "last", "update"));
                items.Add(new VodItem
                {
                    SiteId = site.Id,
                    SiteName = site.Name,
                    SiteOrder = site.Order,
                    IsPrimarySite = site.Primary,
                    Format = site.Format,
                    VodId = vodId,
                    Title = title,
                    Year = VodText.Clean(Value(node, "vod_year", "year")),
                    TypeName = VodText.Clean(Value(node, "vod_class", "type_name", "class", "type")),
                    CategoryName = VodText.Clean(Value(node, "type_name")),
                    Area = VodText.Clean(Value(node, "vod_area", "area")),
                    Lang = VodText.Clean(Value(node, "vod_lang", "lang")),
                    Remarks = VodText.Clean(Value(node, "vod_remarks", "remarks", "note")),
                    Pic = VodText.ResolveUrl(Value(node, "vod_pic", "pic", "pic_url"), site.Api),
                    Actor = VodText.Clean(Value(node, "vod_actor", "actor")),
                    Director = VodText.Clean(Value(node, "vod_director", "director")),
                    Description = VodText.Clean(Value(node, "vod_content", "vod_blurb", "content", "des", "blurb")),
                    UpdateTime = updateTime,
                    UpdateTicks = VodText.ParseTicks(updateTime),
                    PlayUrl = Value(node, "vod_play_url", "play_url"),
                    DetailApiUrl = VodApiUrl.DetailUrl(site.Api, vodId)
                });
            }
            return items;
        }

        static bool NameIs(XElement element, string name)
            => string.Equals(element.Name.LocalName, name, StringComparison.OrdinalIgnoreCase);

        static string Value(XElement parent, params string[] names)
        {
            foreach (var child in parent.Elements())
            {
                foreach (var name in names)
                {
                    if (NameIs(child, name)) return child.Value;
                }
            }
            foreach (var attribute in parent.Attributes())
            {
                foreach (var name in names)
                {
                    if (string.Equals(attribute.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))
                        return attribute.Value;
                }
            }
            return string.Empty;
        }

        /// <summary>Parses the <c>&lt;class&gt;&lt;ty id="1"&gt;电影&lt;/ty&gt;</c> category block.</summary>
        public static IReadOnlyList<VodSiteCategory> ParseCategories(string payload, VodSite site)
        {
            var result = new List<VodSiteCategory>();
            if (string.IsNullOrWhiteSpace(payload)) return result;
            XDocument document;
            try
            {
                document = XDocument.Parse(payload, LoadOptions.None);
            }
            catch (Exception)
            {
                return result;
            }
            var root = document.Root;
            if (root == null) return result;

            var containers = root.Descendants()
                .Where(e => NameIs(e, "class") || NameIs(e, "classes"))
                .ToList();
            var nodes = containers.Count > 0
                ? containers.SelectMany(c => c.Elements()).ToList()
                : root.Descendants().Where(e => NameIs(e, "ty") || NameIs(e, "type")).ToList();

            var order = 0;
            foreach (var node in nodes)
            {
                if (NameIs(node, "video") || NameIs(node, "vod") || NameIs(node, "item")) continue;
                var id = Attribute(node, "id") ?? Value(node, "id");
                var name = VodText.Clean(Value(node, "name"));
                if (name.Length == 0) name = VodText.Clean(node.Value);
                if (string.IsNullOrWhiteSpace(id) || name.Length == 0) continue;
                result.Add(new VodSiteCategory
                {
                    SiteId = site.Id,
                    SiteName = site.Name,
                    Id = id!,
                    Name = name,
                    ParentId = Attribute(node, "pid") ?? Attribute(node, "type_pid") ?? string.Empty,
                    Order = order++
                });
            }
            return result;
        }

        static string? Attribute(XElement element, string name)
        {
            var attribute = element.Attributes().FirstOrDefault(a =>
                string.Equals(a.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));
            return attribute?.Value;
        }
    }
}
