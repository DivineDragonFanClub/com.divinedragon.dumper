using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Dragonstone;
using UnityEditor;
using UnityEngine;
using RipperSettings = DivineDragon.GUI.Settings.DivineRipperSettingsProvider;

namespace DivineDragon
{
    /// <summary>One caller's share of an extraction and its outcome.</summary>
    public sealed class ExtractionRequest
    {
        private readonly TaskCompletionSource<bool> m_Source = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private Action<ExtractionRequest> m_Completed;

        internal ExtractionRequest(IEnumerable<string> bundles, string label, IEnumerable<string> roots = null)
        {
            Bundles = bundles.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            Label = string.IsNullOrEmpty(label) ? "dumper" : label;
            Roots = roots?.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Project paths of the assets needed, or null for everything.</summary>
        public IReadOnlyList<string> Roots { get; }
        public string Label { get; }
        public IReadOnlyList<string> Bundles { get; }
        public bool IsDone { get; private set; }
        public bool Succeeded { get; private set; }
        /// <summary>Files the run added (Assets/...); may include files from other requests in the same run.</summary>
        public IReadOnlyList<string> ImportedAssets { get; private set; } = Array.Empty<string>();
        public Task<bool> Task => m_Source.Task;

        /// <summary>Runs on the main thread when the request finishes, or right away if it already has.</summary>
        public event Action<ExtractionRequest> Completed
        {
            add { if (IsDone) value?.Invoke(this); else m_Completed += value; }
            remove { m_Completed -= value; }
        }

        public bool Wait()
        {
            BackgroundExtraction.WaitFor(this);
            return Succeeded;
        }

        internal void Complete(bool ok, IReadOnlyList<string> importedAssets)
        {
            if (IsDone) return;
            IsDone = true;
            Succeeded = ok;
            ImportedAssets = importedAssets ?? Array.Empty<string>();
            Action<ExtractionRequest> callbacks = m_Completed;
            m_Completed = null;
            foreach (Action<ExtractionRequest> callback in callbacks?.GetInvocationList() ?? Array.Empty<Delegate>())
            {
                try { callback(this); }
                catch (Exception e) { UnityEngine.Debug.LogException(e); }
            }
            m_Source.TrySetResult(ok);
        }
    }

    /// <summary>Runs AssetRipper extractions one at a time without freezing the editor.</summary>
    [InitializeOnLoad]
    public static class BackgroundExtraction
    {
        private class Job
        {
            public List<ExtractionRequest> Requests;
            public List<string> Files;
            public string Label, StagingDir, ExportPath;
            public int ProgressId;
            public bool KeepExport;
            public Task<bool> RipTask;
            public volatile string Stage = "Starting";
            public volatile float Fraction;
            public volatile bool Cancelled;
            public volatile AssetRipperRunner Runner;
        }

        // Requests not started yet; they all go into the next run.
        private static readonly List<ExtractionRequest> s_Pending = new List<ExtractionRequest>();
        private static Job s_Current;

        public static bool Busy => s_Current != null || s_Pending.Count > 0;

        static BackgroundExtraction()
        {
            EditorApplication.update += Update;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            AssemblyReloadEvents.beforeAssemblyReload += () => Cancel("the editor is reloading scripts");
        }

        /// <param name="files">Absolute paths to bundles in the game's build folder</param>
        public static ExtractionRequest Enqueue(IEnumerable<string> files, string label, IEnumerable<string> roots = null)
        {
            var request = new ExtractionRequest(files, label, roots);
            s_Pending.Add(request);
            return request;
        }

        /// <summary>Cancels the running extraction and drops the queued ones.</summary>
        public static void CancelAll()
        {
            Cancel("cancelled");
            List<ExtractionRequest> pending = s_Pending.ToList();
            s_Pending.Clear();
            CompleteAll(pending, false, null);
        }

        internal static void WaitFor(ExtractionRequest request)
        {
            try
            {
                while (!request.IsDone)
                {
                    Update();
                    if (request.IsDone) break;
                    Job job = s_Current;
                    if (job != null && EditorUtility.DisplayCancelableProgressBar("Extracting " + job.Label, job.Stage, job.Fraction))
                        CancelAll();
                    Thread.Sleep(20);
                }
            }
            finally { EditorUtility.ClearProgressBar(); }
        }

