using System;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace JobSniper.Models
{
    public class WorkflowConfig
    {
        public string CareerRootDir { get; set; } = "";
        public string ActiveCvDirOverride { get; set; } = "";
        public string ArchiveDirOverride { get; set; } = "";
        public string MasterProfilePathOverride { get; set; } = "";
        public string CvFileNameFilter { get; set; } = "cv";
        public string ExportFilePrefix { get; set; } = "CV_";

        public string GetEffectiveActiveCvDir()
        {
            if (!string.IsNullOrWhiteSpace(ActiveCvDirOverride))
                return ActiveCvDirOverride.Trim();

            if (!string.IsNullOrWhiteSpace(CareerRootDir))
            {
                string root = CareerRootDir.Trim();
                string standardSubdir = Path.Combine(root, "01_Aktivni_CV");
                if (Directory.Exists(standardSubdir))
                    return standardSubdir;

                // If the user pointed CareerRootDir directly at a folder containing CV files, use it directly
                if (Directory.Exists(root))
                {
                    try
                    {
                        bool hasDirectCvFiles = Directory.EnumerateFiles(root)
                            .Any(f =>
                            {
                                string ext = Path.GetExtension(f);
                                bool validExt = ext.Equals(".html", StringComparison.OrdinalIgnoreCase)
                                             || ext.Equals(".htm", StringComparison.OrdinalIgnoreCase)
                                             || ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase);
                                if (!validExt) return false;
                                string filter = (CvFileNameFilter ?? "").Trim();
                                return string.IsNullOrEmpty(filter) ||
                                       Path.GetFileNameWithoutExtension(f).Contains(filter, StringComparison.OrdinalIgnoreCase);
                            });

                        if (hasDirectCvFiles)
                            return root;
                    }
                    catch
                    {
                        // Ignore I/O probe errors and fall back to standard subfolder path
                    }
                }

                return standardSubdir;
            }

            return "";
        }

        public string GetEffectiveArchiveDir()
        {
            if (!string.IsNullOrWhiteSpace(ArchiveDirOverride))
                return ArchiveDirOverride.Trim();

            if (!string.IsNullOrWhiteSpace(CareerRootDir))
                return Path.Combine(CareerRootDir.Trim(), "02_Odeslano_AI3");

            return Path.Combine(AppContext.BaseDirectory, "Data", "Archive");
        }

        public string GetEffectiveMasterProfilePath()
        {
            if (!string.IsNullOrWhiteSpace(MasterProfilePathOverride))
                return MasterProfilePathOverride.Trim();

            string activeDir = GetEffectiveActiveCvDir();
            if (!string.IsNullOrWhiteSpace(activeDir))
            {
                string inActive = Path.Combine(activeDir, "master_profile.md");
                if (File.Exists(inActive))
                    return inActive;
            }

            if (!string.IsNullOrWhiteSpace(CareerRootDir))
            {
                string root = CareerRootDir.Trim();
                string[] fallbacks =
                {
                    Path.Combine(root, "master_profile.md"),
                    Path.Combine(root, "00_Master", "master_profile.md")
                };

                foreach (var candidate in fallbacks)
                {
                    if (File.Exists(candidate))
                        return candidate;
                }
            }

            return !string.IsNullOrWhiteSpace(activeDir)
                ? Path.Combine(activeDir, "master_profile.md")
                : "";
        }

        public string GetNormalizedExportPrefix()
        {
            string raw = (ExportFilePrefix ?? "").Trim();
            if (string.IsNullOrEmpty(raw))
                return "CV_";

            return raw.EndsWith("_", StringComparison.Ordinal) ? raw : $"{raw}_";
        }
    }

    public static class WorkflowConfigStore
    {
        private static readonly object SyncLock = new();

        public static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static string DataDirectory => Path.Combine(AppContext.BaseDirectory, "Data");
        public static string ConfigFilePath => Path.Combine(DataDirectory, "workflow_config.json");
        public static string FallbackCvCatalogPath => Path.Combine(DataDirectory, "cv_catalog.json");

        private static WorkflowConfig? _current;

        public static WorkflowConfig Current
        {
            get
            {
                lock (SyncLock)
                {
                    return _current ??= LoadInternal();
                }
            }
        }

        public static WorkflowConfig Reload()
        {
            lock (SyncLock)
            {
                _current = LoadInternal();
                return _current;
            }
        }

        public static void Save(WorkflowConfig config)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));

            lock (SyncLock)
            {
                Directory.CreateDirectory(DataDirectory);
                string json = JsonSerializer.Serialize(config, JsonOptions);
                File.WriteAllText(ConfigFilePath, json);
                _current = config;
            }
        }

        private static WorkflowConfig LoadInternal()
        {
            try
            {
                if (File.Exists(ConfigFilePath))
                {
                    string json = File.ReadAllText(ConfigFilePath);
                    var loaded = JsonSerializer.Deserialize<WorkflowConfig>(json, JsonOptions);
                    if (loaded != null)
                        return loaded;
                }
            }
            catch
            {
                // Fall back to empty defaults if config file is corrupted
            }

            return new WorkflowConfig();
        }
    }
}
