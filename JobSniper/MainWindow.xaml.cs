using JobSniper.AiServices;
using JobSniper.AiServices.Steps;
using JobSniper.Models;
using JobSniper.Plugins;
using JobSniper.Private;
using JobSniper.Scrapers;
using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.CompilerServices;
using System.Security.Policy;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using static System.Runtime.InteropServices.JavaScript.JSType;
namespace JobSniper
{
    public partial class MainWindow : Window
    {

        private string? _cachedProfileSummary = null;
        private System.Windows.Threading.DispatcherTimer? _searchTimer;
        private List<Plugins.IWebActionPlugin> _webPlugins = new List<Plugins.IWebActionPlugin>();
        private PrivateAiWorkflow? _privateAiWorkflow;
        private Plugins.BrowserBridge? _browserBridge;
        private int? _currentFilterStatus = null;
        private bool _isShowingDuplicates = false;
        public ObservableCollection<JobOffer> DatabaseOfJobs { get; set; } = new ObservableCollection<JobOffer>();
        public ObservableCollection<JobOffer> SessionDuplicates { get; set; } = new ObservableCollection<JobOffer>();
        public ObservableCollection<CompanyProfile> CrmProfiles { get; set; } = new ObservableCollection<CompanyProfile>();
        public ObservableCollection<TrackedWord> TrackedKeywords { get; set; } = new ObservableCollection<TrackedWord>();
        private List<KeywordItem> _myKeywords = new List<KeywordItem>();

        private Dictionary<string, Type> _availableScrapers = new Dictionary<string, Type>();
        // Paměť pro rychlé hledání reputace
        private Dictionary<string, int> _companyReputationCache = new Dictionary<string, int>();
        private Dictionary<string, string> _companyIdCache = new Dictionary<string, string>();
        private readonly string dataFolder = "Data";
        private AiConfig _aiConfig = new AiConfig();
        private readonly string aiConfigFilePath = Path.Combine("Data", "aiconfig.json");
        private readonly string urlsFilePath = Path.Combine("Data", "urls.json");
        private readonly string jobsFilePath = Path.Combine("Data", "jobs.json");
        private readonly string blacklistFilePath = Path.Combine("Data", "blacklist.json");
        private readonly string keywordsFilePath = Path.Combine("Data", "keywords.json");

        private List<ScrapeUrl> savedUrls = new List<ScrapeUrl>();
        private List<string> blacklistedCompanies = new List<string>();
        private readonly string crmFilePath = Path.Combine("Data", "crm_companies.json");
        private List<CompanyProfile> crmProfiles = new List<CompanyProfile>();
        private EvaluationRepository? _evaluationRepo;
        private readonly string evaluationsFilePath = Path.Combine("Data", "evaluations.json");
        private enum EngineState { Idle, Running, Cancelling }
        private EngineState _engineState = EngineState.Idle;
        private CancellationTokenSource? _scraperCts;
        private readonly string autoStartFilePath = Path.Combine("Data", "autostart.config");
        private void LoadAiConfig()
        {
            if (File.Exists(aiConfigFilePath))
            {
                try
                {
                    _aiConfig = JsonSerializer.Deserialize<AiConfig>(File.ReadAllText(aiConfigFilePath)) ?? new AiConfig();
                }
                catch { /* Ignorovat chyby JSONu a použít defaultní hodnoty */ }
            }

            // Projít do UI
            TxtCvPath.Text = _aiConfig.MasterCvPath;
            TxtLmStudioUrl.Text = string.IsNullOrWhiteSpace(_aiConfig.LmStudioUrl) ? "http://127.0.0.1:1234/v1/chat/completions" : _aiConfig.LmStudioUrl;
        }