        private static void Update()
        {
            Job job = s_Current;
            if (job == null)
            {
                if (s_Pending.Count > 0) Start();
                return;
            }
            if (!job.RipTask.IsCompleted)
            {
                Progress.Report(job.ProgressId, job.Fraction, job.Stage);
                return;
            }

            bool ok = !job.Cancelled && job.RipTask.Status == TaskStatus.RanToCompletion && job.RipTask.Result;
            List<string> imported = null;
            if (ok)
            {
                Progress.Report(job.ProgressId, 0.95f, "Importing into the project");
                try
                {
                    var watch = Stopwatch.StartNew();
                    Rip.RememberExportPath(job.ExportPath);
                    List<string> roots = job.Requests.All(r => r.Roots != null)
                        ? job.Requests.SelectMany(r => r.Roots).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                        : null;
                    ok = Rip.MergeExtractedAssets(job.ExportPath, out imported, roots);
                    UnityEngine.Debug.Log($"[Timing] Merge and import: {watch.ElapsedMilliseconds}ms");
                }
                catch (Exception e)
                {
                    UnityEngine.Debug.LogException(e);
                    ok = false;
                }
            }
            else if (job.RipTask.Exception != null)
                UnityEngine.Debug.LogError("[Dumper] Extraction failed: " + job.RipTask.Exception.GetBaseException().Message);
            Finish(job, ok, imported);
        }

        private static void Start()
        {
            var job = new Job { Requests = s_Pending.ToList() };
            s_Pending.Clear();
            job.Files = job.Requests.SelectMany(r => r.Bundles).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            job.Label = string.Join(", ", job.Requests.Select(r => r.Label).Distinct());
            if (job.Files.Count == 0)
            {
                UnityEngine.Debug.LogWarning("[Dumper] Nothing to extract for " + job.Label + ".");
                CompleteAll(job.Requests, false, null);
                return;
            }

            // Everything that needs the main thread is read here.
            string ripperPath = EditorPrefs.GetString(RipperSettings.AssetRipperPathKey, "");
            string buildPath = EngageAddressableSettings.GameBuildPath.Replace('\\', '/').TrimEnd('/');
            bool windows = Application.platform == RuntimePlatform.WindowsEditor;
            job.KeepExport = RipperSettings.IsSyncDevModeEnabled;
            AssetRipperRunner.UnityVersion = Application.unityVersion;
            try { AssetRipperRunner.PrepareLaunchArguments(ripperPath); }
            catch (Exception e) { UnityEngine.Debug.LogException(e); }
            job.ExportPath = job.KeepExport ? Rip.CreatePersistentExportFolder(job.Requests[0].Label) : Rip.GenerateTemporaryDirectoryPath();
            Directory.CreateDirectory(job.ExportPath);

            job.ProgressId = Progress.Start("Extracting " + job.Label, job.Files.Count + " bundles");
            Progress.RegisterCancelCallback(job.ProgressId, () => { Cancel("cancelled"); return true; });
            EditorApplication.LockReloadAssemblies();
            UnityEngine.Debug.Log($"[Dumper] Extracting {job.Label}: {job.Files.Count} bundles.");
            s_Current = job;
            job.RipTask = System.Threading.Tasks.Task.Run(() => RunRipper(job, ripperPath, buildPath, windows));
        }

        // Worker thread: no Unity API besides UnityEngine.Debug.Log.
        private static bool RunRipper(Job job, string ripperPath, string buildPath, bool windows)
        {
            var watch = Stopwatch.StartNew();
            void Lap(string what)
            {
                UnityEngine.Debug.Log($"[Timing] {what}: {watch.ElapsedMilliseconds}ms");
                watch.Restart();
            }

            job.Stage = "Staging bundles";
            job.StagingDir = StageBundles(job, buildPath, windows);
            if (job.StagingDir == null) return false;
            Lap($"Stage {job.Files.Count} bundles");

            job.Stage = "Starting AssetRipper";
            using var runner = new AssetRipperRunner(ripperPath);
            job.Runner = runner;
            if (job.Cancelled) return false;
            runner.SetDefaultUnityVersion();
            Lap("AssetRipper start");

            job.Stage = "AssetRipper: loading bundles";
            job.Fraction = 0.15f;
            runner.LoadFolder(job.StagingDir);
            Lap("AssetRipper load");
            if (job.Cancelled) return false;

            job.Stage = "AssetRipper: exporting";
            job.Fraction = 0.4f;
            bool exported = runner.ExportProject(job.ExportPath);
            Lap("AssetRipper export");
            job.Runner = null;
            job.Fraction = 0.9f;
            return exported && !job.Cancelled;
        }

