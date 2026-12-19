using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using RipperSettings = DivineDragon.GUI.Settings.DivineRipperSettingsProvider;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace DivineDragon
{
    public enum InputMode
    {
        File,
        Folder
    }

    public class Rip
    {
        private static long s_lastAssetRipperMs;

        /// <returns>True on success; AssetRipper API failures throw <see cref="AssetRipperApiException"/>.</returns>
        public static bool RunAssetRipper(string assetRipperPath, string inputPath, string outputPath, InputMode mode)
        {
            using var runner = new AssetRipperRunner(assetRipperPath);
            runner.SetDefaultUnityVersion();
            if (mode == InputMode.File)
                runner.AddFile(inputPath);
            else
                runner.LoadFolder(inputPath);
            var watch = Stopwatch.StartNew();
            runner.ExportProject(outputPath);
            s_lastAssetRipperMs = watch.ElapsedMilliseconds;
            return true;
        }

        public static bool ExtractAssets(string inputPath, InputMode mode)
        {
            bool keepExport = RipperSettings.IsSyncDevModeEnabled;
            string exportPath = keepExport ? CreatePersistentExportFolder(Path.GetFileNameWithoutExtension(inputPath)) : GenerateTemporaryDirectoryPath();
            Directory.CreateDirectory(exportPath);
            try
            {
                if (!RunAssetRipper(EditorPrefs.GetString(RipperSettings.AssetRipperPathKey, ""), inputPath, exportPath, mode))
                    return false;
                RememberExportPath(exportPath);
                return MergeExtractedAssets(exportPath, out _);
            }
            finally
            {
                if (!keepExport)
                    Directory.Delete(exportPath, true);
            }
        }

        /// <param name="importedAssets">Project paths of the files added to the project</param>
        /// <param name="roots">Assets to copy along with what they reference; null copies everything.</param>
        internal static bool MergeExtractedAssets(string ripperOutputPath, out List<string> importedAssets, IReadOnlyCollection<string> roots = null)
        {
            importedAssets = new List<string>();
            var total = Stopwatch.StartNew();
            AssetDatabase.StartAssetEditing();
            try
            {
                string sourceAssetsPath = Path.Combine(ripperOutputPath, "ExportedProject", "Assets");
                if (!Directory.Exists(sourceAssetsPath))
                {
                    Debug.LogError($"AssetRipper output Assets folder not found: {sourceAssetsPath}");
                    return false;
                }

                int retagged = UnknownTags.Fix(sourceAssetsPath);
                if (retagged > 0)
                    Debug.Log($"[GUID Sync] Restored tag names in {retagged} file(s).");

                var watch = Stopwatch.StartNew();
                var plan = SyncOperationPlanner.BuildPlan(sourceAssetsPath, Application.dataPath, roots);
                var operations = plan.Operations;
                var timing = operations.Timing;
                timing.AssetRipperMs = s_lastAssetRipperMs;
                timing.PlanMs = watch.ElapsedMilliseconds;
                Debug.Log($"[GUID Sync] Planning phase took: {timing.PlanMs}ms");

                watch.Restart();
                SyncOperationRunner.Run(Application.dataPath, sourceAssetsPath, operations, plan.DirectoriesToCreate, plan.StubScriptMappings, plan.ShaderGuidRemaps,
                    RipperSettings.IsFastTextureImportEnabled, RipperSettings.IsScanOrphanReferencesEnabled, RipperSettings.IsNoMipmapsEnabled);
                timing.ExecutionMs = watch.ElapsedMilliseconds;
                Debug.Log($"[GUID Sync] Execution phase took: {timing.ExecutionMs}ms");

                watch.Restart();
                var report = GuidSyncReport.CreateFromOperations(operations);
                timing.ReportMs = watch.ElapsedMilliseconds;
                Debug.Log($"[GUID Sync] Report generation took: {timing.ReportMs}ms");

                int orphanCount = report.OrphanReferences.Count;
                if (report.Mappings.Count > 0 || report.NewFilesImported.Count > 0 || report.SkippedFiles.Count > 0 || orphanCount > 0)
                {
                    bool syncDevModeEnabled = RipperSettings.IsSyncDevModeEnabled;
                    EditorApplication.delayCall += () => GuidSyncReportWindow.HandleReport(report, ripperOutputPath, syncDevModeEnabled);
                }
                importedAssets.AddRange(report.NewFilesImported);

                timing.TotalMs = total.ElapsedMilliseconds;
                Debug.Log($"[GUID Sync] TOTAL sync time: {timing.TotalMs}ms ({total.Elapsed.TotalSeconds:F2}s)");
                string orphanSuffix = orphanCount > 0 ? $", {orphanCount} orphan reference(s) detected — open the sync report" : string.Empty;
                Debug.Log($"Assets merged into project: {report.NewFilesImported.Count} new files imported, {report.SkippedFiles.Count} existing files skipped{orphanSuffix}");
                return true;
            }
            catch (Exception ex)
            {
                Debug.Log($"[GUID Sync] Failed after: {total.ElapsedMilliseconds}ms");
                Debug.LogError($"Failed to copy extracted assets: {ex.Message}");
                return false;
            }
            finally
            {
                // One Refresh is much faster than ImportAsset per copied file.
                var importWatch = Stopwatch.StartNew();
                AssetDatabase.StopAssetEditing();
                AssetDatabase.Refresh();
                Debug.Log($"[Timing] Import: {importWatch.ElapsedMilliseconds}ms");
            }
        }

        // Kept (in sync dev mode) for debugging.
        internal static string CreatePersistentExportFolder(string suggestedName)
        {
            string exportRoot = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "AssetRipperExports").Replace("\\", "/");
            string safeName = string.IsNullOrEmpty(suggestedName)
                ? "Export"
                : suggestedName.Replace(Path.DirectorySeparatorChar, '_').Replace(Path.AltDirectorySeparatorChar, '_');
            foreach (char invalid in Path.GetInvalidFileNameChars())
                safeName = safeName.Replace(invalid, '_');
            string exportPath = Path.Combine(exportRoot, $"{safeName}_{DateTime.Now:yyyyMMdd_HHmmss}").Replace("\\", "/");
            Directory.CreateDirectory(exportPath);
            return exportPath;
        }

        internal static void RememberExportPath(string exportPath)
        {
            if (!RipperSettings.IsSyncDevModeEnabled || string.IsNullOrEmpty(exportPath))
                return;
            string lastPath = DivineRipperWindow.GetLastExportPath();
            if (!string.IsNullOrEmpty(lastPath))
                EditorPrefs.SetString(DivineRipperWindow.PreviousExportPathKey, lastPath);
            EditorPrefs.SetString(DivineRipperWindow.LastExportPathKey, exportPath);
        }

        /// <summary>A random folder path in the OS temp folder; not created, and not meant to be stored.</summary>
        internal static string GenerateTemporaryDirectoryPath() => (Path.GetTempPath() + Path.GetRandomFileName()).Replace("\\", "/");
    }
}
