using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace D365Assistant.Core.Models.Config
{
    public class DataverseConfig
    {
        public string Url { get; set; } = "";
        public string ApiVersion { get; set; } = "9.2";
        public string UserId { get; set; } = "";
        [System.Text.Json.Serialization.JsonIgnore]
        public bool IsConfigured => Uri.TryCreate(Url, UriKind.Absolute, out _);
        [System.Text.Json.Serialization.JsonIgnore]
        public string ApiBase => $"{Url.TrimEnd('/')}/api/data/v{ApiVersion}";
        [System.Text.Json.Serialization.JsonIgnore]
        public string Scope => $"{Url.TrimEnd('/')}/.default";
    }
}
