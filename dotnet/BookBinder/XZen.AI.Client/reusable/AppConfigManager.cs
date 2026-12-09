using Microsoft.Extensions.Configuration;

using Newtonsoft.Json; // For JsonProperty attribute

namespace XZen.AI.Workflows.reusable
{
    public class AppConfigManager
    {
        /// <summary>Configuration file name. Configurable; defaults to "config.json".</summary>
        public static string ConfigFileName { get; set; } = "config.json";

        public static ApplicationConfiguration LoadFromJson(string json)
        {
            return JsonConvert.DeserializeObject<ApplicationConfiguration>(json);
        }
        public static ApplicationConfiguration LoadFromConfiguration(IConfiguration system)
        {
            string secretRootDirectory = system.GetSection("appSettings").GetSection("secretRootPath").Value;
            var filePath = Path.Combine(secretRootDirectory, ConfigFileName);
            if (!System.IO.File.Exists(filePath))
            {
                throw new System.IO.FileNotFoundException($"Configuration file not found: {filePath}");
            }
            
            string json = System.IO.File.ReadAllText(filePath);
            return LoadFromJson(json);
        }

        /// <summary>Serialize only the top-level scalar settings (everything except <c>genai</c>, <c>log</c>, <c>snapshot</c>) as indented JSON.</summary>
        public static string GetAppSettingsJson(string path)
        {
            var cfg = LoadFromJson(System.IO.File.ReadAllText(path));
            var app = new AppSettingsConfig
            {
                AppName = cfg.AppName,
                Owner = cfg.Owner,
                Version = cfg.Version,
                Website = cfg.Website,
                InstalledOn = cfg.InstalledOn,
                Licence = cfg.Licence,
                RootFolder = cfg.RootFolder,
                AllowFileRead = cfg.AllowFileRead,
                AllowFileWrite = cfg.AllowFileWrite,
                AllowShell = cfg.AllowShell,
                Byod = cfg.Byod,
                Offline = cfg.Offline,
                UseFactoryMethod = cfg.UseFactoryMethod,
            };
            return JsonConvert.SerializeObject(app, Formatting.Indented);
        }

        /// <summary>Merge the incoming scalar settings into config.json (preserving <c>genai</c>) and write it back.</summary>
        public static void SaveAppSettings(string path, string appJson)
        {
            var cfg = LoadFromJson(System.IO.File.ReadAllText(path));
            var incoming = JsonConvert.DeserializeObject<AppSettingsConfig>(appJson)
                ?? throw new ArgumentException("Invalid app config JSON.");

            cfg.AppName = incoming.AppName;
            cfg.Owner = incoming.Owner;
            cfg.Version = incoming.Version;
            cfg.Website = incoming.Website;
            cfg.InstalledOn = incoming.InstalledOn;
            cfg.Licence = incoming.Licence;
            cfg.RootFolder = incoming.RootFolder;
            cfg.AllowFileRead = incoming.AllowFileRead;
            cfg.AllowFileWrite = incoming.AllowFileWrite;
            cfg.AllowShell = incoming.AllowShell;
            cfg.Byod = incoming.Byod;
            cfg.Offline = incoming.Offline;
            cfg.UseFactoryMethod = incoming.UseFactoryMethod;

            var settings = new JsonSerializerSettings
            {
                Formatting = Formatting.Indented,
                NullValueHandling = NullValueHandling.Ignore,
            };
            System.IO.File.WriteAllText(path, JsonConvert.SerializeObject(cfg, settings));
        }
    }

    public class ApplicationConfiguration
    {
        [JsonProperty("appname")]
        public string AppName { get; set; } = "BookWriter";

        [JsonProperty("owner")]
        public string Owner { get; set; }

        [JsonProperty("version")]
        public string Version { get; set; } = "1.0.0";

        [JsonProperty("website")]
        public string Website { get; set; }

        [JsonProperty("installed_on")]
        public DateTime? InstalledOn { get; set; }

        [JsonProperty("licence")]
        public string Licence { get; set; }