        private void BtnSaveAiConfig_Click(object sender, RoutedEventArgs e)
        {
            _aiConfig.MasterCvPath = TxtCvPath.Text.Trim();
            _aiConfig.LmStudioUrl = TxtLmStudioUrl.Text.Trim();

            File.WriteAllText(aiConfigFilePath, JsonSerializer.Serialize(_aiConfig, new JsonSerializerOptions { WriteIndented = true }));

            MessageBox.Show("AI Configuration saved successfully.", "Settings Saved", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnBrowseCv_Click(object sender, RoutedEventArgs e)
        {
            var openFileDialog = new OpenFileDialog
            {
                Title = "Select Master CV",
                Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            };

            if (openFileDialog.ShowDialog() == true)
            {
                TxtCvPath.Text = openFileDialog.FileName;
            }
        }

        private void LoadWorkflowConfig()
        {
            var cfg = WorkflowConfigStore.Reload();
            TxtCareerRootDir.Text = cfg.CareerRootDir;
            TxtActiveCvDir.Text = cfg.ActiveCvDirOverride;
            TxtArchiveDir.Text = cfg.ArchiveDirOverride;
            TxtMasterProfilePath.Text = cfg.MasterProfilePathOverride;
            TxtCvFileFilter.Text = cfg.CvFileNameFilter;
            TxtExportFilePrefix.Text = cfg.ExportFilePrefix;
            RefreshWorkflowStatusPreview();
        }

        private WorkflowConfig BuildWorkflowConfigFromUi()
        {
            return new WorkflowConfig
            {
                CareerRootDir = TxtCareerRootDir.Text.Trim(),
                ActiveCvDirOverride = TxtActiveCvDir.Text.Trim(),
                ArchiveDirOverride = TxtArchiveDir.Text.Trim(),
                MasterProfilePathOverride = TxtMasterProfilePath.Text.Trim(),
                CvFileNameFilter = TxtCvFileFilter.Text.Trim(),
                ExportFilePrefix = TxtExportFilePrefix.Text.Trim()
            };
        }

        private void RefreshWorkflowStatusPreview()
        {
            if (TxtWorkflowStatus == null) return;

            var wf = _privateAiWorkflow ?? new PrivateAiWorkflow();
            string activeDir = wf.ResolveActiveCvDir();
            bool activeExists = !string.IsNullOrWhiteSpace(activeDir) && Directory.Exists(activeDir);
            string archiveDir = wf.ResolveOutDirBase();
            string masterPath = wf.ResolveMasterProfilePath();
            bool masterExists = !string.IsNullOrWhiteSpace(masterPath) && File.Exists(masterPath);
            var cvs = wf.GetAvailableCvs();
            wf.LoadCvCatalog(out string? catalogLoadedFrom);

            string activeStatus = string.IsNullOrWhiteSpace(activeDir)
                ? "⚠️ Není nastaveno (vyber Career Root nebo Active CV Folder)"
                : activeExists
                    ? $"✅ {activeDir}"
                    : $"⚠️ Nenalezeno: {activeDir}";

            string masterStatus = masterExists
                ? $"✅ {Path.GetFileName(masterPath)}"
                : (string.IsNullOrWhiteSpace(masterPath) ? "⚠️ nenastaveno" : $"⚠️ nenalezeno ({masterPath})");

            string cvListSummary = cvs.Count > 0
                ? string.Join(", ", cvs.Select(c => $"{c.Icon} {c.Label} [{c.Id}]"))
                : "žádná CV nebyla nalezena";

            string catalogInfo = !string.IsNullOrEmpty(catalogLoadedFrom)
                ? $"✅ {catalogLoadedFrom}"
                : "ℹ️ zatím bez cv_catalog.json (použita auto-detekce názvů)";

            TxtWorkflowStatus.Text =
                $"Active CV: {activeStatus}\n" +
                $"Archiv: {archiveDir}   |   Master profile: {masterStatus}\n" +
                $"Nalezená CV ({cvs.Count}): {cvListSummary}\n" +
                $"Katalog metadat: {catalogInfo}";
        }

        private void BtnSaveWorkflowConfig_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var cfg = BuildWorkflowConfigFromUi();
                WorkflowConfigStore.Save(cfg);
                RefreshWorkflowStatusPreview();

                var wf = _privateAiWorkflow ?? new PrivateAiWorkflow();
                var cvs = wf.GetAvailableCvs();
                LogToConsole($"[Settings] Workflow nastavení uloženo do {WorkflowConfigStore.ConfigFilePath} (nalezeno {cvs.Count} CV).");

                MessageBox.Show(
                    $"Nastavení uloženo do:\n{WorkflowConfigStore.ConfigFilePath}\n\nNalezeno CV: {cvs.Count}\nZměna se v Chrome doplňku projeví okamžitě po kliknutí na ↻.",
                    "Workflow Settings Saved",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Nepodařilo se uložit nastavení:\n{ex.Message}", "Chyba", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnRescanCvs_Click(object sender, RoutedEventArgs e)
        {
            WorkflowConfigStore.Reload();
            RefreshWorkflowStatusPreview();
            var wf = _privateAiWorkflow ?? new PrivateAiWorkflow();
            LogToConsole($"[Settings] Rescan CV dokončen: nalezeno {wf.GetAvailableCvs().Count} CV.");
        }

        private void BtnSyncCvCatalog_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Uložíme aktuální hodnoty z polí, aby synchronizace běžela nad čerstvě vybranou složkou
                WorkflowConfigStore.Save(BuildWorkflowConfigFromUi());

                var wf = _privateAiWorkflow ?? new PrivateAiWorkflow();
                var res = wf.SyncOrCreateCvCatalog();
                RefreshWorkflowStatusPreview();

                if (!res.Success)
                {
                    MessageBox.Show(res.Message, "Sync cv_catalog.json", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                LogToConsole($"[Settings] {res.Message} ({res.CatalogPath})");

                Process.Start(new ProcessStartInfo(res.CatalogPath)
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Chyba při synchronizaci cv_catalog.json:\n{ex.Message}", "Chyba", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static string? BrowseForFolder(string title, string currentPath)
        {
            var dialog = new OpenFolderDialog
            {
                Title = title
            };
            if (!string.IsNullOrWhiteSpace(currentPath) && Directory.Exists(currentPath))
            {
                dialog.InitialDirectory = currentPath;
            }

            return dialog.ShowDialog() == true ? dialog.FolderName : null;
        }

        private void BtnBrowseCareerRoot_Click(object sender, RoutedEventArgs e)
        {
            string? picked = BrowseForFolder("Vyber kořenovou složku kariéry (např. Kariera_a_CV)", TxtCareerRootDir.Text.Trim());
            if (!string.IsNullOrEmpty(picked))
                TxtCareerRootDir.Text = picked;
        }

        private void BtnBrowseActiveCvDir_Click(object sender, RoutedEventArgs e)
        {
            string initial = !string.IsNullOrWhiteSpace(TxtActiveCvDir.Text) ? TxtActiveCvDir.Text.Trim() : TxtCareerRootDir.Text.Trim();
            string? picked = BrowseForFolder("Vyber složku s aktivními CV (.html / .pdf)", initial);
            if (!string.IsNullOrEmpty(picked))
                TxtActiveCvDir.Text = picked;
        }

        private void BtnBrowseArchiveDir_Click(object sender, RoutedEventArgs e)
        {
            string initial = !string.IsNullOrWhiteSpace(TxtArchiveDir.Text) ? TxtArchiveDir.Text.Trim() : TxtCareerRootDir.Text.Trim();
            string? picked = BrowseForFolder("Vyber archivní složku pro odeslané přihlášky", initial);
            if (!string.IsNullOrEmpty(picked))
                TxtArchiveDir.Text = picked;
        }

        private void BtnBrowseMasterProfile_Click(object sender, RoutedEventArgs e)
        {
            var openFileDialog = new OpenFileDialog
            {
                Title = "Vyber Master Profile (.md / .txt)",
                Filter = "Markdown & Text (*.md;*.txt)|*.md;*.txt|All files (*.*)|*.*"
            };

            string current = TxtMasterProfilePath.Text.Trim();
            string? initialDir = !string.IsNullOrWhiteSpace(current) ? Path.GetDirectoryName(current) : TxtCareerRootDir.Text.Trim();
            if (!string.IsNullOrWhiteSpace(initialDir) && Directory.Exists(initialDir))
            {
                openFileDialog.InitialDirectory = initialDir;
            }

            if (openFileDialog.ShowDialog() == true)
            {
                TxtMasterProfilePath.Text = openFileDialog.FileName;
            }
        }
        public MainWindow()
        {
            InitializeComponent();
            if (!Directory.Exists(dataFolder))
            {
                Directory.CreateDirectory(dataFolder);
            }
            _searchTimer = new System.Windows.Threading.DispatcherTimer();
            _searchTimer.Interval = TimeSpan.FromMilliseconds(500);
            _searchTimer.Tick += SearchTimer_Tick;

            var scraperTypes = Assembly.GetExecutingAssembly().GetTypes()
                .Where(t => typeof(IScraper).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract);
            foreach (var type in scraperTypes)
            {
                var instance = (IScraper)Activator.CreateInstance(type);
                _availableScrapers[instance.Name] = type;
            }

            CmbScrapers.ItemsSource = _availableScrapers.Keys.ToList();
            if (CmbScrapers.Items.Count > 0) CmbScrapers.SelectedIndex = 0;

            ShowDashboard();

            // PŘIDÁNO: Načítání spustíme až ve chvíli, kdy už je okno fyzicky vidět na obrazovce
            this.Loaded += MainWindow_Loaded;
        }
        private void ChkToggleBan_Click(object sender, RoutedEventArgs e)
        {
            if (sender is CheckBox chk && chk.Tag is KeywordItem kwItem)
            {
                // IsBanned stav se už v modelu změnil automaticky díky {Binding Mode=TwoWay}
                // My už jen musíme překreslit štítky (aby zmizely/objevily se v Třídičce) a uložit JSON.
                SaveKeywords();
                UpdateKeywordChips();
            }
        }
        private void LoadKeywords()
        {
            if (File.Exists(keywordsFilePath))
            {
                string json = File.ReadAllText(keywordsFilePath);
                try
                {
                    _myKeywords = JsonSerializer.Deserialize<List<KeywordItem>>(json) ?? new List<KeywordItem>();
                }
                catch
                {
                    // Zpětná kompatibilita: Pokud spadne na starém List<string>, zmigruj ho
                    var oldFormat = JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>();
                    _myKeywords = oldFormat.Select(k => new KeywordItem { Word = k, IsBanned = false }).ToList();
                    SaveKeywords();
                }
            }
            else
            {
                _myKeywords = new List<KeywordItem> { new KeywordItem { Word = "php", IsBanned = false } };
                SaveKeywords();
            }
            RefreshKeywordList();
        }

        // 3. Obsluha tlačítek Přidat/Smazat
        private void BtnAddKeyword_Click(object sender, RoutedEventArgs e)
        {
            string word = TxtNewKeyword.Text?.Trim().ToLower();
            bool isBanned = ChkIsAutoBan.IsChecked == true;

            if (!string.IsNullOrEmpty(word) && !_myKeywords.Any(k => k.Word == word))
            {
                _myKeywords.Add(new KeywordItem { Word = word, IsBanned = isBanned });
                SaveKeywords();
                RefreshKeywordList();
                UpdateKeywordChips();
                TxtNewKeyword.Text = "";
                ChkIsAutoBan.IsChecked = false; // Reset checkboxu po přidání
            }
        }

        private void BtnDeleteKeyword_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is KeywordItem kwItem)
            {
                _myKeywords.Remove(kwItem);
                SaveKeywords();
                RefreshKeywordList();
                UpdateKeywordChips();
            }
        }
        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);

            // Korektní ukončení HTTP serveru a uvolnění portu
            if (_browserBridge != null)
            {
                _browserBridge.Stop();
                System.Diagnostics.Debug.WriteLine("[System] Browser bridge stopped.");
            }
        }
        private void SaveKeywords() => File.WriteAllText(keywordsFilePath, JsonSerializer.Serialize(_myKeywords, new JsonSerializerOptions { WriteIndented = true }));

        private void RefreshKeywordList() { LstKeywords.ItemsSource = null; LstKeywords.ItemsSource = _myKeywords; }
        private void SearchTimer_Tick(object? sender, EventArgs e)
        {
            _searchTimer.Stop();

            if (DataGridJobs?.ItemsSource != null)
            {
                CollectionViewSource.GetDefaultView(DataGridJobs.ItemsSource).Refresh();
            }
        }
        // 1. Zajišťuje, že Cache je neustále aktuální
        private void RefreshCrmCache()
        {
            _companyReputationCache.Clear();
            foreach (var profile in CrmProfiles)
            {
                foreach (var alias in profile.Aliases)
                {
                    string normAlias = NormalizeCompanyName(alias);
                    if (!string.IsNullOrEmpty(normAlias) && !_companyReputationCache.ContainsKey(normAlias))
                    {
                        _companyReputationCache[normAlias] = profile.Reputation;
                    }
                }
            }
        }
        
        private static readonly HashSet<string> TrackingQueryParams = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "rps", "impressionId", "searchId", "cbToken", "fbclid", "gclid", "msclkid",
            "ref", "source", "ep", "utm_source", "utm_medium", "utm_campaign", "utm_term", "utm_content"
        };

        private static string CleanJobUrl(string? rawUrl)
        {
            if (string.IsNullOrWhiteSpace(rawUrl)) return "";

            string noHash = rawUrl.Split('#')[0].Trim();
            if (!Uri.TryCreate(noHash, UriKind.Absolute, out var uri))
                return noHash;

            string basePath = uri.GetLeftPart(UriPartial.Path);

            // Standard jobs.cz detail URLs (/rpd/<id>/ or /pd/<id>/) never need query params
            bool isJobsCzHost = uri.Host.Equals("jobs.cz", StringComparison.OrdinalIgnoreCase) ||
                                uri.Host.EndsWith(".jobs.cz", StringComparison.OrdinalIgnoreCase);

            if (isJobsCzHost && Regex.IsMatch(uri.AbsolutePath, @"^/(?:r?pd)/\d+/?$", RegexOptions.IgnoreCase))
            {
                return basePath;
            }

            if (string.IsNullOrEmpty(uri.Query) || uri.Query == "?")
                return basePath;

            var keptParams = new List<string>();
            foreach (string part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eqIdx = part.IndexOf('=');
                string key = eqIdx >= 0 ? part.Substring(0, eqIdx) : part;
                string decodedKey = Uri.UnescapeDataString(key);

                if (TrackingQueryParams.Contains(decodedKey) ||
                    decodedKey.StartsWith("utm_", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                keptParams.Add(part);
            }

            return keptParams.Count > 0
                ? $"{basePath}?{string.Join("&", keptParams)}"
                : basePath;
        }

        private static string? ExtractJobsCzAdId(string? rawUrl)
        {
            if (string.IsNullOrWhiteSpace(rawUrl)) return null;

            string noHash = rawUrl.Split('#')[0].Trim();
            if (!Uri.TryCreate(noHash, UriKind.Absolute, out var uri))
                return null;

            bool isJobsCzHost = uri.Host.Equals("jobs.cz", StringComparison.OrdinalIgnoreCase) ||
                                uri.Host.EndsWith(".jobs.cz", StringComparison.OrdinalIgnoreCase);
            if (!isJobsCzHost) return null;

            var pathMatch = Regex.Match(uri.AbsolutePath, @"/(?:r?pd|share|detail-pozice)/(\d{6,})(?:/|$)", RegexOptions.IgnoreCase);
            if (pathMatch.Success)
                return pathMatch.Groups[1].Value;

            var queryMatch = Regex.Match(uri.Query, @"(?:^|[?&])(?:id|jobAdId)=(\d{6,})(?:&|$)", RegexOptions.IgnoreCase);
            if (queryMatch.Success)
                return queryMatch.Groups[1].Value;

            return null;
        }

        private static string NormalizeUrlForComparison(string? rawUrl)
        {
            string cleaned = CleanJobUrl(rawUrl);
            if (string.IsNullOrEmpty(cleaned)) return "";

            if (!Uri.TryCreate(cleaned, UriKind.Absolute, out var uri))
                return cleaned.TrimEnd('/').ToLowerInvariant();

            string host = uri.Host.ToLowerInvariant();
            if (host.StartsWith("www.")) host = host.Substring(4);

            string path = uri.AbsolutePath.TrimEnd('/');
            string query = uri.Query;
            return $"{host}{path}{query}".ToLowerInvariant();
        }

        private static bool IsSafeUrlQueryPrefix(string candidate, string prefix)
        {
            if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(prefix)) return false;
            string c = candidate.TrimEnd('/');
            string p = prefix.TrimEnd('/');
            if (c.Equals(p, StringComparison.OrdinalIgnoreCase)) return true;
            if (!c.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return false;

            char nextChar = c[p.Length];
            return nextChar == '?' || nextChar == '&';
        }

        private JobOffer? FindJobByUrl(string? rawUrl)
        {
            if (string.IsNullOrWhiteSpace(rawUrl)) return null;

            string normIncoming = NormalizeUrlForComparison(rawUrl);
            string cleanIncoming = CleanJobUrl(rawUrl);

            // 1. Exact normalized match (handles tracking params like &rps=0&impressionId=, www., trailing slash)
            var exactMatch = DatabaseOfJobs.FirstOrDefault(job =>
                (!string.IsNullOrWhiteSpace(job.PairingUrl) && NormalizeUrlForComparison(job.PairingUrl) == normIncoming) ||
                (!string.IsNullOrWhiteSpace(job.Url) && NormalizeUrlForComparison(job.Url) == normIncoming));

            if (exactMatch != null) return exactMatch;

            // 2. Jobs.cz cross-subdomain Job Ad ID auto-match (e.g. www.jobs.cz/rpd/2001567111/ <-> aaaauto.jobs.cz/detail-pozice?r=detail&id=2001567111)
            string? incomingJobsCzId = ExtractJobsCzAdId(rawUrl);
            if (!string.IsNullOrEmpty(incomingJobsCzId))
            {
                var jobsCzMatch = DatabaseOfJobs.FirstOrDefault(job =>
                    ExtractJobsCzAdId(job.PairingUrl) == incomingJobsCzId ||
                    ExtractJobsCzAdId(job.Url) == incomingJobsCzId);

                if (jobsCzMatch != null) return jobsCzMatch;
            }

            // 3. Safe query-extension match (e.g. manually entered PairingUrl with/without extra query params, never crossing different jobs.cz IDs)
            return DatabaseOfJobs.FirstOrDefault(job =>
            {
                string? jobIdFromUrl = ExtractJobsCzAdId(job.PairingUrl) ?? ExtractJobsCzAdId(job.Url);
                if (!string.IsNullOrEmpty(incomingJobsCzId) && !string.IsNullOrEmpty(jobIdFromUrl) &&
                    !incomingJobsCzId.Equals(jobIdFromUrl, StringComparison.Ordinal))
                {
                    return false;
                }

                string cleanPairing = CleanJobUrl(job.PairingUrl);
                if (!string.IsNullOrEmpty(cleanPairing) &&
                    (IsSafeUrlQueryPrefix(cleanIncoming, cleanPairing) || IsSafeUrlQueryPrefix(cleanPairing, cleanIncoming)))
                {
                    return true;
                }

                string cleanJobUrl = CleanJobUrl(job.Url);
                if (!string.IsNullOrEmpty(cleanJobUrl) &&
                    (IsSafeUrlQueryPrefix(cleanIncoming, cleanJobUrl) || IsSafeUrlQueryPrefix(cleanJobUrl, cleanIncoming)))
                {
                    return true;
                }

                return false;
            });
        }

        private async Task RunLocalAiWorkflowAsync(string jobUrl, string jobDescription)
        {
            try
            {
                LogToConsole("[Local AI] Starting evaluation pipeline...");
                string safeUrl = jobUrl.Split('#')[0];
                // 1. Load private Master CV (dynamically from settings)
                string privateCvPath = _aiConfig.MasterCvPath;

                if (string.IsNullOrWhiteSpace(privateCvPath) || !File.Exists(privateCvPath))
                {
                    LogToConsole("[Local AI Error] Master CV not found. Please set the correct path in the Settings tab.");
                    return;
                }
                string masterCv = await File.ReadAllTextAsync(privateCvPath);

                // 2. Initialize and run Chain of Thought pipeline
                string apiUrl = string.IsNullOrWhiteSpace(_aiConfig.LmStudioUrl) ? "http://127.0.0.1:1234/v1/chat/completions" : _aiConfig.LmStudioUrl;
                var localAi = new LmStudioClient(apiUrl);

                var pipeline = new AiPipelineOrchestrator(localAi);

                pipeline.AddStep(new AnalyzeCandidateProfileStep());
                pipeline.AddStep(new ExtractKeywordsStep());
                pipeline.AddStep(new EvaluateHardRequirementsStep());
                pipeline.AddStep(new EvaluateChancesStep());

                // FIX: Předáváme uloženou cache do orchestrátoru
                var result = await pipeline.RunPipelineAsync(safeUrl, jobDescription, masterCv, _cachedProfileSummary);

                // FIX: Po doběhu si vygenerovaný profil uložíme pro další inzeráty
                _cachedProfileSummary = result.CandidateProfileSummary;
                

                // 3. Save result to Database (Must be on UI Thread)
                Application.Current.Dispatcher.Invoke(() =>
                {
                    if (string.IsNullOrWhiteSpace(result.JobUrl)) return;

                    string safeUrl = CleanJobUrl(result.JobUrl);
                    Debug.WriteLine($"Pipeline completed for URL: {safeUrl} with evaluation: {result.FinalEvaluation}");

                    var existingJob = FindJobByUrl(safeUrl);

                    if (existingJob != null)
                    {
                        // Save via the existing EvaluationRepo to evaluations.json
                        _evaluationRepo.AddOrUpdateEvaluation(existingJob.JobId, result.FinalEvaluation, jobDescription);
                        existingJob.Evaluation = _evaluationRepo.GetEvaluation(existingJob.JobId);

                        LogToConsole($"[Local AI] Evaluation successfully saved for job: {existingJob.Title}");
                        CollectionViewSource.GetDefaultView(DatabaseOfJobs).Refresh();
                    }
                    else
                    {
                        LogToConsole($"[Local AI Warning] Received evaluation for unknown URL: {safeUrl}");
                    }
                });
            }
            catch (Exception ex)
            {
                LogToConsole($"[Local AI Error] Workflow failed: {ex.Message}");
            }
        }
        
        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            // ---- Load Web Plugins and start the server ----
            var pluginTypes = Assembly.GetExecutingAssembly().GetTypes()
                .Where(t => typeof(Plugins.IWebActionPlugin).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract);

            foreach (var type in pluginTypes)
            {
                var plugin = (Plugins.IWebActionPlugin)Activator.CreateInstance(type);
                if (plugin != null)
                {
                    _webPlugins.Add(plugin);
                    LogToConsole($"[System] Loaded plugin for browser integration: {plugin.Name}");
                }
            }

            _browserBridge = new Plugins.BrowserBridge();
            _browserBridge.OnLogRequested = (message) =>
            {
                // Bezpečné přesměrování do UI vlákna
                Application.Current.Dispatcher.Invoke(() =>
                {
                    // Zavoláš svou existující metodu, která zapisuje do konzole/TextBoxu v UI
                    LogToConsole(message);
                });
            };
            // 1. LOKÁLNÍ AI (LM STUDIO)
            _browserBridge.OnLocalEvaluationRequested = (url, text) =>
            {
                string safeUrl = CleanJobUrl(url);

                var existingJob = Application.Current.Dispatcher.Invoke(() => FindJobByUrl(safeUrl));

                if (existingJob == null)
                {
                    Application.Current.Dispatcher.Invoke(() => LogToConsole($"errorno 1"));
                    Application.Current.Dispatcher.Invoke(() => LogToConsole($"[Local AI Rejected] Job offer not found in DB. Please set its 'Pairing URL' to: {safeUrl}"));
                    return new { success = false, notFound = true, suggestedPairingUrl = safeUrl, message = "Inzerát nebyl v databázi nalezen! Zkontroluj 'Pairing URL'." };
                }
                _ = RunLocalAiWorkflowAsync(existingJob.Url, text);

                return new { success = true, status = "processing" };
            };

            // 2. HLAVNÍ WORKFLOW (LEAN SCHRÁNKA A VOLITELNÉ SLOŽKY)
            _privateAiWorkflow = _webPlugins.OfType<PrivateAiWorkflow>().FirstOrDefault() ?? new PrivateAiWorkflow();
            var privateAiWorkflow = _privateAiWorkflow;

            _browserBridge.OnDataReceivedAsync = (url, text, companyName, jobTitle) =>
            {
                if (string.IsNullOrWhiteSpace(url))
                {
                    LogToConsole("[Workflow Rejected] Received a request without a URL!");
                    return new { success = false, message = "No URL provided." };
                }

                companyName = companyName?.Trim();
                jobTitle = jobTitle?.Trim();
                string safeUrl = CleanJobUrl(url);

                var existingOffer = Application.Current.Dispatcher.Invoke(() => FindJobByUrl(safeUrl));

                Application.Current.Dispatcher.Invoke(() =>
                {
                    companyName = companyName?.Trim();
                    jobTitle = jobTitle?.Trim();

                    if (existingOffer != null)
                    {
                        if (string.IsNullOrWhiteSpace(companyName) ||
                            companyName.Equals("Neznámá firma", StringComparison.OrdinalIgnoreCase) ||
                            companyName.Equals("Neznama firma", StringComparison.OrdinalIgnoreCase))
                        {
                            companyName = existingOffer.Company;
                            LogToConsole("[System] Doplněn chybějící název firmy z lokální DB.");
                        }

                        if (string.IsNullOrWhiteSpace(jobTitle))
                            jobTitle = existingOffer.Title;

                        if (string.IsNullOrWhiteSpace(text))
                        {
                            var eval = _evaluationRepo?.GetEvaluation(existingOffer.JobId);
                            if (eval != null && !string.IsNullOrWhiteSpace(eval.EvaluatedJobDescription))
                            {
                                text = eval.EvaluatedJobDescription;
                                LogToConsole("[System] Doplněn chybějící text inzerátu z lokální zálohy hodnocení.");
                            }
                        }
                    }

                    companyName = string.IsNullOrWhiteSpace(companyName) ? "Neznámá firma" : companyName;
                    jobTitle = string.IsNullOrWhiteSpace(jobTitle) ? "Neznámá pozice" : jobTitle;
                    text = text ?? string.Empty;

                    // Sjednotíme název firmy s CRM (PrimaryName), aby "CV na míru" i "Export PDF" mířily do stejné složky
                    CompanyProfile? matchedCrm = null;
                    if (!string.IsNullOrWhiteSpace(existingOffer?.CrmCompanyId) && existingOffer.CrmCompanyId != "NONE")
                        matchedCrm = CrmProfiles.FirstOrDefault(p => p.CrmId == existingOffer.CrmCompanyId);
                    if (matchedCrm == null && !companyName.Equals("Neznámá firma", StringComparison.OrdinalIgnoreCase))
                        matchedCrm = CrmProfiles.FirstOrDefault(p => p.Aliases != null && p.Aliases.Any(a => IsCompanyMatch(a, companyName)));
                    if (matchedCrm != null && !string.IsNullOrWhiteSpace(matchedCrm.PrimaryName))
                        companyName = matchedCrm.PrimaryName;

                    string actionFragment = url.Contains('#') ? url.Substring(url.IndexOf('#')) : "";
                    string cleanActionUrl = safeUrl + actionFragment;

                    LogToConsole($"[Browser] Akce pro pozici: {jobTitle} ({companyName})");

                    foreach (var plugin in _webPlugins)
                    {
                        plugin.Execute(cleanActionUrl, text, companyName, jobTitle);
                    }
                });

                string profilePath = privateAiWorkflow.ResolveMasterProfilePath();
                return new
                {
                    success = true,
                    profileSource = Path.GetFileName(profilePath)
                };
            };

            // 3. KONTROLA URL + CRM RADAR + DOSTUPNÁ CV (V2)
            _browserBridge.OnCheckUrlV2 = (url, browserCompany, browserTitle) =>
            {
                string safeUrl = CleanJobUrl(url);
                int phase = string.IsNullOrWhiteSpace(safeUrl) ? 0 : privateAiWorkflow.GetWorkflowState(safeUrl);
                var availableCvs = privateAiWorkflow.GetAvailableCvs();
                string activeCvDir = privateAiWorkflow.ResolveActiveCvDir();
                bool activeCvDirExists = !string.IsNullOrWhiteSpace(activeCvDir) && Directory.Exists(activeCvDir);
                string defaultQuickReply = privateAiWorkflow.GetDefaultQuickReply();
                string cvCatalogPath = privateAiWorkflow.ResolveCvCatalogPath();

                return Application.Current.Dispatcher.Invoke<object>(() =>
                {
                    JobOffer? existingJob = FindJobByUrl(safeUrl);

                    bool hasText = false;
                    string evalText = "";

                    if (existingJob != null && _evaluationRepo != null)
                    {
                        var eval = _evaluationRepo.GetEvaluation(existingJob.JobId);
                        hasText = !string.IsNullOrWhiteSpace(eval?.FullCoachText);
                        evalText = hasText ? eval!.FullCoachText : "";
                    }

                    string effectiveCompany = !string.IsNullOrWhiteSpace(existingJob?.Company)
                        ? existingJob.Company
                        : (browserCompany ?? "").Trim();

                    string effectiveTitle = !string.IsNullOrWhiteSpace(browserTitle)
                        ? browserTitle.Trim()
                        : (existingJob?.Title ?? "");

                    CompanyProfile? crmProfile = null;
                    if (!string.IsNullOrWhiteSpace(existingJob?.CrmCompanyId) && existingJob.CrmCompanyId != "NONE")
                    {
                        crmProfile = CrmProfiles.FirstOrDefault(p => p.CrmId == existingJob.CrmCompanyId);
                    }
                    if (crmProfile == null && !string.IsNullOrWhiteSpace(effectiveCompany) &&
                        !effectiveCompany.Equals("Neznámá firma", StringComparison.OrdinalIgnoreCase))
                    {
                        crmProfile = CrmProfiles.FirstOrDefault(p =>
                            p.Aliases != null && p.Aliases.Any(a => IsCompanyMatch(a, effectiveCompany)));
                    }

                    bool isBlacklisted = (!string.IsNullOrWhiteSpace(effectiveCompany) && IsCompanyBlacklisted(effectiveCompany)) ||
                                         (crmProfile?.Aliases?.Any(a => IsCompanyBlacklisted(a)) ?? false);

                    string crmHistory = crmProfile?.InteractionHistory ?? "";
                    bool alreadyApplied = false;
                    string appliedSummary = "";

                    if (!string.IsNullOrWhiteSpace(crmHistory))
                    {
                        string? jobsCzId = ExtractJobsCzAdId(safeUrl) ?? ExtractJobsCzAdId(existingJob?.Url);
                        string existingCleanUrl = CleanJobUrl(existingJob?.Url);
                        var lines = crmHistory.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                        string? matchLine = lines.FirstOrDefault(l =>
                            (!string.IsNullOrWhiteSpace(safeUrl) && l.Contains(safeUrl, StringComparison.OrdinalIgnoreCase)) ||
                            (!string.IsNullOrWhiteSpace(existingCleanUrl) && l.Contains(existingCleanUrl, StringComparison.OrdinalIgnoreCase)) ||
                            (!string.IsNullOrWhiteSpace(jobsCzId) && l.Contains(jobsCzId, StringComparison.OrdinalIgnoreCase)) ||
                            (!string.IsNullOrWhiteSpace(effectiveTitle) && l.Contains($"Odpovězeno na: {effectiveTitle}", StringComparison.OrdinalIgnoreCase)));

                        if (matchLine != null)
                        {
                            alreadyApplied = true;
                            appliedSummary = matchLine;
                        }
                    }

                    string? archiveDir = string.IsNullOrWhiteSpace(safeUrl)
                        ? null
                        : privateAiWorkflow.FindFolderForJob(safeUrl, crmProfile?.PrimaryName ?? effectiveCompany, effectiveTitle)
                          ?? privateAiWorkflow.FindFolderForJob(safeUrl, effectiveCompany, effectiveTitle)
                          ?? (!string.IsNullOrWhiteSpace(existingJob?.Url)
                              ? privateAiWorkflow.FindFolderForJob(CleanJobUrl(existingJob.Url), crmProfile?.PrimaryName ?? effectiveCompany, effectiveTitle)
                              : null);

                    string? customCvHtmlPath = privateAiWorkflow.FindCustomHtmlInFolder(archiveDir);
                    string? jobPdfPath = privateAiWorkflow.FindJobPdfInFolder(archiveDir);

                    return new
                    {
                        isMatch = existingJob != null,
                        cleanUrl = safeUrl,
                        hasEvaluation = hasText,
                        evaluationText = evalText,
                        currentPhase = phase,
                        crmFound = crmProfile != null,
                        crmCompanyName = crmProfile?.PrimaryName ?? effectiveCompany,
                        crmReputation = crmProfile?.Reputation ?? 0,
                        isBlacklisted = isBlacklisted,
                        crmHistory = crmHistory,
                        alreadyApplied = alreadyApplied,
                        appliedSummary = appliedSummary,
                        archiveDir = archiveDir ?? "",
                        hasArchive = !string.IsNullOrEmpty(archiveDir),
                        hasCustomCvHtml = !string.IsNullOrEmpty(customCvHtmlPath),
                        customCvHtmlName = !string.IsNullOrEmpty(customCvHtmlPath) ? Path.GetFileName(customCvHtmlPath) : "",
                        hasJobPdf = !string.IsNullOrEmpty(jobPdfPath),
                        jobPdfName = !string.IsNullOrEmpty(jobPdfPath) ? Path.GetFileName(jobPdfPath) : "",
                        jobPdfPath = jobPdfPath ?? "",
                        activeCvDir = activeCvDir,
                        activeCvDirExists = activeCvDirExists,
                        cvCatalogPath = cvCatalogPath,
                        defaultQuickReply = defaultQuickReply,
                        availableCvs = availableCvs
                    };
                });
            };

            // 4. 1-KLIK ZÁPIS ODESLANÉ PŘIHLÁŠKY DO CRM + ARCHIVACE DO 02_Odeslano_AI3
            _browserBridge.OnLogApplication = (req) =>
            {
                string safeUrl = CleanJobUrl(req.Url);

                return Application.Current.Dispatcher.Invoke<object>(() =>
                {
                    JobOffer? existingJob = FindJobByUrl(safeUrl);

                    string companyName = (req.Company ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(companyName) ||
                        companyName.Equals("Neznámá firma", StringComparison.OrdinalIgnoreCase))
                    {
                        companyName = existingJob?.Company ?? "Neznámá firma";
                    }

                    string jobTitle = (req.Title ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(jobTitle))
                    {
                        jobTitle = existingJob?.Title ?? "Neznámá pozice";
                    }

                    CompanyProfile? profile = null;
                    if (!string.IsNullOrWhiteSpace(existingJob?.CrmCompanyId) && existingJob.CrmCompanyId != "NONE")
                    {
                        profile = CrmProfiles.FirstOrDefault(p => p.CrmId == existingJob.CrmCompanyId);
                    }
                    if (profile == null)
                    {
                        profile = CrmProfiles.FirstOrDefault(p =>
                            p.Aliases != null && p.Aliases.Any(a => IsCompanyMatch(a, companyName)));
                    }

                    bool isNewProfile = false;
                    if (profile == null)
                    {
                        profile = new CompanyProfile
                        {
                            CrmId = Guid.NewGuid().ToString("N").Substring(0, 8),
                            Aliases = new List<string> { companyName },
                            Reputation = 1, // Modrá = u firmy existuje historie
                            Potential = 0,
                            InteractionHistory = ""
                        };
                        CrmProfiles.Add(profile);
                        isNewProfile = true;
                    }
                    else if (profile.Reputation == 0)
                    {
                        // Pokud byla firma bez barvy (neutrální), automaticky ji posuneme na modrou (má historii)
                        // Varování (2) nikdy nepřepisujeme!
                        profile.Reputation = 1;
                    }

                    string today = DateTime.Now.ToString("dd.MM.yyyy");
                    string cvText = !string.IsNullOrWhiteSpace(req.CvLabel)
                        ? req.CvLabel.Trim()
                        : privateAiWorkflow.GetCvLabel(req.CvId);
                    string noteTrimmed = (req.Note ?? "").Trim();
                    string notePart = !string.IsNullOrWhiteSpace(noteTrimmed) ? $" | Poznámka: {noteTrimmed}" : "";

                    string logLine = $"[{today}] Odpovězeno na: {jobTitle} | CV: {cvText}{notePart}";
                    if (!string.IsNullOrWhiteSpace(safeUrl))
                    {
                        logLine += $" | {safeUrl}";
                    }

                    string existingHistory = profile.InteractionHistory ?? "";
                    bool duplicateToday = existingHistory.Contains($"[{today}] Odpovězeno na: {jobTitle}", StringComparison.OrdinalIgnoreCase)
                                          && string.IsNullOrWhiteSpace(noteTrimmed);

                    if (!duplicateToday)
                    {
                        profile.InteractionHistory = string.IsNullOrWhiteSpace(existingHistory)
                            ? logLine
                            : $"{logLine}{Environment.NewLine}{existingHistory}";
                    }

                    profile.LastInteraction = DateTime.Now;

                    // Propojit nebo založit inzerát v databázi a přesunout ho do ⭐ Opportunities (Status = 1)
                    if (existingJob != null)
                    {
                        existingJob.CrmCompanyId = profile.CrmId;
                        existingJob.CrmReputation = profile.Reputation;
                        if (string.IsNullOrWhiteSpace(existingJob.PairingUrl) &&
                            !string.IsNullOrWhiteSpace(safeUrl) &&
                            NormalizeUrlForComparison(existingJob.Url) != NormalizeUrlForComparison(safeUrl))
                        {
                            existingJob.PairingUrl = safeUrl;
                        }
                        if (existingJob.Status == 0 || existingJob.Status == 4)
                        {
                            existingJob.Status = 1;
                        }
                    }
                    else if (!string.IsNullOrWhiteSpace(safeUrl))
                    {
                        string portal = "Web";
                        if (Uri.TryCreate(safeUrl, UriKind.Absolute, out var parsedUri) && !string.IsNullOrWhiteSpace(parsedUri.Host))
                        {
                            portal = parsedUri.Host.Replace("www.", "", StringComparison.OrdinalIgnoreCase);
                        }

                        existingJob = new JobOffer
                        {
                            Id = DatabaseOfJobs.Count > 0 ? DatabaseOfJobs.Max(j => j.Id) + 1 : 1,
                            Title = jobTitle,
                            Company = companyName,
                            Url = safeUrl,
                            PairingUrl = safeUrl,
                            PortalName = portal,
                            Status = 1,
                            CrmCompanyId = profile.CrmId,
                            CrmReputation = profile.Reputation,
                            DateScraped = DateTime.Now,
                            LastSeen = DateTime.Now
                        };
                        DatabaseOfJobs.Insert(0, existingJob);
                    }

                    // Vždy propíšeme aktuální CRM reputaci (např. nově Modrá = 1) na všechny inzeráty téhle firmy
                    foreach (var j in DatabaseOfJobs)
                    {
                        if (j.CrmCompanyId == profile.CrmId ||
                            (profile.Aliases != null && profile.Aliases.Any(a => IsCompanyMatch(a, j.Company))) ||
                            IsCompanyMatch(companyName, j.Company))
                        {
                            j.CrmCompanyId = profile.CrmId;
                            j.CrmReputation = profile.Reputation;
                        }
                    }

                    // Auto-archive job description, sent CV copy, and AI evaluation into the per-company archive folder
                    string evalTextForArchive = "";
                    if (existingJob != null && _evaluationRepo != null)
                    {
                        var savedEval = _evaluationRepo.GetEvaluation(existingJob.JobId);
                        if (!string.IsNullOrWhiteSpace(savedEval?.FullCoachText))
                            evalTextForArchive = savedEval.FullCoachText;
                    }

                    string archiveDir = "";
                    string copiedCvName = "";
                    bool copiedPdf = false;
                    try
                    {
                        var archived = privateAiWorkflow.ArchiveApplication(
                            safeUrl,
                            profile.PrimaryName,
                            jobTitle,
                            req.CvId,
                            cvText,
                            noteTrimmed,
                            req.JobText ?? "",
                            evalTextForArchive);
                        archiveDir = archived.FolderPath;
                        copiedCvName = archived.CopiedCvName;
                        copiedPdf = archived.CopiedPdf;
                    }
                    catch (Exception ex)
                    {
                        LogToConsole($"[Archive Warning] Could not save application archive folder: {ex.Message}");
                    }

                    SaveCrm();
                    RefreshCrmCache();
                    SaveJobs();
                    CollectionViewSource.GetDefaultView(DatabaseOfJobs)?.Refresh();
                    CollectionViewSource.GetDefaultView(CrmProfiles)?.Refresh();
                    UpdateDashboardCounters();

                    LogToConsole($"[CRM 1-Klik] {(duplicateToday ? "Již zapsáno dnes" : "Zapsána odpověď")}: {companyName} — {jobTitle} ({cvText}) | Archiv: {archiveDir}");
                    System.Media.SystemSounds.Asterisk.Play();

                    return new
                    {
                        success = true,
                        alreadyLogged = duplicateToday,
                        isNewCompany = isNewProfile,
                        companyName = profile.PrimaryName,
                        crmReputation = profile.Reputation,
                        logEntry = logLine,
                        crmHistory = profile.InteractionHistory,
                        archiveDir = archiveDir,
                        copiedCvName = copiedCvName,
                        copiedPdf = copiedPdf
                    };
                });
            };

            // 5. OTEVŘENÍ SLOŽKY / OZNAČENÍ PDF NEBO ZKOPÍROVÁNÍ CESTY K CV (prioritně ze složky firmy/pozice)
            _browserBridge.OnOpenCv = (req) =>
            {
                string safeUrl = CleanJobUrl(req.Url);
                var resolved = Application.Current.Dispatcher.Invoke(() =>
                {
                    var existingJob = FindJobByUrl(safeUrl);
                    string company = (req.Company ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(company) || company.Equals("Neznámá firma", StringComparison.OrdinalIgnoreCase))
                        company = existingJob?.Company ?? "Neznámá firma";
                    string title = string.IsNullOrWhiteSpace(req.Title) ? (existingJob?.Title ?? "") : req.Title.Trim();

                    CompanyProfile? crmProfile = null;
                    if (!string.IsNullOrWhiteSpace(existingJob?.CrmCompanyId) && existingJob.CrmCompanyId != "NONE")
                        crmProfile = CrmProfiles.FirstOrDefault(p => p.CrmId == existingJob.CrmCompanyId);
                    if (crmProfile == null && !string.IsNullOrWhiteSpace(company) && !company.Equals("Neznámá firma", StringComparison.OrdinalIgnoreCase))
                        crmProfile = CrmProfiles.FirstOrDefault(p => p.Aliases != null && p.Aliases.Any(a => IsCompanyMatch(a, company)));

                    return (
                        Company: crmProfile?.PrimaryName ?? company,
                        Title: title,
                        FallbackUrl: existingJob != null ? CleanJobUrl(existingJob.Url) : null
                    );
                });

                req.Url = safeUrl;
                req.Company = resolved.Company;
                req.Title = resolved.Title;
                return privateAiWorkflow.OpenOrCopyCvFile(req, resolved.FallbackUrl);
            };

            // 5b. EXPORT ZVOLENÉHO NEBO UPRAVENÉHO CV DO KLIKATELNÉHO PDF PŘÍMO DO SLOŽKY FIRMY/POZICE
            _browserBridge.OnExportCvPdf = (req) =>
            {
                string safeUrl = CleanJobUrl(req.Url);
                var resolved = Application.Current.Dispatcher.Invoke(() =>
                {
                    var existingJob = FindJobByUrl(safeUrl);
                    string company = (req.Company ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(company) || company.Equals("Neznámá firma", StringComparison.OrdinalIgnoreCase))
                        company = existingJob?.Company ?? "Neznámá firma";
                    string title = string.IsNullOrWhiteSpace(req.Title) ? (existingJob?.Title ?? "Neznámá pozice") : req.Title.Trim();

                    CompanyProfile? crmProfile = null;
                    if (!string.IsNullOrWhiteSpace(existingJob?.CrmCompanyId) && existingJob.CrmCompanyId != "NONE")
                        crmProfile = CrmProfiles.FirstOrDefault(p => p.CrmId == existingJob.CrmCompanyId);
                    if (crmProfile == null && !string.IsNullOrWhiteSpace(company) && !company.Equals("Neznámá firma", StringComparison.OrdinalIgnoreCase))
                        crmProfile = CrmProfiles.FirstOrDefault(p => p.Aliases != null && p.Aliases.Any(a => IsCompanyMatch(a, company)));

                    return (
                        Company: crmProfile?.PrimaryName ?? company,
                        Title: title,
                        FallbackUrl: existingJob != null ? CleanJobUrl(existingJob.Url) : null
                    );
                });

                req.Url = safeUrl;
                req.Company = resolved.Company;
                req.Title = resolved.Title;

                object result = privateAiWorkflow.ExportJobCvToPdf(req, resolved.FallbackUrl);
                Application.Current.Dispatcher.Invoke(() => LogToConsole($"[PDF Export] {req.Company} — {req.Title} ({req.CvId})"));
                return result;
            };

            // 6. OTEVŘENÍ ARCHIVNÍ SLOŽKY INZERÁTU
            _browserBridge.OnOpenArchive = (url, company, title) =>
            {
                string safeUrl = CleanJobUrl(url);
                return privateAiWorkflow.OpenArchiveFolder(safeUrl, company, title);
            };

            _browserBridge.OnDeleteEvaluation = (url) =>
            {
                string safeUrl = CleanJobUrl(url);
                if (string.IsNullOrWhiteSpace(safeUrl))
                {
                    return new { success = false, message = "Nebyla předána URL inzerátu." };
                }

                return Application.Current.Dispatcher.Invoke<object>(() =>
                {
                    var existingJob = FindJobByUrl(safeUrl);

                    if (existingJob != null)
                    {
                        _evaluationRepo?.DeleteEvaluation(existingJob.JobId);
                        existingJob.Evaluation = null;

                        LogToConsole($"[AI Agent] Evaluation deleted for job: {existingJob.Title}");
                        CollectionViewSource.GetDefaultView(DatabaseOfJobs)?.Refresh();
                        return new { success = true, status = "success", jobTitle = existingJob.Title };
                    }
                    else
                    {
                        LogToConsole($"[Delete Rejected] URL not found: {safeUrl}. Cannot delete evaluation.");
                        return new
                        {
                            success = false,
                            notFound = true,
                            suggestedPairingUrl = safeUrl,
                            message = "Inzerát nebyl v databázi nalezen! Zkontroluj 'Pairing URL' v JobSniperu."
                        };
                    }
                });
            };

            _browserBridge.OnSaveEvaluation = (url, evalText) =>
            {
                string safeUrl = CleanJobUrl(url);
                if (string.IsNullOrWhiteSpace(safeUrl))
                {
                    return new { success = false, message = "Nebyla předána URL inzerátu." };
                }

                if (string.IsNullOrWhiteSpace(evalText))
                {
                    return new { success = false, message = "Text posudku je prázdný." };
                }

                return Application.Current.Dispatcher.Invoke<object>(() =>
                {
                    var existingJob = FindJobByUrl(safeUrl);

                    if (existingJob != null)
                    {
                        _evaluationRepo?.AddOrUpdateEvaluation(existingJob.JobId, evalText);
                        existingJob.Evaluation = _evaluationRepo?.GetEvaluation(existingJob.JobId);
                        privateAiWorkflow.SaveEvaluationToArchiveIfExists(safeUrl, existingJob.Company, existingJob.Title, evalText);
                        if (!string.IsNullOrWhiteSpace(existingJob.Url))
                        {
                            privateAiWorkflow.SaveEvaluationToArchiveIfExists(CleanJobUrl(existingJob.Url), existingJob.Company, existingJob.Title, evalText);
                        }

                        LogToConsole($"[AI Agent] Evaluation successfully saved for job: {existingJob.Title}");
                        CollectionViewSource.GetDefaultView(DatabaseOfJobs)?.Refresh();
                        return new
                        {
                            success = true,
                            status = "success",
                            jobTitle = existingJob.Title,
                            company = existingJob.Company
                        };
                    }
                    else
                    {
                        LogToConsole($"[Save Rejected] Cannot save AI evaluation. URL not found. If this is a redirect, please set the 'Pairing URL' in CRM to: {safeUrl}");
                        return new
                        {
                            success = false,
                            notFound = true,
                            suggestedPairingUrl = safeUrl,
                            message = "Inzerát nebyl v databázi nalezen! Zkontroluj nebo nastav 'Pairing URL' v JobSniperu."
                        };
                    }
                });
            };
            try
            {
                _browserBridge.Start();
                LogToConsole($"[System] Communication bridge for web extension is listening on port {_browserBridge._port}...");
            }
            catch (Exception ex)
            {
                LogToConsole($"[SERVER ERROR] Cannot start listening! Reason: {ex.Message}");
            }
            // ------------------------------------------------
            GridDashboard.IsEnabled = false; // Zakážeme na vteřinu klikání
            LogToConsole("Začínám načítat databázi na pozadí...");

            var progress = new Progress<string>(status =>
            {
                Title = $"JobSniper - {status}";
            });

            var tempUrls = new List<ScrapeUrl>();
            var tempBlacklist = new List<string>();
            var tempCrm = new List<CompanyProfile>();
            var tempJobs = new List<JobOffer>();

            // VLAJKY PRO ULOŽENÍ
            bool needsCrmSave = false;
            bool needsJobsSave = false;
            _evaluationRepo = new EvaluationRepository(evaluationsFilePath);
            _evaluationRepo.Load();
            LogToConsole("[System] Loaded AI evaluations repository.");
            await Task.Run(() =>
            {
                var p = (IProgress<string>)progress;

                p.Report("Načítám nastavení a blacklist...");
                if (File.Exists(urlsFilePath)) tempUrls = JsonSerializer.Deserialize<List<ScrapeUrl>>(File.ReadAllText(urlsFilePath)) ?? new List<ScrapeUrl>();
                if (File.Exists(blacklistFilePath)) tempBlacklist = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(blacklistFilePath)) ?? new List<string>();

                p.Report("Načítám CRM databázi...");
                if (File.Exists(crmFilePath)) tempCrm = JsonSerializer.Deserialize<List<CompanyProfile>>(File.ReadAllText(crmFilePath)) ?? new List<CompanyProfile>();

                p.Report("Optimalizuji paměť...");
                _companyReputationCache.Clear();
                _companyIdCache.Clear(); // Přidáno čištění ID cache

                foreach (var profile in tempCrm)
                {
                    if (profile == null) continue; // Ochrana proti null profilu

                    if (string.IsNullOrEmpty(profile.CrmId))
                    {
                        profile.CrmId = Guid.NewGuid().ToString("N").Substring(0, 8);
                        needsCrmSave = true; // Znamenáme si, že jsme upravili CRM
                    }

                    if (profile.Aliases == null) continue; // Ochrana proti null aliasům z JSONu

                    foreach (var alias in profile.Aliases)
                    {
                        if (string.IsNullOrWhiteSpace(alias)) continue;

                        string normAlias = NormalizeCompanyName(alias);
                        if (!string.IsNullOrEmpty(normAlias))
                        {
                            if (!_companyReputationCache.ContainsKey(normAlias))
                                _companyReputationCache[normAlias] = profile.Reputation;

                            // ZDE PLNÍME NOVOU CACHE PRO BLESKOVÉ HLEDÁNÍ ID
                            if (!_companyIdCache.ContainsKey(normAlias))
                                _companyIdCache[normAlias] = profile.CrmId;
                        }
                    }
                }

                var profilesById = tempCrm.ToDictionary(p => p.CrmId, p => p);

                if (File.Exists(jobsFilePath))
                {
                    p.Report("Čtu inzeráty z disku...");
                    tempJobs = JsonSerializer.Deserialize<List<JobOffer>>(File.ReadAllText(jobsFilePath)) ?? new List<JobOffer>();

                    int total = tempJobs.Count;
                    int current = 0;

                    foreach (var j in tempJobs)
                    {
                        if (j == null) continue; // Ochrana proti poškozenému JSONu inzerátu

                        current++;
                        j.Evaluation = _evaluationRepo.GetEvaluation(j.JobId);

                        // 1. Blesková cesta (včetně zachycení "NONE")
                        if (j.CrmCompanyId != null)
                        {
                            if (j.CrmCompanyId == "NONE")
                            {
                                j.CrmReputation = 0; // Již jsme v minulosti zjistili, že profil nemá
                            }
                            else if (profilesById.TryGetValue(j.CrmCompanyId, out var linkedProfile))
                            {
                                j.CrmReputation = linkedProfile.Reputation;
                            }
                            else
                            {
                                // Pokud má ID, ale profil v CRM už není (např. byl smazán ručně v JSONu)
                                j.CrmCompanyId = "NONE";
                                j.CrmReputation = 0;
                                needsJobsSave = true;
                            }

                            if (current % 50 == 0 || current == total)
                                p.Report($"Zpracovávám inzeráty (rychle): {current} z {total}");

                            continue;
                        }

                        // Kód dojde sem pouze pokud je CrmCompanyId null (neanalyzováno)
                        if (current % 50 == 0 || current == total)
                            p.Report($"Zpracovávám inzeráty (analyzuji): {current} z {total}");

                        needsJobsSave = true;

                        string normCompany = NormalizeCompanyName(j.Company);

                        if (!string.IsNullOrEmpty(normCompany) && _companyIdCache.TryGetValue(normCompany, out string cachedCrmId) && profilesById.TryGetValue(cachedCrmId, out var profileFromCache))
                        {
                            j.CrmCompanyId = profileFromCache.CrmId;
                            j.CrmReputation = profileFromCache.Reputation;
                        }
                        else
                        {
                            // Plné skenování s kontrolou null hodnot
                            var matchedProfile = tempCrm.FirstOrDefault(pr => pr?.Aliases != null && pr.Aliases.Any(a => IsCompanyMatch(a, j.Company)));
                            if (matchedProfile != null)
                            {
                                j.CrmCompanyId = matchedProfile.CrmId;
                                j.CrmReputation = matchedProfile.Reputation;
                            }
                            else
                            {
                                // >>> OPRAVA: ZDE JE ZÁSAH - označní inzerátu, že nemá CRM profil
                                j.CrmCompanyId = "NONE";
                                j.CrmReputation = 0;
                            }
                        }
                    }
                }
            });

            savedUrls = tempUrls;
            blacklistedCompanies = tempBlacklist;

            CrmProfiles = new ObservableCollection<CompanyProfile>(tempCrm);
            DatabaseOfJobs = new ObservableCollection<JobOffer>(tempJobs);

            // KONEČNĚ UKLÁDÁME ZMĚNY NA DISK
            if (needsCrmSave) SaveCrm();
            if (needsJobsSave) SaveJobs();

            RefreshUrlList();
            LoadKeywords();
            LoadAiConfig();
            LoadWorkflowConfig();
            DataGridJobs.ItemsSource = DatabaseOfJobs;

            UpdateDashboardCounters();

            GridDashboard.IsEnabled = true;
            Title = Properties.Resources.WindowTitle;
            LogToConsole("Systém připraven a data načtena...");

            //_ = StartScrapingEngineAsync();
            ChkAutoStart.IsChecked = File.Exists(autoStartFilePath);
            UpdateDashboardUI();

            if (ChkAutoStart.IsChecked == true)
            {
                LogToConsole("[System] Auto-start aktivní, zapínám scrapování...");
                _ = ToggleScrapingEngineAsync();
            }
            else
            {
                LogToConsole("[System] Aplikace je připravena v režimu pauzy. Stiskněte 'Spustit Scraping'.");
            }
            
            UpdateKeywordChips();
        }
        private void ChkAutoStart_Click(object sender, RoutedEventArgs e)
        {
            if (ChkAutoStart.IsChecked == true)
                File.WriteAllText(autoStartFilePath, "1");
            else if (File.Exists(autoStartFilePath))
                File.Delete(autoStartFilePath);
        }

        private async void BtnToggleScraping_Click(object sender, RoutedEventArgs e)
        {
            await ToggleScrapingEngineAsync();
        }

        private async Task ToggleScrapingEngineAsync()
        {
            if (_engineState == EngineState.Idle)
            {
                _engineState = EngineState.Running;
                UpdateDashboardUI();
                await StartScrapingEngineAsync();
            }
            else if (_engineState == EngineState.Running)
            {
                _engineState = EngineState.Cancelling;
                UpdateDashboardUI();
                _scraperCts?.Cancel(); // Odeslání signálu všem scraperům k bezpečnému ukončení
            }
        }

        private void UpdateDashboardUI()
        {
            int activeCount = savedUrls?.Count(u => u.IsActive) ?? 0;
            int totalCount = savedUrls?.Count ?? 0;

            // Formátovaný string z Resources nahrazuje hardcoded text
            TxtActiveScrapersInfo.Text = string.Format(Properties.Resources.Dashboard_ActiveTargetsFormat, activeCount, totalCount);

            switch (_engineState)
            {
                case EngineState.Idle:
                    BtnToggleScraping.Content = Properties.Resources.Dashboard_BtnStartScraping;
                    BtnToggleScraping.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#27AE60")); // Zelená
                    BtnToggleScraping.IsEnabled = true;
                    break;
                case EngineState.Running:
                    BtnToggleScraping.Content = Properties.Resources.Dashboard_BtnStopScraping; ; ;
                    BtnToggleScraping.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E74C3C")); // Červená
                    BtnToggleScraping.IsEnabled = true;
                    break;
                case EngineState.Cancelling:
                    BtnToggleScraping.Content = Properties.Resources.Dashboard_BtnCancelling;
                    BtnToggleScraping.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#95A5A6")); // Šedá
                    BtnToggleScraping.IsEnabled = false;
                    break;
            }
        }
        private string RemoveDiacritics(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return text;

            var normalizedString = text.Normalize(NormalizationForm.FormD);
            var stringBuilder = new StringBuilder(capacity: normalizedString.Length);

            foreach (var c in normalizedString)
            {
                var unicodeCategory = CharUnicodeInfo.GetUnicodeCategory(c);
                if (unicodeCategory != UnicodeCategory.NonSpacingMark)
                {
                    stringBuilder.Append(c);
                }
            }

            return stringBuilder.ToString().Normalize(NormalizationForm.FormC);
        }
        // 1. Normalizační metoda - Očistí název firmy od balastu
        private string NormalizeCompanyName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";

            // Převod na malá písmena
            string normalized = name.ToLowerInvariant();
            normalized = RemoveDiacritics(normalized);
            normalized = normalized.Replace(".", "");
            // Nahrazení interpunkce (tečky, čárky, pomlčky, svislítka) za mezeru
            normalized = Regex.Replace(normalized, @"[.,\-\|]", " ");

            // Odstranění běžných právních forem (hledáme pouze celá slova, viz \b)
            string[] formsToRemove = { "s r o", "sro", "spol s r o", "spol", "a s", "as", "z s", "o p s", "z u", "inc", "llc", "corp", "corporation", "ltd", "limited", "gmbh", "sp z o o" };
            foreach (var form in formsToRemove)
            {
                normalized = Regex.Replace(normalized, $@"\b{form}\b", " ");
            }

            // Odstranění vícenásobných mezer a oříznutí krajů
            normalized = Regex.Replace(normalized, @"\s+", " ").Trim();

            return normalized;
        }

