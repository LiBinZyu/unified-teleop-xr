using UTXR.Prefs;

namespace Record3D
{
    [PrefsCatalog]
    internal static class Record3DPrefs
    {
        internal static readonly PrefKey<bool> Enabled = PlayerPrefsManager.Define("Record3D_Enabled", "Record3D", true);
        internal static readonly PrefKey<string> TargetIp = PlayerPrefsManager.Define("Record3D_TargetIp", "Record3D", "192.168.0.194");
        internal static readonly PrefKey<string> InterfaceId = PlayerPrefsManager.Define("Record3D_InterfaceId", "Record3D", "");
        internal static readonly PrefKey<int> IngestFps = PlayerPrefsManager.Define("Record3D_IngestFps", "Record3D", 30, min: 1, max: 60);
        internal static readonly PrefKey<int> MeshLod = PlayerPrefsManager.Define("Record3D_MeshLod", "Record3D", 2, min: 1, max: 8);
        internal static readonly PrefKey<int> PointStep = PlayerPrefsManager.Define("Record3D_PointStep", "Record3D", 2, min: 1, max: 8);
        internal static readonly PrefKey<float> PointSize = PlayerPrefsManager.Define("Record3D_PointSize", "Record3D", 3f, min: 0.5f, max: 15f);
        internal static readonly PrefKey<float> DitherRange = PlayerPrefsManager.Define("Record3D_DitherRange", "Record3D", 0.15f, min: 0.005f, max: 0.30f);
        internal static readonly PrefKey<RenderingMode> Mode = PlayerPrefsManager.Define("Record3D_RenderMode", "Record3D", RenderingMode.Mesh);
        internal static readonly PrefKey<int> ImageRotation = PlayerPrefsManager.Define("Record3D_ImageRotation", "Record3D", 0, min: 0, max: 3);
    }
}
