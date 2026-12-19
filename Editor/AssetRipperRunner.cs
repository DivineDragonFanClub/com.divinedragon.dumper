using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using UnityEditor;
using UnityEngine;

namespace DivineDragon
{
    public class AssetRipperRunner : IDisposable
    {
        private const string APIUrl = "http://127.0.0.1:6969";
        private const string ArgumentsPrefKey = "DivineDragon.Dumper.AssetRipperArgs";
        private const int MaxRetries = 600;
        private const int RetryDelayMs = 50;
        private static Thread _processThread;
        private static Process _assetRipperProcess;
        private static HttpClient _apiClient;
        private static volatile bool _cancelRequested;
        private static readonly StringBuilder _processOutput = new StringBuilder();
        private static readonly Dictionary<string, string> _argumentsCache = new Dictionary<string, string>();

        /// <summary>Set on the main thread before driving AssetRipper from another thread.</summary>
        internal static string UnityVersion;

        public bool Running => _processThread is { IsAlive: true };

        public AssetRipperRunner(string executablePath)
        {
            if (Running)
            {
                UnityEngine.Debug.Log("AssetRipper is already running?");
                return;
            }
            if (string.IsNullOrEmpty(executablePath))
                throw new InvalidOperationException("AssetRipper executable path is not configured. Set it in Preferences > Divine Ripper.");
            if (!File.Exists(executablePath))
                throw new InvalidOperationException($"AssetRipper executable not found at configured path: {executablePath}. Update it in Preferences > Divine Ripper.");

            lock (_processOutput) _processOutput.Clear();
            string arguments = BuildLaunchArguments(executablePath);

            _processThread = new Thread(() =>
            {
                Process process = null;
                try
                {
                    process = StartProcess(executablePath, arguments, _processOutput);
                    _assetRipperProcess = process;
                    while (!process.HasExited)
                    {
                        if (_cancelRequested)
                        {
                            try { process.Kill(); } catch { }
                            break;
                        }
                        Thread.Sleep(200);
                    }
                }
                catch (Exception ex)
                {
                    UnityEngine.Debug.LogError("Process error: " + ex.Message);
                }
                finally
                {
                    process?.Dispose();
                    _assetRipperProcess = null;
                    _cancelRequested = false;
                    UnityEngine.Debug.Log("AssetRipperRunner thread is stopped");
                }
            });
            _processThread.Start();

            // No proxy (Mono's auto-detection is slow) and no timeout (large exports run long).
            _apiClient = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = Timeout.InfiniteTimeSpan };

            bool processDiedEarly = false;
            for (int i = 0; i < MaxRetries; i++)
            {
                var proc = _assetRipperProcess;
                try { processDiedEarly = proc != null && proc.HasExited; }
                catch (InvalidOperationException) { }
                if (processDiedEarly) break;
                try { if (_apiClient.GetAsync(APIUrl).Result.IsSuccessStatusCode) return; }
                catch (Exception) { }
                Thread.Sleep(RetryDelayMs);
            }

            int? exitCode = null;
            try { if (_assetRipperProcess is { HasExited: true } exited) exitCode = exited.ExitCode; }
            catch { }

            string output;
            lock (_processOutput) output = _processOutput.ToString().Trim();

            Dispose();
            _assetRipperProcess = null;
            _cancelRequested = false;

            string reason = processDiedEarly || exitCode.HasValue
                ? $"AssetRipper exited before the HTTP API came up (exit code {exitCode?.ToString() ?? "unknown"})."
                : $"AssetRipper did not respond on {APIUrl} within {(MaxRetries * RetryDelayMs) / 1000}s.";
            throw new InvalidOperationException(
                reason +
                " Verify the executable path in Preferences > Divine Ripper points to a working AssetRipper build " +
                "(the headless server build, not the GUI one).\n" +
                "--- AssetRipper output ---\n" + (string.IsNullOrEmpty(output) ? "(no stdout/stderr captured)" : output));
        }

