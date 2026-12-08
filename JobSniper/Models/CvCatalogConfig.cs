using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace JobSniper.Models
{
    public class CvCatalogFile
    {
        [JsonPropertyName("defaultQuickReply")]
        public string DefaultQuickReply { get; set; } = "";

        [JsonPropertyName("cvs")]
        public Dictionary<string, CvMetadataEntry> Cvs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public class CvMetadataEntry
    {
        [JsonPropertyName("label")]
        public string? Label { get; set; }

        [JsonPropertyName("icon")]
        public string? Icon { get; set; }

        [JsonPropertyName("order")]
        public int? Order { get; set; }

        [JsonPropertyName("weight")]
        public int Weight { get; set; } = 3;

        [JsonPropertyName("keywords")]
        public List<string> Keywords { get; set; } = new();

        [JsonPropertyName("quickReply")]
        public string? QuickReply { get; set; }

        [JsonPropertyName("hidden")]
        public bool Hidden { get; set; } = false;
    }

    public class ActiveCvInfo
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = "";

        [JsonPropertyName("label")]
        public string Label { get; set; } = "";

        [JsonPropertyName("icon")]
        public string Icon { get; set; } = "📄";

        [JsonPropertyName("hasPdf")]
        public bool HasPdf { get; set; }

        [JsonPropertyName("hasHtml")]
        public bool HasHtml { get; set; }

        [JsonPropertyName("filePath")]
        public string FilePath { get; set; } = "";

        [JsonPropertyName("keywords")]
        public List<string> Keywords { get; set; } = new();

        [JsonPropertyName("weight")]
        public int Weight { get; set; } = 3;

        [JsonPropertyName("quickReply")]
        public string QuickReply { get; set; } = "";
    }
}
