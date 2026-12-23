using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>
    /// Parses the JSON flavour of the AppleCMS list protocol. Field names are matched by priority
    /// because older MacCMS forks use <c>vod_name</c> while newer ones answer <c>name</c>.
    /// </summary>
    public static class AppleCmsJsonParser
    {
        public static IReadOnlyList<VodItem> Parse(string payload, VodSite site)
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            var list = root;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (!root.TryGetProperty("list", out list) && !root.TryGetProperty("data", out list))
                    throw new InvalidDataException("AppleCMS JSON has no list");
            }
            if (list.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("AppleCMS JSON list is not an array");

            var items = new List<VodItem>(list.GetArrayLength());
            foreach (var node in list.EnumerateArray())
            {
                if (node.ValueKind != JsonValueKind.Object) continue;
                var title = VodText.Clean(Text(node, "vod_name", "name", "title"));
                if (title.Length == 0) continue;

                var vodId = Text(node, "vod_id", "id", "vid");
                var updateTime = VodText.Clean(Text(node, "vod_time", "last", "update"));
                items.Add(new VodItem
                {
                    SiteId = site.Id,
                    SiteName = site.Name,
                    SiteOrder = site.Order,
                    IsPrimarySite = site.Primary,
                    Format = site.Format,
                    VodId = vodId,
                    Title = title,
                    Year = VodText.Clean(Text(node, "vod_year", "year")),
                    TypeName = VodText.Clean(Text(node, "vod_class", "type_name", "class", "type")),
                    CategoryName = VodText.Clean(Text(node, "type_name")),
                    Area = VodText.Clean(Text(node, "vod_area", "area")),
                    Lang = VodText.Clean(Text(node, "vod_lang", "lang")),
                    Remarks = VodText.Clean(Text(node, "vod_remarks", "remarks", "note")),
                    Pic = VodText.ResolveUrl(Text(node, "vod_pic", "pic", "pic_url"), site.Api),
                    Actor = VodText.Clean(Text(node, "vod_actor", "actor")),
                    Director = VodText.Clean(Text(node, "vod_director", "director")),
                    Description = VodText.Clean(Text(node, "vod_content", "vod_blurb", "content", "des", "blurb")),
                    UpdateTime = updateTime,
                    UpdateTicks = VodText.ParseTicks(updateTime),
                    PlayUrl = Text(node, "vod_play_url", "play_url"),
                    DetailApiUrl = VodApiUrl.DetailUrl(site.Api, vodId)
                });
            }
            return items;
        }

        /// <summary>
        /// Reads a field as text: some sites return numbers (<c>"vod_id": 123</c>) and a JSON
        /// <c>0</c>/<c>""</c> must stay indistinguishable from a missing field.
        /// </summary>
        static string Text(JsonElement node, params string[] names)
        {
            foreach (var name in names)
            {
                if (!node.TryGetProperty(name, out var value)) continue;
                switch (value.ValueKind)
                {
                    case JsonValueKind.String:
                        return value.GetString() ?? string.Empty;
                    case JsonValueKind.Number:
                        return value.GetRawText();
                    case JsonValueKind.True:
                    case JsonValueKind.False:
                        return value.GetBoolean() ? "1" : "0";
                }
            }
            return string.Empty;
        }

        /// <summary>Parses the <c>class</c> array returned by <c>ac=list</c>.</summary>
        public static IReadOnlyList<VodSiteCategory> ParseCategories(string payload, VodSite site)
        {
            var result = new List<VodSiteCategory>();
            if (string.IsNullOrWhiteSpace(payload)) return result;
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (!TryGetClasses(root, out var classes)) return result;

            var order = 0;
            foreach (var node in classes.EnumerateArray())
            {
                if (node.ValueKind != JsonValueKind.Object) continue;
                var id = Text(node, "type_id", "id", "tid");
                var name = VodText.Clean(Text(node, "type_name", "name"));
                if (id.Length == 0 || name.Length == 0) continue;
                result.Add(new VodSiteCategory
                {
                    SiteId = site.Id,
                    SiteName = site.Name,
                    Id = id,
                    Name = name,
                    ParentId = Text(node, "type_pid", "pid"),
                    Order = order++
                });
            }
            return result;
        }

        static bool TryGetClasses(JsonElement root, out JsonElement classes)
        {
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("class", out classes) && classes.ValueKind == JsonValueKind.Array) return true;
                if (root.TryGetProperty("classes", out classes) && classes.ValueKind == JsonValueKind.Array) return true;
                if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
                    return TryGetClasses(data, out classes);
            }
            classes = default;
            return false;
        }
    }
}