        // 2. Chytré porovnávání s využitím normalizace
        private bool IsCompanyMatch(string alias, string jobCompany)
        {
            if (string.IsNullOrWhiteSpace(alias) || string.IsNullOrWhiteSpace(jobCompany)) return false;

            string normAlias = NormalizeCompanyName(alias);
            string normJobCompany = NormalizeCompanyName(jobCompany);

            if (string.IsNullOrEmpty(normAlias) || string.IsNullOrEmpty(normJobCompany)) return false;

            // A) Přesná shoda po očištění (např. "rockwell automation" == "rockwell automation")
            if (normAlias == normJobCompany) return true;

            // B) Částečná shoda - obalíme mezerami, aby např. "auto" nesouhlasilo s "automotive"
            if ($" {normJobCompany} ".Contains($" {normAlias} ")) return true;

            return false;
        }
        private void UpdateDashboardCounters()
        {
            int inbox = DatabaseOfJobs.Count(j => j.Status == 0);
            int opportunities = DatabaseOfJobs.Count(j => j.Status == 1);
            int trashedManual = DatabaseOfJobs.Count(j => j.Status == 2);
            int trashedAuto = DatabaseOfJobs.Count(j => j.Status == 3);
            int archive = DatabaseOfJobs.Count(j => j.Status == 4);

            TxtCekaVTridicce.Text = inbox.ToString();
            TxtMojePrilezitosti.Text = opportunities.ToString();
            TxtZahozeno.Text = $"{trashedAuto} / {trashedManual}";

            // Zde používáme C# zdroje s funkcí string.Format pro doplnění čísel do závorek
            BtnTridicka.Content = string.Format(Properties.Resources.Menu_Inbox_Format, inbox);
            BtnPrilezitosti.Content = string.Format(Properties.Resources.Menu_Opportunities_Format, opportunities);
            BtnKos.Content = string.Format(Properties.Resources.Menu_Trash_Format, trashedManual + trashedAuto);
            BtnDuplicity.Content = string.Format(Properties.Resources.Menu_Duplicates_Format, SessionDuplicates.Count);

            if (BtnArchiv != null)
                BtnArchiv.Content = string.Format(Properties.Resources.Menu_Archive_Format, archive);
        }


