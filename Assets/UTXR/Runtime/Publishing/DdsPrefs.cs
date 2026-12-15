using UTXR.Prefs;

namespace UTXR.Publishing
{
    [PrefsCatalog]
    internal static class DdsPrefs
    {
        internal static readonly PrefKey<string> TargetIp = PlayerPrefsManager.Define("Dds_TargetIp", "DDS", "192.168.8.154");
        internal static readonly PrefKey<string> InterfaceId = PlayerPrefsManager.Define("Dds_InterfaceId", "DDS", "");
    }
}
