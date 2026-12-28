using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>
    /// Parses the XML flavour of the AppleCMS list protocol. Node names differ between forks
    /// (<c>&lt;video&gt;</c> vs <c>&lt;vod&gt;</c>, <c>&lt;des&gt;</c> vs <c>&lt;content&gt;</c>), so
    /// every lookup is case insensitive and tries the known aliases. Parsing is streaming
    /// (<see cref="XmlReader"/>) instead of building a full DOM, so large responses allocate far less
    /// and cannot be abused with DTD/entity expansion.
    /// </summary>
    public static class AppleCmsXmlParser
    {
        static readonly XmlReaderSettings ReaderSettings = new()
        {
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = false,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null
        };

        sealed class ElementData
        {
            public readonly List<(string Name, string Value)> Children = new();
            public readonly List<(string Name, string Value)> Attributes = new();
            public string Text = string.Empty;

            /// <summary>Same precedence as the old DOM lookup: child elements in document order, then attributes.</summary>
            public string Get(params string[] names)
            {
                foreach (var child in Children)
                {
                    foreach (var name in names)
                    {
                        if (string.Equals(child.Name, name, StringComparison.OrdinalIgnoreCase))
                            return child.Value;
                    }
                }
                foreach (var attribute in Attributes)
                {
                    foreach (var name in names)
                    {
                        if (string.Equals(attribute.Name, name, StringComparison.OrdinalIgnoreCase))
                            return attribute.Value;
                    }
                }
                return string.Empty;
            }

            public string? GetAttribute(params string[] names)
            {
                foreach (var attribute in Attributes)
                {
                    foreach (var name in names)
                    {
                        if (string.Equals(attribute.Name, name, StringComparison.OrdinalIgnoreCase))
                            return attribute.Value;
                    }
                }
                return null;
            }
        }

        public static IReadOnlyList<VodItem> Parse(string payload, VodSite site)
        {
            if (string.IsNullOrWhiteSpace(payload))
                throw new InvalidDataException("AppleCMS XML is not well formed: empty payload");
            var items = new List<VodItem>();
            try
            {
                using var stringReader = new StringReader(payload);
                using var reader = XmlReader.Create(stringReader, ReaderSettings);
                while (reader.Read())
                {
                    if (reader.NodeType != XmlNodeType.Element) continue;
                    // XDocument.Root.Descendants() excluded the document element; keep the same rule.
                    if (reader.Depth == 0 || !IsItemElement(reader.LocalName)) continue;

                    var node = ReadElement(reader);
                    var title = VodText.Clean(node.Get("vod_name", "name", "title"));
                    if (title.Length == 0) continue;

                    var vodId = node.Get("vod_id", "id", "vid");
                    var updateTime = VodText.Clean(node.Get("vod_time", "last", "update"));
                    items.Add(new VodItem
                    {
                        SiteId = site.Id,
                        SiteName = site.Name,
                        SiteOrder = site.Order,
                        IsPrimarySite = site.Primary,
                        Format = site.Format,
                        VodId = vodId,
                        Title = title,
                        Year = VodText.Clean(node.Get("vod_year", "year")),
                        TypeName = VodText.Clean(node.Get("vod_class", "type_name", "class", "type")),
                        CategoryName = VodText.Clean(node.Get("type_name")),
                        Area = VodText.Clean(node.Get("vod_area", "area")),
                        Lang = VodText.Clean(node.Get("vod_lang", "lang")),
                        Remarks = VodText.Clean(node.Get("vod_remarks", "remarks", "note")),
                        Pic = VodText.ResolveUrl(node.Get("vod_pic", "pic", "pic_url"), site.Api),
                        Actor = VodText.Clean(node.Get("vod_actor", "actor")),
                        Director = VodText.Clean(node.Get("vod_director", "director")),
                        Description = VodText.Clean(node.Get("vod_content", "vod_blurb", "content", "des", "blurb")),
                        UpdateTime = updateTime,
                        UpdateTicks = VodText.ParseTicks(updateTime),
                        PlayUrl = node.Get("vod_play_url", "play_url"),
                        DetailApiUrl = VodApiUrl.DetailUrl(site.Api, vodId)
                    });
                }
            }
            catch (Exception ex) when (ex is XmlException or InvalidOperationException or ArgumentException)
            {
                throw new InvalidDataException("AppleCMS XML is not well formed: " + ex.Message, ex);
            }
            return items;
        }

        static bool IsItemElement(string localName)
            => string.Equals(localName, "video", StringComparison.OrdinalIgnoreCase)
               || string.Equals(localName, "vod", StringComparison.OrdinalIgnoreCase)
               || string.Equals(localName, "item", StringComparison.OrdinalIgnoreCase);

        static bool IsContainerElement(string localName)
            => string.Equals(localName, "class", StringComparison.OrdinalIgnoreCase)
               || string.Equals(localName, "classes", StringComparison.OrdinalIgnoreCase);

        static bool IsTypeElement(string localName)
            => string.Equals(localName, "ty", StringComparison.OrdinalIgnoreCase)
               || string.Equals(localName, "type", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Reads the element the reader is positioned on (start tag) into a lightweight child/attribute
        /// bag. Consumes the whole subtree and leaves the reader on the matching end element.
        /// </summary>
        static ElementData ReadElement(XmlReader reader)
        {
            var data = new ElementData();
            var startDepth = reader.Depth;
            if (reader.HasAttributes)
            {
                while (reader.MoveToNextAttribute())
                    data.Attributes.Add((reader.LocalName, reader.Value));
                reader.MoveToElement();
            }
            if (reader.IsEmptyElement) return data;

            var text = new StringBuilder();
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == startDepth) break;
                if (reader.NodeType == XmlNodeType.Element && reader.Depth == startDepth + 1)
                {
                    var childName = reader.LocalName;
                    var childValue = ReadInnerText(reader);
                    data.Children.Add((childName, childValue));
                    text.Append(childValue);
                }
                else if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
                {
                    text.Append(reader.Value);
                }
            }
            data.Text = text.ToString();
            return data;
        }

        /// <summary>Concatenates all text inside the current element (mirrors XElement.Value) and leaves the reader on its end tag.</summary>
        static string ReadInnerText(XmlReader reader)
        {
            if (reader.IsEmptyElement) return string.Empty;
            var depth = reader.Depth;
            var sb = new StringBuilder();
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth) break;
                if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
                    sb.Append(reader.Value);
            }
            return sb.ToString();
        }

        /// <summary>Parses the <c>&lt;class&gt;&lt;ty id="1"&gt;电影&lt;/ty&gt;</c> category block.</summary>
        public static IReadOnlyList<VodSiteCategory> ParseCategories(string payload, VodSite site)
        {
            var result = new List<VodSiteCategory>();
            if (string.IsNullOrWhiteSpace(payload)) return result;
            var containerNodes = new List<ElementData>();
            var looseNodes = new List<ElementData>();
            try
            {
                using var stringReader = new StringReader(payload);
                using var reader = XmlReader.Create(stringReader, ReaderSettings);
                while (reader.Read())
                {
                    if (reader.NodeType != XmlNodeType.Element || reader.Depth == 0) continue;
                    if (IsContainerElement(reader.LocalName))
                    {
                        var containerDepth = reader.Depth;
                        if (reader.IsEmptyElement) continue;
                        while (reader.Read())
                        {
                            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == containerDepth) break;
                            if (reader.NodeType == XmlNodeType.Element && reader.Depth == containerDepth + 1)
                            {
                                var childName = reader.LocalName;
                                var childData = ReadElement(reader);
                                if (IsItemElement(childName)) continue;
                                containerNodes.Add(childData);
                            }
                        }
                    }
                    else if (IsTypeElement(reader.LocalName))
                    {
                        looseNodes.Add(ReadElement(reader));
                    }
                }
            }
            catch (Exception ex) when (ex is XmlException or InvalidOperationException or ArgumentException)
            {
                // Category lists are best effort; malformed XML simply yields no categories.
                return result;
            }

            var nodes = containerNodes.Count > 0 ? containerNodes : looseNodes;
            var order = 0;
            foreach (var node in nodes)
            {
                var id = node.GetAttribute("id") ?? node.Get("id");
                var name = VodText.Clean(node.Get("name"));
                if (name.Length == 0) name = VodText.Clean(node.Text);
                if (string.IsNullOrWhiteSpace(id) || name.Length == 0) continue;
                result.Add(new VodSiteCategory
                {
                    SiteId = site.Id,
                    SiteName = site.Name,
                    Id = id!,
                    Name = name,
                    ParentId = node.GetAttribute("pid") ?? node.GetAttribute("type_pid") ?? string.Empty,
                    Order = order++
                });
            }
            return result;
        }
    }
}