        private void SetView(Grid visibleGrid, Button activeButton, string title = "", int? filterStatus = null, bool showDuplicates = false)
        {
            GridDashboard.Visibility = Visibility.Collapsed;
            GridTridicka.Visibility = Visibility.Collapsed;
            GridSettings.Visibility = Visibility.Collapsed;
            GridCrm.Visibility = Visibility.Collapsed;

            visibleGrid.Visibility = Visibility.Visible;

            if (!string.IsNullOrEmpty(title)) TxtTridickaTitle.Text = title;

            BtnDashboard.Background = Brushes.Transparent;
            BtnTridicka.Background = Brushes.Transparent;
            BtnPrilezitosti.Background = Brushes.Transparent;
            BtnKos.Background = Brushes.Transparent;
            BtnDuplicity.Background = Brushes.Transparent;
            BtnSettings.Background = Brushes.Transparent;
            BtnCrmTab.Background = Brushes.Transparent;

            activeButton.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#34495E"));


            _currentFilterStatus = filterStatus;
            _isShowingDuplicates = showDuplicates;

            if (TxtSearch != null) TxtSearch.Text = "";
            if (TxtCrmSearch != null) TxtCrmSearch.Text = "";
            if (PanelKeywords != null)
            {
                PanelKeywords.Visibility = ((_currentFilterStatus == 0 || _currentFilterStatus == 2 || _currentFilterStatus == 4) && !_isShowingDuplicates) ? Visibility.Visible : Visibility.Collapsed;
            }
            ApplyFilters();
        }


