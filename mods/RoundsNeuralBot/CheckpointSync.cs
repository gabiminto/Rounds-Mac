using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using BepInEx;

namespace RoundsNeuralBot
{
    /// <summary>
    /// Handles local caching and non-blocking background HTTP syncing of:
    /// - best.json (trained PPO v2 neural weights)
    /// - card-synergies.json (smart drafting synergy database)
    /// Supports atomic mid-session hot-reloading without restarting ROUNDS.
    /// </summary>
    internal sealed class CheckpointSync
    {
        private readonly object _swapLock = new object();
        private NeuralNet _activeNet;
        private CardSynergyDb _activeSynergies;

        private volatile bool _isSyncing;
        private volatile string _statusText = "Initializing...";

        public string CacheDir { get; }
        public string LocalCheckpointPath { get; }
        public string LocalSynergiesPath { get; }

        public bool IsSyncing => _isSyncing;
        public string StatusText => _statusText;

        public NeuralNet ActiveNet
        {
            get { lock (_swapLock) return _activeNet; }
        }

        public CardSynergyDb ActiveSynergies
        {
            get { lock (_swapLock) return _activeSynergies; }
        }

        public CheckpointSync()
        {
            CacheDir = Path.Combine(Paths.ConfigPath, "RoundsNeuralBot");
            LocalCheckpointPath = Path.Combine(CacheDir, "best.json");
            LocalSynergiesPath = Path.Combine(CacheDir, "card-synergies.json");
            _activeNet = NeuralNet.CreateFallback();
        }

        /// <summary>
        /// Loads cached local files synchronously on startup (fast, ~5ms) before kicking off background HTTP sync.
        /// </summary>
        public void LoadCachedLocal()
        {
            try
            {
                Directory.CreateDirectory(CacheDir);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[Sync] Could not create cache dir {CacheDir}: {ex.Message}");
            }

            bool loadedCkpt = false;
            if (File.Exists(LocalCheckpointPath))
            {
                try
                {
                    string json = File.ReadAllText(LocalCheckpointPath, Encoding.UTF8);
                    NeuralNet net = NeuralNet.LoadFromJson(json, out string err);
                    if (net != null)
                    {
                        lock (_swapLock) _activeNet = net;
                        loadedCkpt = true;
                        Plugin.Log?.LogInfo($"[Sync] Loaded cached checkpoint {net.Metadata.CheckpointId} (Gen {net.Metadata.Generation}, Elo {net.Metadata.Elo:0})");
                    }
                    else
                    {
                        Plugin.Log?.LogWarning($"[Sync] Cached best.json invalid: {err}");
                    }
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogWarning($"[Sync] Failed reading cached best.json: {ex.Message}");
                }
            }

            if (File.Exists(LocalSynergiesPath))
            {
                try
                {
                    string json = File.ReadAllText(LocalSynergiesPath, Encoding.UTF8);
                    CardSynergyDb db = CardSynergyDb.LoadFromJson(json, out string err);
                    if (db != null)
                    {
                        lock (_swapLock) _activeSynergies = db;
                        Plugin.Log?.LogInfo($"[Sync] Loaded cached synergies ({db.CardCount} cards, {db.RelationCount} pairs)");
                    }
                    else
                    {
                        Plugin.Log?.LogWarning($"[Sync] Cached card-synergies.json invalid: {err}");
                    }
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogWarning($"[Sync] Failed reading cached card-synergies.json: {ex.Message}");
                }
            }

            _statusText = loadedCkpt
                ? FormatLoadedBadge(ActiveNet)
                : "Fallback policy (click Update Bot Now)";
        }