        /// <summary>Hard-links (or copies) the bundles into one folder AssetRipper can load, keeping their relative paths.</summary>
        private static string StageBundles(Job job, string buildPath, bool windows)
        {
            string staging = null;
            try { Directory.CreateDirectory(staging = Path.Combine(Path.GetDirectoryName(buildPath), ".divinedumper-" + Path.GetRandomFileName()).Replace('\\', '/')); }
            catch (Exception) { staging = null; }
            bool link = staging != null;
            if (!link)
                Directory.CreateDirectory(staging = Rip.GenerateTemporaryDirectoryPath());

            for (int i = 0; i < job.Files.Count; i++)
            {
                if (job.Cancelled) return null;
                string source = job.Files[i].Replace('\\', '/');
                string relative = source.StartsWith(buildPath, StringComparison.OrdinalIgnoreCase) ? source.Substring(buildPath.Length) : "/" + Path.GetFileName(source);
                string target = staging + relative;
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                if (!link || !TryHardLink(target, source, windows))
                    File.Copy(source, target, true);
                job.Fraction = 0.1f * (i + 1) / job.Files.Count;
            }
            return staging;
        }

        private static bool TryHardLink(string target, string source, bool windows)
        {
            // A failed link falls back to a copy.
            try { return windows ? WindowsLink(target, source) : UnixLink(target, source); }
            catch (Exception) { return false; }
        }

        // One method per platform: Mono resolves a method's P/Invokes when it compiles it.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool WindowsLink(string target, string source) => CreateHardLink(target, source, IntPtr.Zero);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool UnixLink(string target, string source) => PosixLink(source, target) == 0;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateHardLink(string fileName, string existingFileName, IntPtr securityAttributes);

        // POSIX link(existing, new), for macOS and Linux.
        [DllImport("libc", EntryPoint = "link", SetLastError = true)]
        private static extern int PosixLink(string existingPath, string newPath);

        private static void Cancel(string reason)
        {
            Job job = s_Current;
            if (job == null || job.Cancelled) return;
            job.Cancelled = true;
            UnityEngine.Debug.LogWarning("[Dumper] Extraction stopped: " + reason + ".");
            // Killing AssetRipper fails the worker's pending request, which ends the task.
            try { job.Runner?.Dispose(); }
            catch (Exception e) { UnityEngine.Debug.LogException(e); }
            if (!job.RipTask.IsCompleted) job.RipTask.Wait(5000);
            Finish(job, false, null);
        }

        private static void Finish(Job job, bool ok, List<string> imported)
        {
            if (s_Current != job) return;
            s_Current = null;
            EditorApplication.UnlockReloadAssemblies();
            Progress.Finish(job.ProgressId, ok ? Progress.Status.Succeeded : job.Cancelled ? Progress.Status.Canceled : Progress.Status.Failed);
            TryDelete(job.StagingDir);
            if (!job.KeepExport) TryDelete(job.ExportPath);
            CompleteAll(job.Requests, ok, imported);
        }

        private static void CompleteAll(IEnumerable<ExtractionRequest> requests, bool ok, List<string> imported)
        {
            foreach (ExtractionRequest request in requests)
                request.Complete(ok, imported);
        }

        private static void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.ExitingEditMode || s_Current == null) return;
            // Without a domain reload the job survives.
            if (EditorSettings.enterPlayModeOptionsEnabled && (EditorSettings.enterPlayModeOptions & EnterPlayModeOptions.DisableDomainReload) != 0) return;
            UnityEngine.Debug.LogWarning("[Dumper] An extraction is running; enter Play mode once it finishes (see the progress bar in the bottom right corner).");
            EditorApplication.isPlaying = false;
        }

        private static void TryDelete(string directory)
        {
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return;
            try { Directory.Delete(directory, true); }
            catch (Exception e) { UnityEngine.Debug.LogWarning($"[Dumper] Could not delete {directory}: {e.Message}"); }
        }
    }
}