        private void ApplyFilters()
        {
            var targetCollection = _isShowingDuplicates ? SessionDuplicates : DatabaseOfJobs;
            DataGridJobs.ItemsSource = targetCollection;

            ICollectionView view = CollectionViewSource.GetDefaultView(targetCollection);

            view.Filter = (item) => {
                var job = item as JobOffer;
                if (job == null) return false;


                bool statusMatch = true;
                if (!_isShowingDuplicates && _currentFilterStatus.HasValue)
                {
                    if (_currentFilterStatus == 2) statusMatch = (job.Status == 2 || job.Status == 3);
                    else statusMatch = (job.Status == _currentFilterStatus);
                }
                if (!statusMatch) return false;


                string query = TxtSearch.Text?.ToLower().Trim();
                if (!string.IsNullOrEmpty(query))
                {
                    bool matchTitle = job.Title != null && job.Title.ToLower().Contains(query);
                    bool matchCompany = job.Company != null && job.Company.ToLower().Contains(query);
                    return matchTitle || matchCompany;
                }

                return true;
            };

            view.Refresh();
        }


        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            _searchTimer?.Stop();
            _searchTimer?.Start();
        }

        private void BtnDashboard_Click(object sender, RoutedEventArgs e) => ShowDashboard();
        private void ShowDashboard() => SetView(GridDashboard, BtnDashboard);