        /// <summary>
        /// Starts a non-blocking background HTTP fetch for best.json and card-synergies.json.
        /// Hot-reloads weights atomically when complete.
        /// </summary>
        public void TriggerBackgroundUpdate(string baseUrl)
        {
            if (_isSyncing) return;
            if (string.IsNullOrWhiteSpace(baseUrl))
            {
                _statusText = "UpdateBaseUrl is empty";
                return;
            }

            string cleanBase = baseUrl.Trim().TrimEnd('/');
            _isSyncing = true;
            _statusText = "Syncing from server...";

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    bool updatedCkpt = false;
                    bool updatedSyn = false;
                    string lastErr = null;

                    // 1. Fetch best.json from /api/checkpoint/best, fallback /best.json
                    string ckptJson = TryFetchAny(new[]
                    {
                        cleanBase + "/api/checkpoint/best",
                        cleanBase + "/best.json"
                    }, out string ckptErr);

                    if (!string.IsNullOrEmpty(ckptJson))
                    {
                        NeuralNet net = NeuralNet.LoadFromJson(ckptJson, out string parseErr);
                        if (net != null)
                        {
                            SaveAtomic(LocalCheckpointPath, ckptJson);
                            lock (_swapLock) _activeNet = net;
                            updatedCkpt = true;
                            Plugin.Log?.LogInfo($"[Sync] Hot-reloaded {net.Metadata.CheckpointId} (Gen {net.Metadata.Generation}, Elo {net.Metadata.Elo:0})");
                        }
                        else
                        {
                            lastErr = parseErr;
                            Plugin.Log?.LogWarning($"[Sync] Remote best.json parse failed: {parseErr}");
                        }
                    }
                    else
                    {
                        lastErr = ckptErr;
                    }

                    // 2. Fetch card-synergies.json from /card-synergies.json, fallback /data/card-synergies.json
                    string synJson = TryFetchAny(new[]
                    {
                        cleanBase + "/card-synergies.json",
                        cleanBase + "/data/card-synergies.json"
                    }, out string _);

                    if (!string.IsNullOrEmpty(synJson))
                    {
                        CardSynergyDb db = CardSynergyDb.LoadFromJson(synJson, out string parseErr);
                        if (db != null)
                        {
                            SaveAtomic(LocalSynergiesPath, synJson);
                            lock (_swapLock) _activeSynergies = db;
                            updatedSyn = true;
                            Plugin.Log?.LogInfo($"[Sync] Hot-reloaded card-synergies.json ({db.CardCount} cards, {db.RelationCount} pairs)");
                        }
                        else
                        {
                            Plugin.Log?.LogWarning($"[Sync] Remote card-synergies.json parse failed: {parseErr}");
                        }
                    }

                    NeuralNet cur = ActiveNet;
                    if (updatedCkpt)
                    {
                        _statusText = "Updated: " + FormatLoadedBadge(cur);
                    }
                    else if (updatedSyn && !cur.IsFallback)
                    {
                        _statusText = "Synergies updated | " + FormatLoadedBadge(cur);
                    }
                    else if (!cur.IsFallback)
                    {
                        _statusText = "Cached: " + FormatLoadedBadge(cur) + " (server unreachable)";
                    }
                    else
                    {
                        _statusText = "Sync failed: " + (lastErr ?? "server unreachable");
                    }
                }
                catch (Exception ex)
                {
                    _statusText = "Sync error: " + ex.Message;
                    Plugin.Log?.LogWarning($"[Sync] Background sync exception: {ex.Message}");
                }
                finally
                {
                    _isSyncing = false;
                }
            });
        }

        private static string FormatLoadedBadge(NeuralNet net)
        {
            if (net == null || net.IsFallback) return "fallback-untrained";
            return $"{net.Metadata.CheckpointId} | Elo {net.Metadata.Elo:0}";
        }

        private static string TryFetchAny(string[] urls, out string lastError)
        {
            lastError = null;
            for (int i = 0; i < urls.Length; i++)
            {
                string res = HttpGetString(urls[i], 8000, out string err);
                if (!string.IsNullOrEmpty(res)) return res;
                lastError = err;
            }
            return null;
        }

        private static string HttpGetString(string url, int timeoutMs, out string error)
        {
            error = null;
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.UserAgent = "RoundsNeuralBot/1.0";

                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    if (resp.StatusCode != HttpStatusCode.OK)
                    {
                        error = $"HTTP {(int)resp.StatusCode}";
                        return null;
                    }
                    using (var stream = resp.GetResponseStream())
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        return reader.ReadToEnd();
                    }
                }
            }
            catch (WebException wex)
            {
                if (wex.Response is HttpWebResponse hresp)
                    error = $"HTTP {(int)hresp.StatusCode}";
                else
                    error = wex.Status.ToString();
                return null;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        private void SaveAtomic(string path, string content)
        {
            try
            {
                Directory.CreateDirectory(CacheDir);
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, content, Encoding.UTF8);
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[Sync] Failed writing {path}: {ex.Message}");
            }
        }
    }
}
