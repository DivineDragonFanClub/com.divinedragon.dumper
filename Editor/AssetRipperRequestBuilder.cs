using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DivineDragon
{
    public class AssetRipperRequestBuilder
    {
        private readonly List<string> files = new List<string>();
        private List<string> roots;

        public AssetRipperRequestBuilder AddFile(string filepath)
        {
            files.Add(filepath);
            return this;
        }

        /// <summary>Copies only the assets reachable from these project paths instead of everything in the bundles.</summary>
        public AssetRipperRequestBuilder KeepOnlyReferencedFrom(IEnumerable<string> assetPaths)
        {
            roots = assetPaths?.ToList();
            return this;
        }

        /// <summary>Extracts the queued files without blocking the editor; see <see cref="BackgroundExtraction"/>.</summary>
        /// <param name="label">Short name for the progress bar and the export folder</param>
        public ExtractionRequest ExportInBackground(string label) => BackgroundExtraction.Enqueue(files, label, roots);

        /// <summary>Extracts the queued files and returns once they are in the project. Blocks the editor.</summary>
        public bool Export(string exportDirectory)
        {
            if (string.IsNullOrEmpty(exportDirectory))
                Debug.LogError("Export directory path cannot be null or empty.");
            return ExportInBackground(exportDirectory).Wait();
        }
    }
}
