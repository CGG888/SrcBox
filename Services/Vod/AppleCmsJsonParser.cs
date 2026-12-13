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
    }
}
