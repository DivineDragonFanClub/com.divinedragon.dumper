using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using App;
using Combat;
using UnityEditor;
using UnityEngine;

namespace DivineDragon.Characters
{
    /// <summary>
    /// Builds characters the way the game does (AssetTable) and extracts their parts. Nothing here opens a window;
    /// <see cref="CharacterExtractionWindow.Open"/> lets the user choose.
    /// </summary>
    /// <example>
    /// Céline's clothes and accessories, without her head:
    /// <code>
    /// CharacterExtraction.Extract(CharacterRequest.FromPerson("PID_セリーヌ", slots: CharacterSlots.Body | CharacterSlots.Accessories))
    ///     .Completed += handle => Debug.Log(string.Join("\n", handle.AssetPaths()));
    /// </code>
    /// </example>
    public static class CharacterExtraction
    {
        /// <summary>
        /// Runs the game's AssetTable for the request and lists the character's parts, keeping those in
        /// <see cref="CharacterRequest.Slots"/>. Extracts nothing. Null on failure, with the reason in <paramref name="error"/>.
        /// </summary>
        public static CharacterManifest Resolve(CharacterRequest request, out string error)
        {
            CharacterAppearance appearance = BuildAppearance(request, out string label, out error);
            if (appearance == null)
                return null;
            return CharacterManifest.Create(appearance, label, request.Clone()).Keep(request.Slots);
        }

        /// <summary>The game's appearance for a request, or null with the reason in <paramref name="error"/>.</summary>
        public static CharacterAppearance BuildAppearance(CharacterRequest request, out string label, out string error) =>
            BuildAppearance(request, out label, out error, null);

        public static CharacterAppearance BuildAppearance(CharacterRequest request, out string label, out string error, Action<AssetTable> onRowApplied)
        {
            label = request?.ToString();
            error = null;
            if (request == null)
            {
                error = "No request.";
                return null;
            }
            if (!GameDataEditorLoader.EnsureLoaded())
            {
                error = GameDataEditorLoader.LastError;
                return null;
            }

            AssetTable.Result result;
            if (request.UsesPreset)
            {
                AssetTable row = StructData<AssetTable>.GetList().FirstOrDefault(r => r.PresetName == request.Preset);
                if (row == null)
                {
                    error = "No AssetTable preset named " + request.Preset;
                    return null;
                }
                result = new AssetTable.Result { OnRowApplied = onRowApplied }.Setup(row);
                label = PresetNames.English(request.Preset);
            }
            else if (request.UsesEmblem)
            {
                var god = StructData<GodData>.TryGet(request.Gid);
                if (god == null)
                {
                    error = "No Emblem " + request.Gid;
                    return null;
                }
                var keys = request.Conditions ?? Array.Empty<string>();
                if (!string.IsNullOrEmpty(request.GodVariant))
                    keys = keys.Concat(new[] { request.GodVariant }).ToArray();
                result = new AssetTable.Result { OnRowApplied = onRowApplied }.Setup(request.Mode, god, request.GodDarkness, keys);
            }
            else
            {
                PersonData person = StructData<PersonData>.TryGet(request.Pid);
                if (person == null)
                {
                    error = "No person " + request.Pid;
                    return null;
                }
                JobData job = StructData<JobData>.TryGet(string.IsNullOrEmpty(request.Jid) ? person.Jid : request.Jid);
                if (!string.IsNullOrEmpty(request.Jid) && job == null)
                {
                    error = "No class " + request.Jid;
                    return null;
                }
                ItemData weapon = string.IsNullOrEmpty(request.Iid) ? null : StructData<ItemData>.TryGet(request.Iid);
                if (!string.IsNullOrEmpty(request.Iid) && weapon == null)
                {
                    error = "No item " + request.Iid;
                    return null;
                }
                result = new AssetTable.Result { OnRowApplied = onRowApplied, ViewerEdit = request.CreateEdit(person) }
                    .Setup(request.Mode, person, job, weapon, request.Conditions ?? Array.Empty<string>());
                string gender = request.GenderOverride == Gender.None ? "" : " (" + request.GenderOverride + ")";
                label = person.Pid + gender + " / " + (job != null ? job.Jid : "no class") + " / " + (weapon != null ? weapon.Iid : "no weapon");
            }

            CharacterAppearance appearance = CharacterAppearance.CreateFromResult(result, 1);
            if (appearance == null)
                error = label + ": the AssetTable gives no body model for this.";
            return appearance;
        }

        /// <summary>Resolves the request and extracts the parts in its <see cref="CharacterRequest.Slots"/>, in the background.</summary>
        public static CharacterExtractionHandle Extract(CharacterRequest request, bool keepOnlyReferenced = false)
        {
            CharacterManifest manifest = Resolve(request, out string error);
            return manifest == null ? CharacterExtractionHandle.Failed(null, error) : Extract(manifest, null, keepOnlyReferenced);
        }

