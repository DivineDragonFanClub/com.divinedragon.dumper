using System;
using System.Linq;
using App;

namespace DivineDragon.Characters
{
    /// <summary>One part of a character, as the game's CharacterAppearance slots it.</summary>
    public enum CharacterSlot
    {
        Rig,
        Dress,
        Head,
        Hair,
        Ride,
        RideDress,
        LeftHand,
        RightHand,
        EffectCatalog,
        Magic,
        Accessory,
        Animation,
    }

    /// <summary>A set of <see cref="CharacterSlot"/>s.</summary>
    [Flags]
    public enum CharacterSlots
    {
        None = 0,
        Rig = 1 << (int)CharacterSlot.Rig,
        Dress = 1 << (int)CharacterSlot.Dress,
        Head = 1 << (int)CharacterSlot.Head,
        Hair = 1 << (int)CharacterSlot.Hair,
        Ride = 1 << (int)CharacterSlot.Ride,
        RideDress = 1 << (int)CharacterSlot.RideDress,
        LeftHand = 1 << (int)CharacterSlot.LeftHand,
        RightHand = 1 << (int)CharacterSlot.RightHand,
        EffectCatalog = 1 << (int)CharacterSlot.EffectCatalog,
        Magic = 1 << (int)CharacterSlot.Magic,
        Accessories = 1 << (int)CharacterSlot.Accessory,
        Animations = 1 << (int)CharacterSlot.Animation,

        /// <summary>The rig and the clothes, without the head or hair.</summary>
        Body = Rig | Dress,
        Weapons = LeftHand | RightHand,
        Mount = Ride | RideDress,
        All = (1 << ((int)CharacterSlot.Animation + 1)) - 1,
    }

    public static class CharacterSlotExtensions
    {
        public static CharacterSlots ToFlag(this CharacterSlot slot) => (CharacterSlots)(1 << (int)slot);
        public static bool Contains(this CharacterSlots slots, CharacterSlot slot) => (slots & slot.ToFlag()) != 0;
    }

    /// <summary>
    /// Resolve a person, Emblem or preset through the game's AssetTable.
    /// </summary>
    [Serializable]
    public class CharacterRequest
    {
        /// <summary>Which AssetTable rows apply. Presets ignore it.</summary>
        public AssetTable.Modes Mode = AssetTable.Modes.Combat;

        public string Pid;

        // The playable hero uses one PID for both choices. Blue-haired and demo variants
        // have independent records and keep their own gender.
        public const string HeroPid = "PID_リュール";
        public Gender HeroGender;
        public Gender GenderOverride => !UsesPreset && !UsesEmblem && Pid == HeroPid &&
            (HeroGender == Gender.Male || HeroGender == Gender.Female) ? HeroGender : Gender.None;

        public static bool IsGenderKey(string key) => key == "女性" || key == "男性";

        // A record with no gender can use one optional condition. Keep that single
        // key in the slot and let the game's unit edit supply the matching outfit.
        public Gender GenderFor(PersonData person)
        {
            if (GenderOverride != Gender.None) return GenderOverride;
            if (person.Gender != Gender.None || UsesEmblem || UsesPreset) return person.Gender;
            string key = Conditions?.LastOrDefault(IsGenderKey);
            return key == "女性" ? Gender.Female : key == "男性" ? Gender.Male : Gender.None;
        }

        internal UnitEdit CreateEdit(PersonData person = null)
        {
            var gender = person?.Gender == Gender.None ? GenderFor(person) : GenderOverride;
            return gender == Gender.None ? null : new UnitEdit { Gender = gender };
        }

        // Only the gender inherent to the selected person, Alear variant or Emblem
        // is read-only. An explicit choice on a genderless record stays editable.
        public string GetGenderKey()
        {
            if (UsesPreset) return null;
            var person = !UsesEmblem && !string.IsNullOrEmpty(Pid) ? StructData<PersonData>.TryGet(Pid) : null;
            var god = UsesEmblem ? StructData<GodData>.TryGet(Gid) : null;
            return AssetTable.ViewerGenderKey(person, CreateEdit(), god, Conditions);
        }

        /// <summary>When set, use GodData for the appearance. Pid and Jid still identify the viewer selection.</summary>
        public string Gid;
        public bool GodDarkness;
        public string GodVariant;

        /// <summary>Empty: the person's class.</summary>
        public string Jid;

        /// <summary>An empty item means unarmed for people. Emblems supply their own weapon.</summary>
        public string Iid;

        /// <summary>Set: build this AssetTable preset (like "個人/リュール女") instead of the person, class and weapon.</summary>
        public string Preset;

        /// <summary>Extra AssetTable conditions.</summary>
        public string[] Conditions = Array.Empty<string>();

        /// <summary>The parts to extract.</summary>
        public CharacterSlots Slots = CharacterSlots.All;

        public bool UsesPreset => !string.IsNullOrEmpty(Preset);
        public bool UsesEmblem => !UsesPreset && !string.IsNullOrEmpty(Gid);

        public static CharacterRequest FromPreset(string preset, CharacterSlots slots = CharacterSlots.All) =>
            new CharacterRequest { Preset = preset, Slots = slots };

        public static CharacterRequest FromPerson(string pid, string jid = null, string iid = null, CharacterSlots slots = CharacterSlots.All) =>
            new CharacterRequest { Pid = pid, Jid = jid, Iid = iid, Slots = slots };

        public CharacterRequest Clone()
        {
            var clone = (CharacterRequest)MemberwiseClone();
            clone.Conditions = Conditions?.ToArray() ?? Array.Empty<string>();
            return clone;
        }

        public override string ToString() => UsesPreset
            ? "Preset " + Preset
            : UsesEmblem ? "Emblem " + Gid
            : Pid + " / " + (string.IsNullOrEmpty(Jid) ? "person's class" : Jid) + " / " + (string.IsNullOrEmpty(Iid) ? "no weapon" : Iid);
    }
}