        private void BtnTridicka_Click(object sender, RoutedEventArgs e)
        {
            SetView(GridTridicka, BtnTridicka, "📥 Inbox", 0);
            UpdateKeywordChips();
        }
        private void BtnPrilezitosti_Click(object sender, RoutedEventArgs e) => SetView(GridTridicka, BtnPrilezitosti, "⭐ Opportunities", 1);
        private void BtnKos_Click(object sender, RoutedEventArgs e)
        {
            SetView(GridTridicka, BtnKos, "🗑️ Filtered to Trash", 2);
            UpdateKeywordChips(); // TOTO JSME PŘIDALI
        }
        private void BtnDuplicity_Click(object sender, RoutedEventArgs e) => SetView(GridTridicka, BtnDuplicity, "🔁 Session Duplicates", null, true);
        private void BtnSettings_Click(object sender, RoutedEventArgs e)
        {
            SetView(GridSettings, BtnSettings);
            RefreshWorkflowStatusPreview();
        }

        // >>> OPRAVA: Metoda pro přiřazení ID k úplně novým inzerátům ze scraperu
        private void AssignCrmData(JobOffer job)
        {
            if (string.IsNullOrWhiteSpace(job.Company))
            {
                job.CrmCompanyId = "NONE";
                job.CrmReputation = 0;
                return;
            }

            string normCompany = NormalizeCompanyName(job.Company);

            if (_companyIdCache.TryGetValue(normCompany, out string cachedCrmId))
            {
                job.CrmCompanyId = cachedCrmId;
                job.CrmReputation = _companyReputationCache.TryGetValue(normCompany, out int rep) ? rep : 0;
                return;
            }

            var profile = CrmProfiles.FirstOrDefault(p => p.Aliases.Any(a => IsCompanyMatch(a, job.Company)));
            if (profile != null)
            {
                job.CrmCompanyId = profile.CrmId;
                job.CrmReputation = profile.Reputation;
            }
            else
            {
                job.CrmCompanyId = "NONE";
                job.CrmReputation = 0;
            }
        }

        private async Task StartScrapingEngineAsync()
        {
            _scraperCts = new CancellationTokenSource();
            var token = _scraperCts.Token;
            LogToConsole("Starting scraper engine...");
            try
            {
                foreach (var url in savedUrls)
            {
                if (!url.IsActive) continue;

                IScraper scraper;
                if (_availableScrapers.ContainsKey(url.PortalName))
                {

                    scraper = (IScraper)Activator.CreateInstance(_availableScrapers[url.PortalName]);
                }
                else
                {
                    scraper = (IScraper)Activator.CreateInstance(_availableScrapers.Values.First());
                    LogToConsole($"[Varování] Scraper '{url.PortalName}' nebyl nalezen. Používám záložní {scraper.Name}.");
                }

                LogToConsole($"[Engine] Using {scraper.Name} for {url.Url}");
                //List<JobOffer> newJobs = await scraper.ScrapeUrlAsync(url.Url, LogToConsole);
                List<JobOffer> newJobs = new List<JobOffer>();
                try
                {
                    // Předáváme CancellationToken dál!
                    newJobs = await scraper.ScrapeUrlAsync(url.Url, LogToConsole, token);
                }
                catch (OperationCanceledException)
                {
                    LogToConsole($"[Engine] Scraping bezpečně přerušen na žádost uživatele.");
                    break; // Bezpečně vyskočíme ze smyčky scraperů
                }
                catch (Exception ex)
                {
                    LogToConsole($"[Chyba] Během scrapování došlo k chybě: {ex.Message}");
                    continue;
                }
                    /*Application.Current.Dispatcher.Invoke(() =>
                    {
                        int addedCount = 0;
                        int dupCount = 0;

                        foreach (var job in newJobs)
                        {

                            job.PortalName = scraper.Name;
                            string safeUrl = job.Url.Split('#')[0];

                            var existingJob = DatabaseOfJobs.FirstOrDefault(j =>
                                (j.Url != null && j.Url.StartsWith(safeUrl)) ||
                                (j.Title == job.Title && j.Company == job.Company)
                            );

                            if (existingJob != null)
                            {
                                existingJob.LastSeen = DateTime.Now;
                                if (existingJob.Status == 4)
                                {
                                    existingJob.Status = 0;
                                }
                                job.Url = safeUrl;
                                AssignCrmData(job);

                                SessionDuplicates.Add(job);
                                dupCount++;
                            }
                            else
                            {
                                job.Url = safeUrl;
                                if (IsCompanyBlacklisted(job.Company))
                                    job.Status = 3;
                                AssignCrmData(job);

                                DatabaseOfJobs.Add(job);
                                addedCount++;
                            }
                        }
                        UpdateDashboardCounters();
                        SaveJobs();
                        UpdateKeywordChips();

                        if (addedCount > 0 || dupCount > 0)
                            LogToConsole($"[System] Saved {addedCount} new offers. Ignored {dupCount} duplicates.");
                    });


                    try { await Task.Delay(3000, token); } catch (TaskCanceledException) { break; }*/
                    // -------------------------------------------------------------
                    // OPRAVA: Těžká normalizace a AI evaluace se přesouvá na pozadí
                    // -------------------------------------------------------------

                    // 1. Zkopírujeme si existující kolekci, abychom v ní mohli bezpečně hledat 
                    // na pozadí bez zamknutí UI vlákna.
                    var dbJobsSnapshot = DatabaseOfJobs.ToList();

                    await Task.Run(() =>
                    {
                        int total = newJobs.Count;
                        if (total == 0) return;

                        int nextThreshold = 10;
                        int addedCount = 0;
                        int dupCount = 0;

                        // Kolekce pro hromadné odeslání do UI vlákna
                        var newlyAddedJobs = new List<JobOffer>();
                        var newlyAddedDuplicates = new List<JobOffer>();
                        var jobsToUpdate = new List<Action>(); // Změny existujících položek (už bindovaných do UI)

                        for (int i = 0; i < total; i++)
                        {
                            // Ochrana před případným přerušením i během zpracování (Cancel)
                            if (token.IsCancellationRequested) break;

                            var job = newJobs[i];
                            job.PortalName = scraper.Name;
                            string safeUrl = job.Url.Split('#')[0];

                            var existingJob = dbJobsSnapshot.FirstOrDefault(j =>
                                (j.Url != null && j.Url.StartsWith(safeUrl)) ||
                                (j.Title == job.Title && j.Company == job.Company));

                            if (existingJob == null)
                            {
                                existingJob = newlyAddedJobs.FirstOrDefault(j =>
                                    (j.Url != null && j.Url.StartsWith(safeUrl)) ||
                                    (j.Title == job.Title && j.Company == job.Company));
                            }

                            if (existingJob != null)
                            {
                                bool isUrlChanged = string.IsNullOrEmpty(existingJob.Url) || !existingJob.Url.Equals(safeUrl, StringComparison.OrdinalIgnoreCase);
                                jobsToUpdate.Add(() =>
                                {
                                    existingJob.LastSeen = DateTime.Now;
                                    if (existingJob.Status == 4) existingJob.Status = 0;
                                    if (isUrlChanged)
                                    {
                                        existingJob.Url = safeUrl;
                                        LogToConsole($"[Scraper Engine] INFO: Updated URL for existing job offer '{existingJob.Title}' at '{existingJob.Company}'. Old URL was dead/redirected.");
                                    }
                                });

                                job.Url = safeUrl;

                                AssignCrmData(job);

                                newlyAddedDuplicates.Add(job);
                                dupCount++;
                            }
                            else
                            {
                                job.Url = safeUrl;

                                // --- NOVÁ AUTO-BAN LOGIKA ---
                                bool isAutoBanned = false;
                                string triggerWord = "";

                                foreach (var kw in _myKeywords.Where(k => k.IsBanned))
                                {
                                    if ((job.Title != null && job.Title.Contains(kw.Word, StringComparison.OrdinalIgnoreCase)) ||
                                        (job.Company != null && job.Company.Contains(kw.Word, StringComparison.OrdinalIgnoreCase)))
                                    {
                                        isAutoBanned = true;
                                        triggerWord = kw.Word;
                                        break;
                                    }
                                }

                                if (isAutoBanned)
                                {
                                    job.Status = 2; // 3 = Autoban koš
                                    LogToConsole($"[Auto-Ban] Job offer '{job.Title}' at '{job.Company}' rejected due to keyword: '{triggerWord}'");
                                }
                                else if (IsCompanyBlacklisted(job.Company))
                                {
                                    job.Status = 3; // Zapadne do stávající logiky blacklistu firem
                                    LogToConsole($"[Blacklist] Job offer '{job.Title}' rejected. Company '{job.Company}' is strictly blacklisted.");
                                }
                                AssignCrmData(job);

                                newlyAddedJobs.Add(job);
                                addedCount++;
                            }

                            // --- PROGRESS REPORTING ---
                            int currentPercent = (i + 1) * 100 / total;
                            if (currentPercent >= nextThreshold)
                            {
                                LogToConsole($"[System] Normalizace dat a napojování CRM: {nextThreshold}% ({i + 1}/{total})");
                                nextThreshold += 10;
                            }
                        }

                        // 2. Teprve nyní (a pouze jednou) se vrátíme na UI vlákno a provedeme čisté vložení
                        Application.Current.Dispatcher.Invoke(() =>
                        {
                            // Změny už bindovaných objektů
                            foreach (var action in jobsToUpdate) action.Invoke();

                            // Hromadné vložení
                            foreach (var duplicate in newlyAddedDuplicates) SessionDuplicates.Add(duplicate);
                            foreach (var newJob in newlyAddedJobs) DatabaseOfJobs.Add(newJob);

                            UpdateDashboardCounters();
                            SaveJobs();
                            UpdateKeywordChips();

                            if (addedCount > 0 || dupCount > 0)
                                LogToConsole($"[System] Saved {addedCount} new offers. Ignored {dupCount} duplicates.");
                        });
                    });
                }

            Application.Current.Dispatcher.Invoke(() =>
            {
                ArchiveExpiredJobs();
            });

                LogToConsole(_engineState == EngineState.Cancelling
                                ? "Scraping cycle byl zastaven."
                                : "All URLs processed. Cycle finished.");
            }
            finally
            {
                // Jakmile vše skončí (i když dojde k chybě), resetujeme UI do připraveného stavu
                _engineState = EngineState.Idle;
                _scraperCts?.Dispose();
                _scraperCts = null;
                Application.Current.Dispatcher.Invoke(UpdateDashboardUI);
            }
        }

