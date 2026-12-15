using UnityEditor;
using UnityEngine;
using UTXR.BodyTracking;

namespace UTXR.Editor
{
    public static class SMPLPrefabGenerator
    {
        private const string PrefabPath = "Assets/UTXR/Runtime/BodyTracking/SMPL_Skeleton.prefab";

        // Skin bind offsets from mosh_cmu_7516_f_lbs_10_207_0_v1.0.2.fbx, in meters.
        // Mirror X for Unity's +Z forward convention. The bind rotations are all identity.
        // Collar and shoulder X offsets are halved to halve the width across the upper-arm roots.
        private static readonly (string Name, int Parent, Vector3 Position)[] BindPose =
        {
            ("Pelvis", -1, new Vector3(0.00277767f, 0.98347707f, 0.02633349f)),
            ("L_Hip", 0, new Vector3(-0.05480027f, -0.07908711f, -0.01781437f)),
            ("R_Hip", 0, new Vector3(0.05621697f, -0.08737569f, -0.01397313f)),
            ("Spine1", 0, new Vector3(-0.00461140f, 0.11877092f, -0.03636630f)),
            ("L_Knee", 1, new Vector3(-0.04653187f, -0.39515546f, 0.01055888f)),
            ("R_Knee", 2, new Vector3(0.04573397f, -0.39039226f, -0.00316431f)),
            ("Spine2", 3, new Vector3(-0.00414663f, 0.13160158f, 0.02489283f)),
            ("L_Ankle", 4, new Vector3(0.01359747f, -0.43393844f, -0.03470866f)),
            ("R_Ankle", 5, new Vector3(-0.01816828f, -0.42645414f, -0.03206806f)),
            ("Spine3", 6, new Vector3(0.00186637f, 0.05290379f, 0.00085105f)),
            ("L_Foot", 7, new Vector3(-0.04545849f, -0.06086932f, 0.11989515f)),
            ("R_Foot", 8, new Vector3(0.03458885f, -0.06307499f, 0.12826158f)),
            ("Neck", 9, new Vector3(0.01303388f, 0.20329730f, -0.02560315f)),
            ("L_Collar", 9, new Vector3(-0.03511812f, 0.10992651f, -0.01788398f)),
            ("R_Collar", 9, new Vector3(0.04072489f, 0.10841031f, -0.02216544f)),
            ("Head", 12, new Vector3(-0.01071829f, 0.09027744f, 0.05190898f)),
            ("L_Shoulder", 13, new Vector3(-0.05990798f, 0.04639635f, -0.01763808f)),
            ("R_Shoulder", 14, new Vector3(0.055110395f, 0.04775035f, -0.00748891f)),
            ("L_Elbow", 16, new Vector3(-0.26047750f, -0.01718634f, -0.02271632f)),
            ("R_Elbow", 17, new Vector3(0.26455675f, -0.01697282f, -0.02933141f)),
            ("L_Wrist", 18, new Vector3(-0.26911649f, 0.01310697f, -0.00833619f)),
            ("R_Wrist", 19, new Vector3(0.27353617f, 0.00900338f, -0.00610075f)),
            ("L_Hand", 20, new Vector3(-0.08619849f, -0.01053004f, -0.01566573f)),
            ("R_Hand", 21, new Vector3(0.08783349f, -0.00855314f, -0.01033289f)),
        };

        [MenuItem("Tools/Generate SMPL Skeleton Prefab")]
        public static void GenerateSMPLPrefab()
        {
            bool exists = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath) != null;
            var root = exists ? PrefabUtility.LoadPrefabContents(PrefabPath) : new GameObject("SMPL_Skeleton");
            try
            {
                if (!root.TryGetComponent<PoseDebugAxis>(out _))
                    root.AddComponent<PoseDebugAxis>();

                var joints = new Transform[BindPose.Length];
                for (int i = 0; i < BindPose.Length; i++)
                {
                    var (name, parentIndex, position) = BindPose[i];
                    var parent = parentIndex < 0 ? root.transform : joints[parentIndex];
                    var joint = parent.Find(name);
                    if (joint == null)
                    {
                        joint = new GameObject(name).transform;
                        joint.SetParent(parent, false);
                    }
                    joint.SetLocalPositionAndRotation(position, Quaternion.identity);
                    joint.localScale = Vector3.one;
                    joints[i] = joint;
                }

                if (PrefabUtility.SaveAsPrefabAsset(root, PrefabPath) == null)
                    throw new System.InvalidOperationException($"Could not save {PrefabPath}");
            }
            finally
            {
                if (exists) PrefabUtility.UnloadPrefabContents(root);
                else Object.DestroyImmediate(root);
            }
        }
    }
}
