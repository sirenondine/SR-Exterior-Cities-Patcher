using Mutagen.Bethesda.WPF.Reflection.Attributes;

namespace SRExteriorCitiesPatcher
{

    public class Settings
    {
        [SettingName("Check Load order correctness")]
        [Tooltip("Set to true to do a check for the order of your SREX patches")]
        public bool checkLO = true;


        [SettingName("Ignore Occlusion")]
        [Tooltip("Set to true to ignore all occlusion planes")]
        public bool ignoreOcclusion = true;

        [SettingName("Clean already patched records")]
        [Tooltip("Set to true to remove all records already patched in the SREX patch hub (takes longer but will produce a cleaner patch). Only turn off if you know how to clean those in xEdit yourself.")]
        public bool checkPatches = true;

        [SettingName("Fix city worldspace conditions")]
        [Tooltip("Set to true to replace GetInWorldspace conditions (dialogue, AI packages, quests, scenes, music tracks, perks, spells and other condition-bearing records) that check a city worldspace (no longer used once the cities are moved to Tamriel) with GetInCurrentLoc on the matching city location")]
        public bool fixWorldspaceConditions = true;

        [SettingName("Forward cell locations")]
        [Tooltip("Set to true to forward the location (XLCN) of Tamriel cells edited by SREX or its patches, keeping the last intentional change instead of whatever the winning plugin copied")]
        public bool forwardCellLocations = true;

        [SettingName("Disable Tamriel duplicates of moved objects")]
        [Tooltip("Set to true to disable an object a mod placed in Tamriel as a stand-in for one of its own city objects (e.g. Missives boards), once the city object is moved onto it")]
        public bool disableTamrielDuplicates = true;

        [SettingName("Tamriel duplicate max distance")]
        [Tooltip("How close (in game units) a mod's Tamriel object must be to its moved city object, at either its current or original position, to count as a duplicate")]
        public float duplicateDistance = 512f;

        [SettingName("PATCH MAKER ONLY: Enable navmesh modification")]
        [Tooltip("Set to true to make navmeshes edits. Recommended for patch makers only, will need a run in the CK")]
        public bool enableNavmeshEdit = false;

        [SettingName("PATCH MAKER ONLY: Move SREX and patches navmeshes down (experimental)")]
        [Tooltip("Set to true to move all SREX + patches navmeshes down to -30000.")]
        public bool moveNavmeshes = false;

        [SettingName("Debug")]
        [Tooltip("Activate all the debug messages")]
        public bool debug = false;
    }
}