        public bool SetDefaultUnityVersion() => Post("/Settings/Update", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            { "DefaultVersion", UnityVersion ?? Application.unityVersion },
            { "LightmapTextureExportFormat", "Image" },
            // TGA is faster than PNG to write and to import.
            { "ImageExportFormat", "Tga" },
            // Switch shader programs can't be decompiled; a dummy keeps the name and properties and still compiles.
            { "ShaderExportMode", "Dummy" },
        }));

        public bool AddFile(string path) => PostPath("/LoadFile", path);

        public bool LoadFolder(string path) => PostPath("/LoadFolder", path);

        public bool ExportProject(string path) => PostPath("/Export/UnityProject", path);

        private static bool PostPath(string endpoint, string path) =>
            Post(endpoint, new StringContent($"path={path}", Encoding.ASCII, "application/x-www-form-urlencoded"));

        private static bool Post(string endpoint, HttpContent content)
        {
            var response = _apiClient.PostAsync(APIUrl + endpoint, content).Result;
            if (!response.IsSuccessStatusCode)
                throw new AssetRipperApiException(response.StatusCode, response.ReasonPhrase);
            return true;
        }

        /// <summary>Main thread only. Works out the launch arguments, cached in EditorPrefs per executable.</summary>
        internal static void PrepareLaunchArguments(string executablePath)
        {
            if (string.IsNullOrEmpty(executablePath) || !File.Exists(executablePath))
                return;
            string cacheKey = MakeProbeCacheKey(executablePath);
            if (_argumentsCache.ContainsKey(cacheKey))
                return;
            string stored = EditorPrefs.GetString(ArgumentsPrefKey, "");
            int split = stored.IndexOf('\n');
            if (split > 0 && stored.Substring(0, split) == cacheKey)
                _argumentsCache[cacheKey] = stored.Substring(split + 1);
            else
                EditorPrefs.SetString(ArgumentsPrefKey, cacheKey + "\n" + BuildLaunchArguments(executablePath));
        }

        private static string BuildLaunchArguments(string executablePath)
        {
            string cacheKey = MakeProbeCacheKey(executablePath);
            if (_argumentsCache.TryGetValue(cacheKey, out string cached))
                return cached;

            const string newArgs = "--headless --port 6969";
            string args = newArgs;
            string help = ProbeHelp(executablePath);
            if (string.IsNullOrEmpty(help))
            {
                UnityEngine.Debug.LogWarning("AssetRipper --help probe returned no output; defaulting to '" + newArgs + "'.");
            }
            else if (!help.Contains("--headless") && help.Contains("--launch-browser"))
            {
                args = "--launch-browser=false --port=6969";
                UnityEngine.Debug.LogWarning("Detected an older AssetRipper build (uses --launch-browser). Consider updating to a newer AssetRipper release.");
            }
            else if (!help.Contains("--headless"))
            {
                UnityEngine.Debug.LogWarning("Could not detect AssetRipper command-line flavor from --help output; defaulting to '" + newArgs + "'. Help output was:\n" + help);
            }

            _argumentsCache[cacheKey] = args;
            UnityEngine.Debug.Log($"AssetRipper launch arguments: {args}");
            return args;
        }

        private static string MakeProbeCacheKey(string executablePath)
        {
            try
            {
                var info = new FileInfo(executablePath);
                return $"{executablePath}|{info.LastWriteTimeUtc.Ticks}|{info.Length}";
            }
            catch
            {
                return executablePath;
            }
        }

        private static string ProbeHelp(string executablePath)
        {
            try
            {
                var output = new StringBuilder();
                using var process = StartProcess(executablePath, "--help", output);
                if (!process.WaitForExit(5000))
                {
                    try { process.Kill(); } catch { }
                    UnityEngine.Debug.LogWarning("AssetRipper --help probe timed out after 5s.");
                }
                return output.ToString();
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning($"AssetRipper --help probe failed: {ex.Message}");
                return string.Empty;
            }
        }

        private static Process StartProcess(string executablePath, string arguments, StringBuilder output)
        {
            var process = new Process
            {
                StartInfo = new ProcessStartInfo(executablePath)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    Arguments = arguments,
                    CreateNoWindow = true
                }
            };
            DataReceivedEventHandler append = (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
            process.OutputDataReceived += append;
            process.ErrorDataReceived += append;
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            return process;
        }

        public void Dispose()
        {
            if (Running & _assetRipperProcess != null)
            {
                _apiClient.CancelPendingRequests();
                _apiClient.Dispose();
                _apiClient = null;
                _cancelRequested = true;
                _processThread.Join();
                _processThread = null;
                UnityEngine.Debug.Log("Running Dispose for AssetRipperRunner");
            }
        }
    }
}
