using UnityModManagerNet;

namespace FlatFootedFix
{
    public class Settings : UnityModManager.ModSettings
    {
        public bool EnableRtwpToTbmFix = true;
        public bool EnableTbmToRtwpFix = true;
        public bool EnablePostCombatCleanup = true;

        public override void Save(UnityModManager.ModEntry modEntry)
        {
            Save(this, modEntry);
        }
    }
}