        private void ArchiveExpiredJobs()
        {
            int archivedCount = 0;

            foreach (var job in DatabaseOfJobs.Where(j => j.Status == 0))
            {
                if ((DateTime.Now - job.LastSeen).TotalDays > 2)
                {
                    job.Status = 4;
                    archivedCount++;
                }
            }

            if (archivedCount > 0)
            {
                SaveJobs();
                UpdateDashboardCounters();
                LogToConsole($"[Maintenance] {archivedCount} old offers expired from Inbox and were moved to Archive.");
            }
        }
        private void BtnCrm_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is JobOffer job)
            {
                if (SessionDuplicates.Contains(job))
                {
                    MessageBox.Show("Toto je pouze dočasný záznam relace. Otevřete CRM z Třídičky nebo Příležitostí.", "Informace", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                var profile = CrmProfiles.FirstOrDefault(p =>
                    p.Aliases.Any(a => IsCompanyMatch(a, job.Company))
                );

                bool isNewProfile = false;

                if (profile == null)
                {
                    profile = new CompanyProfile();
                    profile.Aliases.Add(job.Company);
                    // >>> OPRAVA: Nová firma musí dostat ID hned při založení
                    profile.CrmId = Guid.NewGuid().ToString("N").Substring(0, 8);
                    isNewProfile = true;
                }

                bool isBlacklisted = profile.Aliases.Any(a => blacklistedCompanies.Any(b => IsCompanyMatch(b, a))) ||
                                     blacklistedCompanies.Any(b => IsCompanyMatch(b, job.Company));

                //var crmWindow = new CrmWindow(profile, job.Company, isBlacklisted) { Owner = this };
                //var companyJobs = DatabaseOfJobs.Where(j => j.CrmCompanyId == profile.CrmId).ToList();
                /*var companyJobs = DatabaseOfJobs.Where(j =>
    j.CrmCompanyId == profile.CrmId ||
    profile.Aliases.Any(a => IsCompanyMatch(a, j.Company)) ||
    IsCompanyMatch(j.Company, job.Company)
).Distinct().ToList();*/
                /* System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                 var companyJobs = DatabaseOfJobs.Where(j =>
                 {
                     // 1. Nejrychlejší cesta (O(1)): Inzerát už má reálné CRM ID
                     bool hasValidId = !string.IsNullOrEmpty(j.CrmCompanyId) && j.CrmCompanyId != "NONE";

                     if (hasValidId)
                     {
                         // Pokud má ID, prostě zkontrolujeme, zda patří hledané firmě. 
                         // Pokud patří jiné firmě (false), rovnou končíme a ušetříme cykly CPU.
                         return j.CrmCompanyId == profile.CrmId;

                     }

                     // 2. Pomalá cesta (Regex a normalizace):
                     // Sem se program dostane POUZE v případě, že inzerát je "sirotek"
                     // (nemá ID nebo má ID "NONE") a zkusíme ho s firmou spárovat textově.
                     return profile.Aliases.Any(a => IsCompanyMatch(a, j.Company)) ||
                            IsCompanyMatch(j.Company, job.Company);

                 }).Distinct().ToList();
                 sw.Stop();

                 // 3. Výpočet statistik pro log
                 int countWithId = companyJobs.Count(j => !string.IsNullOrEmpty(j.CrmCompanyId) && j.CrmCompanyId != "NONE");
                 int countWithoutId = companyJobs.Count - countWithId;

                 // 4. Výpis včetně přesného času
                 LogToConsole($"[CRM Debug] Hledání trvalo: {sw.ElapsedMilliseconds} ms ({sw.ElapsedTicks} ticků CPU). Nalezeno: {companyJobs.Count} inzerátů. Přes ID: {countWithId}, Pomalou (Regex): {countWithoutId}.");
                 */
                //System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();

                // 🚀 EXTRÉMNÍ OPTIMALIZACE 2.0: Předpočítání konstant (provede se jen JEDNOU)
                string normClickedCompany = NormalizeCompanyName(job.Company);
                var normAliases = profile.Aliases
                                         .Select(a => NormalizeCompanyName(a))
                                         .Where(a => !string.IsNullOrEmpty(a))
                                         .ToList();

                var companyJobs = DatabaseOfJobs.Where(j =>
                {
                    // 1. Rychlá cesta (O(1)): Inzerát má ID
                    bool hasValidId = !string.IsNullOrEmpty(j.CrmCompanyId) && j.CrmCompanyId != "NONE";

                    if (hasValidId)
                    {
                        return j.CrmCompanyId == profile.CrmId;
                    }

                    // 2. Pomalá cesta (Ale nyní optimalizovaná)
                    if (string.IsNullOrWhiteSpace(j.Company)) return false;

                    // Znormalizujeme firmu z iterace (to bohužel udělat musíme)
                    string normJCompany = NormalizeCompanyName(j.Company);
                    if (string.IsNullOrEmpty(normJCompany)) return false;

                    // Rychlé porovnání s předpočítanými stringy (žádné další volání IsCompanyMatch a Regexů)
                    // A) Shoda s firmou u zakliknutého inzerátu
                    if (normJCompany == normClickedCompany || $" {normJCompany} ".Contains($" {normClickedCompany} "))
                        return true;

                    // B) Shoda s aliasy v CRM
                    foreach (var nAlias in normAliases)
                    {
                        if (normJCompany == nAlias || $" {normJCompany} ".Contains($" {nAlias} "))
                            return true;
                    }

                    return false;

                }).Distinct().ToList();

                //sw.Stop();

                // int countWithId = companyJobs.Count(j => !string.IsNullOrEmpty(j.CrmCompanyId) && j.CrmCompanyId != "NONE");
                // int countWithoutId = companyJobs.Count - countWithId;
                // LogToConsole($"[CRM Debug] Hledání trvalo: {sw.ElapsedMilliseconds} ms ({sw.ElapsedTicks} ticků CPU). Nalezeno: {companyJobs.Count} inzerátů. Přes ID: {countWithId}, Pomalou (Regex): {countWithoutId}.");

               // var crmWindow = new CrmWindow(profile, profile.PrimaryName, isBlacklisted, companyJobs, _evaluationRepo) { Owner = this };
                var crmWindow = new CrmWindow(profile, profile.PrimaryName, isBlacklisted, companyJobs, _evaluationRepo!) { Owner = this };
                crmWindow.OnJobUpdated += () =>
                {
                    SaveJobs();                };
                if (crmWindow.ShowDialog() == true)
                {
                    if (isNewProfile)
                    {
                        CrmProfiles.Add(profile);
                    }

                    SaveCrm();
                    RefreshCrmCache();

                    int affectedCount = 0;
                    foreach (var j in DatabaseOfJobs)
                    {
                        if (profile.Aliases.Any(a => IsCompanyMatch(a, j.Company)) || IsCompanyMatch(j.Company, job.Company))
                        {
                            j.CrmCompanyId = profile.CrmId; // >>> OPRAVA: Zajištění správného propojení
                            j.CrmReputation = profile.Reputation;
                            affectedCount++;
                        }
                    }

                    CollectionViewSource.GetDefaultView(DatabaseOfJobs).Refresh();
                    SaveJobs();
                    HandleBlacklistChangeFromCrm(profile, crmWindow.IsBlacklisted);
                    LogToConsole($"[CRM] Profil firmy '{job.Company}' byl aktualizován. Změna se projevila u {affectedCount} inzerátů.");
                }
            }
        }
        private void BtnOpenWeb_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string url)
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(url))
                    {
                        MessageBox.Show("Tento inzerát neobsahuje žádný odkaz.", "Chybějící odkaz", MessageBoxButton.OK, MessageBoxImage.Information);
                        return;
                    }

                    if (!url.StartsWith("http://") && !url.StartsWith("https://"))
                    {
                        if (url.StartsWith("/"))
                        {
                            url = "https://example.com" + url;
                        }
                        else
                        {
                            url = "https://" + url;
                        }
                    }

                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = url,
                        UseShellExecute = true
                    });
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Odkaz se nepodařilo otevřít.\nURL: {url}\n\nChyba: {ex.Message}", "Chyba", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        }
        private void BtnZajimave_Click(object sender, RoutedEventArgs e) => UpdateStatus(sender, 1);
        private void BtnSkryt_Click(object sender, RoutedEventArgs e) => UpdateStatus(sender, 2);

        private void UpdateStatus(object sender, int newStatus)
        {
            if (sender is Button btn && btn.Tag is JobOffer job)
            {
                if (SessionDuplicates.Contains(job))
                {
                    MessageBox.Show("This offer is a temporary session duplicate; state change is not allowed.", "Information", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                job.Status = newStatus;
                SaveJobs();
                CollectionViewSource.GetDefaultView(DatabaseOfJobs).Refresh();
                UpdateDashboardCounters();
                UpdateKeywordChips();
            }
        }
        private void BtnBlokovatFirmu_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is JobOffer clickedJob)
            {
                if (SessionDuplicates.Contains(clickedJob)) return;

                string company = clickedJob.Company;

                var profile = CrmProfiles.FirstOrDefault(p => p.Aliases.Any(a => IsCompanyMatch(a, company)));

                List<string> namesToBlock = profile != null ? profile.Aliases.ToList() : new List<string> { company };
                string targetCrmId = profile?.CrmId;
                bool blacklistChanged = false;
                foreach (var name in namesToBlock)
                {
                    if (!IsCompanyBlacklisted(name))
                    {
                        blacklistedCompanies.Add(name);
                        blacklistChanged = true;
                    }
                }

                if (blacklistChanged) SaveBlacklist();

                int affected = 0;
                foreach (var job in DatabaseOfJobs)
                {
                    /*if (namesToBlock.Any(name => IsCompanyMatch(job.Company, name)) && (job.Status == 0 || job.Status == 1 || job.Status == 2))
                    {
                        job.Status = 3;
                        affected++;
                    }*/
                    bool isMatch = (targetCrmId != null && job.CrmCompanyId == targetCrmId) ||
                               namesToBlock.Any(name => IsCompanyMatch(name, job.Company));

                    if (isMatch)
                    {
                        job.Status = 3;
                        affected++;
                    }
                }

                SaveJobs();
                CollectionViewSource.GetDefaultView(DatabaseOfJobs).Refresh();
                UpdateDashboardCounters();
                LogToConsole($"[Blacklist] Firma '{company}' (včetně CRM aliasů) zablokována. Skryto {affected} inzerátů.");
                DataGridJobs.Items.Refresh();
            }
        }

        private void BtnOdblokovatFirmu_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is JobOffer selectedJob)
            {
                string company = selectedJob.Company;

                var profile = CrmProfiles.FirstOrDefault(p => p.Aliases.Any(a => IsCompanyMatch(a, company)));
                List<string> namesToUnblock = profile != null ? profile.Aliases.ToList() : new List<string> { company };
                string targetCrmId = profile?.CrmId;

                bool blacklistChanged = false;
                foreach (var name in namesToUnblock)
                {
                    int removedCount = blacklistedCompanies.RemoveAll(b => IsCompanyMatch(b, name));
                    if (removedCount > 0) blacklistChanged = true;
                }

                if (blacklistChanged) SaveBlacklist();

                int restored = 0;
                foreach (var job in DatabaseOfJobs.Where(j => j.Status == 3))
                {
                    /*if (namesToUnblock.Any(name => IsCompanyMatch(name, job.Company)))
                    {
                        restored++;
                        job.Status = 0;
                    }*/
                    bool isMatch = (targetCrmId != null && job.CrmCompanyId == targetCrmId) ||
                           namesToUnblock.Any(name => IsCompanyMatch(name, job.Company));

                    if (isMatch)
                    {
                        restored++;
                        job.Status = 0;
                    }
                }

                LogToConsole($"[Blacklist] Firma '{company}' (včetně CRM aliasů) odblokována. Vráceno {restored} inzerátů.");
                SaveJobs();
                UpdateDashboardCounters();
                CollectionViewSource.GetDefaultView(DatabaseOfJobs).Refresh();

                DataGridJobs.Items.Refresh();
            }
        }
        private void LoadCrm()
        {
            if (File.Exists(crmFilePath))
            {
                var loaded = JsonSerializer.Deserialize<List<CompanyProfile>>(File.ReadAllText(crmFilePath)) ?? new List<CompanyProfile>();
                CrmProfiles = new ObservableCollection<CompanyProfile>(loaded);
                _companyReputationCache.Clear();
                foreach (var profile in CrmProfiles)
                {
                    foreach (var alias in profile.Aliases)
                    {
                        string normAlias = NormalizeCompanyName(alias);
                        if (!string.IsNullOrEmpty(normAlias) && !_companyReputationCache.ContainsKey(normAlias))
                        {
                            _companyReputationCache[normAlias] = profile.Reputation;
                        }
                    }
                }
            }
        }
        private void SaveCrm() => File.WriteAllText(crmFilePath, JsonSerializer.Serialize(CrmProfiles, new JsonSerializerOptions { WriteIndented = true }));

        // Tato funkce už je sice nahrazena AssignCrmData, ale nechávám ji pro případ zpětné kompatibility
        private int GetCompanyReputation(string companyName)
        {
            if (string.IsNullOrWhiteSpace(companyName)) return 0;

            string normCompany = NormalizeCompanyName(companyName);

            if (_companyReputationCache.TryGetValue(normCompany, out int rep))
            {
                return rep;
            }
            var profile = CrmProfiles.FirstOrDefault(p =>
                p.Aliases.Any(a => IsCompanyMatch(a, companyName))

            );
            return profile != null ? profile.Reputation : 0;
        }
        private void LoadJobs()
        {
            if (File.Exists(jobsFilePath))
            {
                var loaded = JsonSerializer.Deserialize<List<JobOffer>>(File.ReadAllText(jobsFilePath)) ?? new List<JobOffer>();

                var tempJobs = new List<JobOffer>();
                foreach (var j in loaded)
                {
                    AssignCrmData(j); // Nahrazeno staré volání GetCompanyReputation
                    tempJobs.Add(j);
                }
                DatabaseOfJobs = new ObservableCollection<JobOffer>(tempJobs);
            }
            else
            {
                DatabaseOfJobs = new ObservableCollection<JobOffer>();
            }
            DataGridJobs.ItemsSource = DatabaseOfJobs;
        }
        private void SaveJobs() => File.WriteAllText(jobsFilePath, JsonSerializer.Serialize(DatabaseOfJobs, new JsonSerializerOptions { WriteIndented = true }));

        private void LoadBlacklist()
        {
            if (File.Exists(blacklistFilePath)) blacklistedCompanies = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(blacklistFilePath)) ?? new List<string>();
        }
        private void SaveBlacklist() => File.WriteAllText(blacklistFilePath, JsonSerializer.Serialize(blacklistedCompanies, new JsonSerializerOptions { WriteIndented = true }));

        private void LoadUrls()
        {
            if (File.Exists(urlsFilePath)) savedUrls = JsonSerializer.Deserialize<List<ScrapeUrl>>(File.ReadAllText(urlsFilePath)) ?? new List<ScrapeUrl>();
            RefreshUrlList();
        }
        private void SaveUrls() => File.WriteAllText(urlsFilePath, JsonSerializer.Serialize(savedUrls, new JsonSerializerOptions { WriteIndented = true }));
        private void RefreshUrlList() { lstUrls.ItemsSource = null; lstUrls.ItemsSource = savedUrls; }

        private void BtnAddUrl_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(txtNewUrl.Text)) return;

            string selectedScraper = CmbScrapers.SelectedItem as string ?? "ExampleScraper (Demo)";

            savedUrls.Add(new ScrapeUrl
            {
                Url = txtNewUrl.Text,
                PortalName = selectedScraper, // Zde ukládáme zvolený scraper!
                IsActive = true
            });

            SaveUrls();
            RefreshUrlList();
            txtNewUrl.Text = "";
        }
        private void BtnArchiv_Click(object sender, RoutedEventArgs e)
        {
            SetView(GridTridicka, BtnArchiv, "🗄️ Archive (Inactive offers)", 4);
            UpdateKeywordChips(); // TOTO JSME PŘIDALI
        }
        private void LogToConsole(string message)
        {
            Application.Current.Dispatcher.Invoke(() =>
            {
                TxtConsoleLog.AppendText($"\n[{DateTime.Now:HH:mm:ss}] {message}");
                TxtConsoleLog.ScrollToEnd();
            });
        }
        // Otevření záložky CRM
        private void BtnCrmTab_Click(object sender, RoutedEventArgs e)
        {
            SetView(GridCrm, BtnCrmTab, "🏢 CRM - Databáze firem", null, false);
            DataGridCrm.ItemsSource = CrmProfiles; // Připojí data do tabulky
        }

        // Tlačítko: Přidat novou firmu (Ručně)
        private void BtnAddNewCompany_Click(object sender, RoutedEventArgs e)
        {
            var newProfile = new CompanyProfile();
            //var crmWindow = new CrmWindow(newProfile, Properties.Resources.Crm_NewCompany, false) { Owner = this };
            //var crmWindow = new CrmWindow(newProfile, Properties.Resources.Crm_NewCompany, false, new List<JobOffer>(), _evaluationRepo) { Owner = this };
            var crmWindow = new CrmWindow(newProfile, Properties.Resources.Crm_NewCompany, false, new List<JobOffer>(), _evaluationRepo!) { Owner = this };

            if (crmWindow.ShowDialog() == true && newProfile.Aliases.Count > 0)
            {
                foreach (var newAlias in newProfile.Aliases)
                {
                    string normNewAlias = NormalizeCompanyName(newAlias);

                    var existingProfile = CrmProfiles.FirstOrDefault(p => p.Aliases.Any(a => NormalizeCompanyName(a) == normNewAlias));

                    if (existingProfile != null)
                    {
                        MessageBox.Show(
                                string.Format(Properties.Resources.Msg_CompanyExistsText, newAlias, existingProfile.PrimaryName),
                                Properties.Resources.Msg_CompanyExistsTitle,
                                MessageBoxButton.OK,
                                MessageBoxImage.Warning);

                        return; // Okamžitě ukončíme metodu, firma se NEpřidá
                    }
                }

                // >>> OPRAVA: Vygeneruje ID pro nově přidávanou firmu ručně z UI
                newProfile.CrmId = Guid.NewGuid().ToString("N").Substring(0, 8);
                CrmProfiles.Add(newProfile);
                SaveCrm();
                RefreshCrmCache();

                foreach (var job in DatabaseOfJobs.Where(j => newProfile.Aliases.Any(a => IsCompanyMatch(a, j.Company))))
                {
                    job.CrmCompanyId = newProfile.CrmId; // >>> OPRAVA: Propojí existující inzeráty na nové ID
                    job.CrmReputation = newProfile.Reputation;
                }

                CollectionViewSource.GetDefaultView(DatabaseOfJobs).Refresh();
                SaveJobs();
                HandleBlacklistChangeFromCrm(newProfile, crmWindow.IsBlacklisted);
            }
        }

        // Tlačítko: Upravit firmu (V tabulce CRM)
        private void BtnEditCrm_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is CompanyProfile profile)
            {
                bool isBlacklisted = profile.Aliases.Any(a => IsCompanyBlacklisted(a));
                //var crmWindow = new CrmWindow(profile, profile.PrimaryName, isBlacklisted) { Owner = this };
                var companyJobs = DatabaseOfJobs.Where(j => j.CrmCompanyId == profile.CrmId).ToList();
                var crmWindow = new CrmWindow(profile, profile.PrimaryName, isBlacklisted, companyJobs, _evaluationRepo) { Owner = this };
                if (crmWindow.ShowDialog() == true)
                {
                    SaveCrm();
                    RefreshCrmCache();
                    CollectionViewSource.GetDefaultView(CrmProfiles).Refresh(); // Aktualizuje tabulku CRM


                    foreach (var job in DatabaseOfJobs.Where(j => profile.Aliases.Any(a => IsCompanyMatch(a, j.Company))))
                    {
                        job.CrmCompanyId = profile.CrmId; // >>> OPRAVA: Fixne chybějící vazbu při editaci
                        job.CrmReputation = profile.Reputation;
                    }

                    CollectionViewSource.GetDefaultView(DatabaseOfJobs).Refresh();
                    SaveJobs();
                    HandleBlacklistChangeFromCrm(profile, crmWindow.IsBlacklisted);
                }
            }
        }
        public void HandleBlacklistChangeFromCrm(CompanyProfile profile, bool isBlacklisted)
        {
            if (isBlacklisted)
            {
                if (!profile.Aliases.Any(a => IsCompanyBlacklisted(a)))
                {
                    blacklistedCompanies.Add(profile.PrimaryName);
                    SaveBlacklist();

                    foreach (var job in DatabaseOfJobs.Where(j => profile.Aliases.Any(a => IsCompanyMatch(a, j.Company))))
                    {
                        job.Status = 3;
                    }
                    SaveJobs();
                    UpdateDashboardCounters();
                    CollectionViewSource.GetDefaultView(DatabaseOfJobs).Refresh();
                }
            }
            else
            {
                int removedCount = blacklistedCompanies.RemoveAll(b => profile.Aliases.Any(a => IsCompanyMatch(b, a)));

                if (removedCount > 0)
                {
                    SaveBlacklist();

                    foreach (var job in DatabaseOfJobs.Where(j => j.Status == 3 && profile.Aliases.Any(a => IsCompanyMatch(a, j.Company))))
                    {
                        job.Status = 0;
                    }
                    SaveJobs();
                    UpdateDashboardCounters();
                    CollectionViewSource.GetDefaultView(DatabaseOfJobs).Refresh();
                }
            }
        }

        private bool IsCompanyBlacklisted(string? companyName)
        {
            if (string.IsNullOrWhiteSpace(companyName)) return false;

            if (blacklistedCompanies.Any(b => IsCompanyMatch(b, companyName) || IsCompanyMatch(companyName, b)))
                return true;

            var profile = CrmProfiles.FirstOrDefault(p => p.Aliases.Any(a => IsCompanyMatch(a, companyName)));
            if (profile != null)
            {
                return profile.Aliases.Any(a => blacklistedCompanies.Any(b => IsCompanyMatch(b, a) || IsCompanyMatch(a, b)));
            }

            return false;
        }
        // Tlačítko: Smazat URL z Nastavení
        private void BtnDeleteUrl_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is ScrapeUrl urlItem)
            {
                var result = MessageBox.Show($"Opravdu chcete odebrat sledování této URL?\n{urlItem.Url}", "Odebrat URL", MessageBoxButton.YesNo, MessageBoxImage.Question);

                if (result == MessageBoxResult.Yes)
                {
                    savedUrls.Remove(urlItem);
                    SaveUrls();
                    RefreshUrlList();
                }
            }
        }
        // Tlačítko: Smazat firmu (V tabulce CRM)
        private void BtnDeleteCrm_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is CompanyProfile profile)
            {
                var result = MessageBox.Show($"Opravdu chcete z CRM trvale smazat záznam firmy '{profile.PrimaryName}'?", "Potvrdit smazání", MessageBoxButton.YesNo, MessageBoxImage.Warning);

                if (result == MessageBoxResult.Yes)
                {
                    CrmProfiles.Remove(profile);
                    SaveCrm();
                    RefreshCrmCache();

                    // >>> OPRAVA: Inzerátům smazané firmy resetujeme CrmCompanyId na NONE
                    foreach (var job in DatabaseOfJobs.Where(j => j.CrmCompanyId == profile.CrmId))
                    {
                        job.CrmCompanyId = "NONE";
                        job.CrmReputation = 0;
                    }

                    CollectionViewSource.GetDefaultView(DatabaseOfJobs).Refresh();
                    SaveJobs();
                }
            }
        }
        private void TxtCrmSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (DataGridCrm?.ItemsSource != null)
            {
                ICollectionView view = CollectionViewSource.GetDefaultView(DataGridCrm.ItemsSource);
                string query = TxtCrmSearch.Text?.ToLower().Trim();

                if (string.IsNullOrEmpty(query))
                {
                    view.Filter = null; // Pokud je pole prázdné, zrušíme filtr
                }
                else
                {
                    view.Filter = (item) =>
                    {
                        var profile = item as CompanyProfile;
                        if (profile == null) return false;

                        bool matchName = profile.PrimaryName != null && profile.PrimaryName.ToLower().Contains(query);
                        bool matchAliases = profile.Aliases != null && profile.Aliases.Any(a => a.ToLower().Contains(query));
                        bool matchHistory = profile.InteractionHistory != null && profile.InteractionHistory.ToLower().Contains(query);

                        return matchName || matchAliases || matchHistory;
                    };
                }
                view.Refresh();
            }
        }
        private void BtnKeywordChip_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string keyword)
            {
                TxtSearch.Text = keyword;
            }
        }

        private async void BtnRequestAiEvaluation_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is JobOffer job)
            {
                if (job.IsAiEvaluating) return;

                job.AiEvaluationError = null;
                job.IsAiEvaluating = true;

                LogToConsole($"[Local AI] Manual evaluation requested for: {job.Title}");

                try
                {
                    string jobText = string.Empty;
                    IScraper scraper = null;

                    // 1. Zkusíme najít scraper, který je u inzerátu uložen (např. Jobs.cz (Ostrý))
                    if (!string.IsNullOrEmpty(job.PortalName) && _availableScrapers.ContainsKey(job.PortalName))
                    {
                        scraper = (IScraper)Activator.CreateInstance(_availableScrapers[job.PortalName]);
                    }
                    // 2. Fallback: Pokud původní scraper chybí, vezmeme první dostupný, protože GetJobDescriptionAsync už umí všechny
                    else if (_availableScrapers.Count > 0)
                    {
                        scraper = (IScraper)Activator.CreateInstance(_availableScrapers.Values.First());
                    }

                    if (scraper != null)
                    {
                        // ZDE SE DĚJE TA MAGIE - Skutečné stažení a očištění textu z URL
                        jobText = await scraper.GetJobDescriptionAsync(job.Url, LogToConsole);
                    }

                    if (string.IsNullOrWhiteSpace(jobText))
                    {
                        throw new Exception("Failed to download job description text. The page might be protected, unavailable, or the scraper logic failed.");
                    }

                    // Odeslání skutečného staženého textu do LLM
                    await RunLocalAiWorkflowAsync(job.Url, jobText);
                }
                catch (Exception ex)
                {
                    job.AiEvaluationError = $"Error: {ex.Message}";
                    LogToConsole($"[Local AI Error] Manual evaluation failed: {ex.Message}");
                }
                finally
                {
                    job.IsAiEvaluating = false;
                }
            }
        }
        private void UpdateKeywordChips()
        {
            TrackedKeywords.Clear();

            // Pokud nejsme v Inboxu (0), Koši (2) ani v Archivu (4), panel schováme
            if (_currentFilterStatus != 0 && _currentFilterStatus != 2 && _currentFilterStatus != 4)
            {
                ItemsTrackedKeywords.ItemsSource = null;
                return;
            }

            // 1. Získáme inzeráty podle toho, kde zrovna jsme (přidán Archiv se statusem 4)
            List<JobOffer> targetJobs;
            if (_currentFilterStatus == 0)
            {
                targetJobs = DatabaseOfJobs.Where(j => j.Status == 0).ToList();
            }
            else if (_currentFilterStatus == 4)
            {
                targetJobs = DatabaseOfJobs.Where(j => j.Status == 4).ToList();
            }
            else
            {
                targetJobs = DatabaseOfJobs.Where(j => j.Status == 2 || j.Status == 3).ToList();
            }

            // 2. V Inboxu (0) a Archivu (4) chceme jen normální slova, v Koši (2) chceme VŠE
            var keywordsToProcess = (_currentFilterStatus == 0 || _currentFilterStatus == 4)
                ? _myKeywords.Where(k => !k.IsBanned).ToList()
                : _myKeywords;

            // ... (zbytek metody s foreach cyklem a ItemsSource zůstává úplně beze změny) ...
            foreach (var kwItem in keywordsToProcess)
            {
                string kw = kwItem.Word;
                int count = targetJobs.Count(j =>
                    (j.Title != null && j.Title.Contains(kw, StringComparison.OrdinalIgnoreCase)) ||
                    (j.Company != null && j.Company.Contains(kw, StringComparison.OrdinalIgnoreCase))
                );

                if (count > 0)
                {
                    TrackedKeywords.Add(new TrackedWord
                    {
                        Keyword = kw,
                        Count = count,
                        IsBanned = kwItem.IsBanned
                    });
                }
            }

            ItemsTrackedKeywords.ItemsSource = null;
            ItemsTrackedKeywords.ItemsSource = TrackedKeywords;
        }
    }