        /// <summary>Extracts everything several appearances need in one run, logging their warnings. Null if there was nothing to extract.</summary>
        public static ExtractionRequest Extract(IEnumerable<(string label, CharacterAppearance appearance)> characters, string label, bool keepOnlyReferenced = false)
        {
            var addresses = new List<string>();
            foreach (var (name, appearance) in characters)
            {
                CharacterManifest manifest = CharacterManifest.Create(appearance, name);
                foreach (string warning in manifest.Warnings)
                    Debug.LogWarning("[Characters] " + name + ": " + warning);
                addresses.AddRange(manifest.Addresses);
            }
            return Dumper.ExtractAddressesInBackground(addresses, label, keepOnlyReferenced);
        }

        /// <summary>Extracts a manifest's included parts, with what they depend on, in the background.</summary>
        /// <param name="label">Short name for the progress bar; defaults to "character"</param>
        /// <param name="keepOnlyReferenced">Copy only what the parts reference, not everything in their bundles</param>
        public static CharacterExtractionHandle Extract(CharacterManifest manifest, string label = null, bool keepOnlyReferenced = false)
        {
            if (manifest == null)
                return CharacterExtractionHandle.Failed(null, "No manifest.");
            foreach (string warning in manifest.Warnings)
                Debug.LogWarning("[Characters] " + (manifest.Label ?? "character") + ": " + warning);
            List<string> addresses = manifest.Addresses.ToList();
            if (addresses.Count == 0)
                return CharacterExtractionHandle.Failed(manifest, "No part to extract.");
            ExtractionRequest request = Dumper.ExtractAddressesInBackground(addresses, string.IsNullOrEmpty(label) ? "character" : label, keepOnlyReferenced);
            return request == null
                ? CharacterExtractionHandle.Failed(manifest, "The extraction could not start. See the console.")
                : new CharacterExtractionHandle(manifest, request, null);
        }
    }

    /// <summary>A character extraction in progress, and what it brought into the project.</summary>
    public sealed class CharacterExtractionHandle
    {
        private readonly TaskCompletionSource<bool> m_Failed;
        private Action<CharacterExtractionHandle> m_Completed;

        internal CharacterExtractionHandle(CharacterManifest manifest, ExtractionRequest request, string error)
        {
            Manifest = manifest;
            Request = request;
            Error = error;
            if (request == null)
            {
                m_Failed = new TaskCompletionSource<bool>();
                m_Failed.SetResult(false);
                return;
            }
            request.Completed += _ =>
            {
                Action<CharacterExtractionHandle> callbacks = m_Completed;
                m_Completed = null;
                foreach (Action<CharacterExtractionHandle> callback in callbacks?.GetInvocationList() ?? Array.Empty<Delegate>())
                {
                    try { callback(this); }
                    catch (Exception e) { Debug.LogException(e); }
                }
            };
        }

        internal static CharacterExtractionHandle Failed(CharacterManifest manifest, string error)
        {
            Debug.LogError("[Characters] " + error);
            return new CharacterExtractionHandle(manifest, null, error);
        }

        /// <summary>The parts asked for; null if the request could not be resolved.</summary>
        public CharacterManifest Manifest { get; }

        /// <summary>The dumper's extraction, or null if it never started.</summary>
        public ExtractionRequest Request { get; }

        /// <summary>Why it never started, or null.</summary>
        public string Error { get; }

        public bool IsDone => Request == null || Request.IsDone;
        public bool Succeeded => Request != null && Request.Succeeded;
        public Task<bool> Task => Request?.Task ?? m_Failed.Task;

        /// <summary>Runs on the main thread when the extraction finishes, or right away if it already has.</summary>
        public event Action<CharacterExtractionHandle> Completed
        {
            add { if (IsDone) value?.Invoke(this); else m_Completed += value; }
            remove { m_Completed -= value; }
        }

        /// <summary>Waits for the extraction, blocking the editor.</summary>
        public bool Wait() => Request != null && Request.Wait();

        /// <summary>Project paths of the extracted parts in these slots.</summary>
        public IEnumerable<string> AssetPaths(CharacterSlots slots = CharacterSlots.All) =>
            Manifest == null
                ? Enumerable.Empty<string>()
                : Manifest.Included.Where(e => slots.Contains(e.Slot)).Select(e => e.AssetPath).Where(p => p != null).Distinct();

        /// <summary>The extracted assets in these slots, loaded.</summary>
        public IEnumerable<T> LoadAll<T>(CharacterSlots slots = CharacterSlots.All) where T : UnityEngine.Object =>
            AssetPaths(slots).Select(AssetDatabase.LoadAssetAtPath<T>).Where(a => a != null);

        /// <summary>The first extracted asset in a slot, like the body prefab, or null.</summary>
        public T Load<T>(CharacterSlot slot) where T : UnityEngine.Object => LoadAll<T>(slot.ToFlag()).FirstOrDefault();
    }
}