        [JsonProperty("rootfolder")]
        public string RootFolder { get; set; }

        [JsonProperty("allow_file_read")]
        public string AllowFileRead { get; set; }

        [JsonProperty("allow_file_write")]
        public string AllowFileWrite { get; set; }

        [JsonProperty("allow_shell")]
        public string AllowShell { get; set; }

        [JsonProperty("byod")]
        public string Byod { get; set; }

        [JsonProperty("offline")]
        public string Offline { get; set; }

        [JsonProperty("use_factory_method")]
        public string UseFactoryMethod { get; set; }

        [JsonProperty("log")]
        public AppLogConfig Log { get; set; }

        [JsonProperty("snapshot")]
        public SnapshotConfig Snapshot { get; set; }

        [JsonProperty("genai")]
        public GenAIConfig GenAI { get; set; } = new GenAIConfig();
    }

    /// <summary>Top-level scalar application settings managed by the App Configuration tab (excludes genai/log/snapshot).</summary>
    public class AppSettingsConfig
    {
        [JsonProperty("appname")] public string AppName { get; set; }
        [JsonProperty("owner")] public string Owner { get; set; }
        [JsonProperty("version")] public string Version { get; set; }
        [JsonProperty("website")] public string Website { get; set; }
        [JsonProperty("installed_on")] public DateTime? InstalledOn { get; set; }
        [JsonProperty("licence")] public string Licence { get; set; }
        [JsonProperty("rootfolder")] public string RootFolder { get; set; }
        [JsonProperty("allow_file_read")] public string AllowFileRead { get; set; }
        [JsonProperty("allow_file_write")] public string AllowFileWrite { get; set; }
        [JsonProperty("allow_shell")] public string AllowShell { get; set; }
        [JsonProperty("byod")] public string Byod { get; set; }
        [JsonProperty("offline")] public string Offline { get; set; }
        [JsonProperty("use_factory_method")] public string UseFactoryMethod { get; set; }
    }

    public class AppLogConfig
    {
        [JsonProperty("level")]
        public string Level { get; set; } = "Warning";

        [JsonProperty("file")]
        public string File { get; set; }

        [JsonProperty("file_roling")] // Typo in original JSON: "roling" instead of "rolling"
        public string FileRolling { get; set; }

        [JsonProperty("content_type")]
        public string ContentType { get; set; }
    }

    public class SnapshotConfig
    {
        [JsonProperty("storage-type")] // Hyphenated property name
        public string StorageType { get; set; }

        [JsonProperty("config")]
        public Dictionary<string, string> Config { get; set; }
    }


    public class GenAIConfig
    {
        [JsonProperty("credentials")]
        public List<GenAICredentialConfig> Credentials { get; set; } = new List<GenAICredentialConfig>();

        [JsonProperty("pools")]
        public Dictionary<string, List<string>> Pools { get; set; } = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        [JsonProperty("usecase")]
        public Dictionary<string, string> Usecase { get; set; } = new Dictionary<string, string>();


        [JsonProperty("default-pool")]
        public string DefaultPool { get; set; }
    }

    public class GenAICredentialConfig
    {
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("email")] public string Email { get; set; }
        [JsonProperty("type")] public string Type { get; set; }
        [JsonProperty("sdktype")] public string SdkType { get; set; }
        [JsonProperty("model")] public string Model { get; set; }
        [JsonProperty("api_key")] public string ApiKey { get; set; }
        [JsonProperty("key")] public string Key { get; set; }
        [JsonProperty("url")] public string Url { get; set; }
        [JsonProperty("timeout_seconds")] public int? TimeoutSeconds { get; set; }
        [JsonProperty("config")] public Dictionary<string, string> Config { get; set; }
    }

    public class Usecase
    {
        [JsonProperty("default")]
        public string Default { get; set; }

        [JsonProperty("segment_generation")]
        public string SegmentGeneration { get; set; }

        [JsonProperty("chapter_generation")]
        public string ChapterGeneration { get; set; }

        [JsonProperty("book_generation")]
        public string BookGeneration { get; set; }
    }

}