public class KeywordItem : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        private string _word;
        public string Word
        {
            get => _word;
            set { _word = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplayText)); }
        }

        private bool _isBanned;
        public bool IsBanned
        {
            get => _isBanned;
            set { _isBanned = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplayText)); }
        }

        // Ikona se přidá/odebere automaticky podle stavu IsBanned
        public string DisplayText => IsBanned ? $"⛔ {Word}" : Word;
    }
    public class TrackedWord
    {
        public string Keyword { get; set; }
        public int Count { get; set; }
        public bool IsBanned { get; set; } // Přidáno

        // Pokud je slovo zabanované, přidáme ikonku
        public string DisplayText => IsBanned ? $"⛔ {Keyword} ({Count})" : $"{Keyword} ({Count})";

        // Vracíme rovnou štětec (Brush), aby to XAML jednoduše schroustal
        public SolidColorBrush ChipBackground => IsBanned
            ? new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E74C3C")) // Červená
            : new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E2E8F0")); // Původní šedá

        public SolidColorBrush ChipForeground => IsBanned
            ? Brushes.White
            : new SolidColorBrush((Color)ColorConverter.ConvertFromString("#2C3E50")); // Původní tmavá
    }
    public class AiConfig
    {
        public string MasterCvPath { get; set; } = "";
        public string LmStudioUrl { get; set; } = "http://127.0.0.1:1234/v1/chat/completions";
    }
}