using System;
using System.Collections.Generic;
using System.Linq;
using Combat;

namespace DivineDragon.Characters
{
    /// <summary>
    /// What a character is made of: each part with its game asset and catalog address. Choose the parts to extract with
    /// <see cref="Keep"/> or each entry's <see cref="Entry.Included"/>, then pass it to <see cref="CharacterExtraction.Extract(CharacterManifest, string, bool)"/>.
    /// </summary>
    public sealed class CharacterManifest
    {
        public sealed class Entry
        {
            public CharacterSlot Slot { get; internal set; }

            /// <summary>The game's asset name, like "uBody_Swd0AF_c000".</summary>
            public string Name { get; internal set; }

            /// <summary>The address in the game's catalog.</summary>
            public string Address { get; internal set; }

            /// <summary>Whether it gets extracted.</summary>
            public bool Included { get; set; } = true;

            /// <summary>Where the asset lands in the project, or null if the catalog doesn't say.</summary>
            public string AssetPath => CBT.GetAssetPathForAddress(Address);

            public override string ToString() => Slot + ": " + Name;
        }

        private readonly List<Entry> m_Entries = new List<Entry>();
        private readonly List<string> m_Warnings = new List<string>();

        /// <summary>The request it was resolved from, or null if it was made from names.</summary>
        public CharacterRequest Request { get; private set; }

        /// <summary>The game's appearance, or null if it was made from names.</summary>
        public CharacterAppearance Appearance { get; private set; }

        public string Label { get; private set; }
        public IReadOnlyList<Entry> Entries => m_Entries;

        /// <summary>Names the game's catalog doesn't know, and other problems found while resolving.</summary>
        public IReadOnlyList<string> Warnings => m_Warnings;

        public IEnumerable<Entry> Included => m_Entries.Where(e => e.Included);
        public IEnumerable<string> Addresses => Included.Select(e => e.Address).Distinct(StringComparer.Ordinal);

        /// <summary>Includes the entries in these slots and excludes the rest.</summary>
        public CharacterManifest Keep(CharacterSlots slots)
        {
            foreach (Entry entry in m_Entries)
                entry.Included = slots.Contains(entry.Slot);
            return this;
        }

        public IEnumerable<Entry> InSlots(CharacterSlots slots) => m_Entries.Where(e => slots.Contains(e.Slot));

        /// <summary>The slot for each of CharacterAppearance's asset indices (Combat.AssetType), or null for the animation ones.</summary>
        public static CharacterSlot? SlotForAssetType(int assetType)
        {
            if (assetType >= (int)AssetType.Acc0Model && assetType <= (int)AssetType.Acc7Model)
                return CharacterSlot.Accessory;
            if (assetType == (int)AssetType.BodyAnim || assetType == (int)AssetType.RideAnim || assetType < 0 || assetType >= (int)AssetType.Max)
                return null;
            return (CharacterSlot)assetType;
        }

        /// <summary>An appearance's model names in Combat.AssetType order, null for empty slots.</summary>
        public static List<string> ModelNames(CharacterAppearance appearance)
        {
            var names = new List<string>();
            for (int i = 0; i < (int)AssetType.Max; i++)
            {
                try
                {
                    names.Add(appearance[i]?.Name);
                }
                catch (IndexOutOfRangeException)
                {
                    break;
                }
            }
            return names;
        }

        /// <summary>The parts of a game appearance. Needs the game's catalog (Dumper.Initialize).</summary>
        public static CharacterManifest Create(CharacterAppearance appearance, string label = null, CharacterRequest request = null)
        {
            CharacterManifest manifest = Create(ModelNames(appearance), appearance?.AnimsetNames, label);
            manifest.Appearance = appearance;
            manifest.Request = request;
            return manifest;
        }

        /// <param name="modelNames">Asset names in Combat.AssetType order (the animation slots are skipped)</param>
        /// <param name="animsetNames">Animset names, resolved to clips through GameData/AnimSet.xml</param>
        public static CharacterManifest Create(IList<string> modelNames, IList<string> animsetNames, string label = null)
        {
            var manifest = new CharacterManifest { Label = label };
            if (!Dumper.Initialize())
            {
                manifest.m_Warnings.Add("The game's catalog could not be loaded.");
                return manifest;
            }

            for (int i = 0; i < (modelNames?.Count ?? 0); i++)
            {
                string name = modelNames[i];
                CharacterSlot? slot = SlotForAssetType(i);
                if (slot == null || string.IsNullOrEmpty(name) || name == "--" || name.EndsWith("_null", StringComparison.Ordinal))
                    continue;
                string address = CBT.ResolveAddress(AssetName.MakeAddressablesPath(name));
                if (address == null)
                    manifest.m_Warnings.Add(name + " has no address in the game catalog.");
                else
                    manifest.Add(slot.Value, name, address);
            }

            if (animsetNames != null && animsetNames.Any(n => !string.IsNullOrEmpty(n)))
            {
                if (AnimsetResolver.FindAnimSetXml() == null)
                    manifest.m_Warnings.Add("GameData/AnimSet.xml is not extracted yet, so the animation clips were skipped.");
                foreach (string clip in AnimsetResolver.ResolveClipNames(animsetNames))
                {
                    // Clips the animsets name but the game doesn't ship are normal (unused distances and rider variants).
                    string address = CBT.ResolveAddress(AssetName.MakeAddressablesPath(clip));
                    if (address != null)
                        manifest.Add(CharacterSlot.Animation, clip, address);
                }
            }
            return manifest;
        }

        private void Add(CharacterSlot slot, string name, string address)
        {
            if (m_Entries.Any(e => e.Address == address))
                return;
            m_Entries.Add(new Entry { Slot = slot, Name = name, Address = address });
        }
    }
}
