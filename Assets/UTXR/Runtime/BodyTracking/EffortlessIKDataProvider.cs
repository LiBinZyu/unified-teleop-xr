using UnityEngine;
using UnityEngine.Events;
using System.Collections;
using RootMotion.FinalIK;

namespace UTXR.BodyTracking
{
    /// <summary>
    /// VRIK-based auto-proportioning IK solver that acts as a BodyDataProvider.
    /// Replaces PicoBodyDataProvider when in Effortless_Fullbody mode.
    /// </summary>
    [DefaultExecutionOrder(32000)] // Must run after VRIK solver (order 0) and all other LateUpdates
    public class EffortlessIKDataProvider : MonoBehaviour, IBodyDataProvider
    {
        [Tooltip("Reference to the VRIK component on the character.")]
        public VRIK ik;
        [Tooltip("Reference to the root of the generated SMPL skeleton (SMPL_Skeleton).")]
        public Transform smplRoot;
        
        public Transform controller_l_tracker;
        public Transform controller_r_tracker;
        public Transform head_tracker;

        [Tooltip("Settings used during calibration (offsets, weights, etc.)")]
        public VRIKCalibrator.Settings calibrationSettings = new VRIKCalibrator.Settings();

        [Tooltip("How many seconds to measure the arm reach after clicking Calibrate.")]
        public float calibrationDuration = 5f;
        
        [Header("Mode Configuration")]
        [Tooltip("If true, simulates wearing the tracker on the neck by adding an offset to the head_tracker.")]
        public bool useNeckWornMode = false;
        
        [Tooltip("The local offset applied to the head_tracker when in Neck Worn Mode.")]
        public Vector3 neckWornOffset = new Vector3(0f, 0.1f, -0.05f);
        
        [Header("Calibration Events")]
        public UnityEvent onCalibrationStarted = new UnityEvent();
        public UnityEvent onCalibrationSucceeded = new UnityEvent();
        public UnityEvent onCalibrationFailed = new UnityEvent();
        public UnityEvent onCalibrationSessionEnded = new UnityEvent();
        
        // IBodyDataProvider Implementation
        public bool IsTrackingDataValid => _providerRunning && _hasCalibration
            && ik != null && ik.isActiveAndEnabled && ik.solver.initiated
            && ik.solver.spine.headTarget != null && ik.solver.IKPositionWeight > 0f && ik.solver.LOD < 2;

        /// <summary>
        /// VRIK solver computes bone transforms only; it does not provide native joint velocity interface.
        /// </summary>
        public bool HasJointVelocities => false;

        /// <summary>
        /// VRIK solver computes bone transforms only; it does not provide native joint acceleration interface.
        /// </summary>
        public bool HasJointAccelerations => false;
        
        private Transform virtualNeckTracker;
        private bool isCalibrating;
        private bool _providerRunning;
        private bool _hasCalibration;
        
        // Cache the 24 SMPL joints for quick access in LateUpdate
        private Transform[] _smplJoints;

        public bool TryGetJointVelocity(int jointIndex, out Vector3 linearVelocity, out Vector3 angularVelocity)
        {
            linearVelocity = Vector3.zero;
            angularVelocity = Vector3.zero;
            return false;
        }

        public bool TryGetJointAcceleration(int jointIndex, out Vector3 linearAcceleration, out Vector3 angularAcceleration)
        {
            linearAcceleration = Vector3.zero;
            angularAcceleration = Vector3.zero;
            return false;
        }

        private void Start()
        {
            // Ensure VRIK solver is disabled on start if tracking provider has not been started yet
            if (!_providerRunning && ik != null)
            {
                ik.enabled = false;
            }
        }

        private void OnDisable()
        {
            StopProvider();
        }

        public void StartProvider()
        {
            if (_providerRunning || !isActiveAndEnabled) return;
            if (ik != null && ik.references.root == null) AssignSMPLReferences();
            if (ik == null || !ik.references.isFilled)
            {
                Debug.LogWarning("[EffortlessIK] Cannot start: missing VRIK or skeleton references.", this);
                return;
            }

            UpdateBoneMappingFromVRIK();
            _providerRunning = true;
            ik.enabled = true;
            if (!_hasCalibration) Debug.Log("[EffortlessIK] Waiting for calibration before publishing body poses.", this);
        }

        public void StopProvider()
        {
            _providerRunning = false;
            if (ik != null)
                ik.enabled = false;

            if (isCalibrating)
            {
                StopAllCoroutines();
                isCalibrating = false;
                onCalibrationSessionEnded?.Invoke();
            }

        }

        public void TriggerCalibration() => Calibrate();

        public void UpdateSkeleton(BodyTrackingSkeletonFactory factory, Vector3 originPos, Quaternion invOriginRot, bool applyOriginOffset)
        {
            if (!IsTrackingDataValid) return;

            if (factory != null && !factory.IsUsingExternalTransforms)
            {
                if (_smplJoints != null && _smplJoints.Length == 24)
                {
                    factory.InitializeFromExistingTransforms(_smplJoints);
                }
            }
        }

        private void UpdateBoneMappingFromVRIK()
        {
            if (ik == null || ik.references.root == null) return;
            
            _smplJoints = new Transform[24];
            
            // Safely map VRIK references to Pico's 24-joint format
            _smplJoints[0] = ik.references.pelvis;
            _smplJoints[1] = ik.references.leftThigh;
            _smplJoints[2] = ik.references.rightThigh;
            _smplJoints[3] = ik.references.spine;
            _smplJoints[4] = ik.references.leftCalf;
            _smplJoints[5] = ik.references.rightCalf;
            _smplJoints[6] = ik.references.spine; 
            _smplJoints[7] = ik.references.leftFoot;
            _smplJoints[8] = ik.references.rightFoot;
            _smplJoints[9] = ik.references.chest;
            _smplJoints[10] = ik.references.leftToes != null ? ik.references.leftToes : ik.references.leftFoot;
            _smplJoints[11] = ik.references.rightToes != null ? ik.references.rightToes : ik.references.rightFoot;
            _smplJoints[12] = ik.references.neck;
            _smplJoints[13] = ik.references.leftShoulder;
            _smplJoints[14] = ik.references.rightShoulder;
            _smplJoints[15] = ik.references.head;
            _smplJoints[16] = ik.references.leftUpperArm;
            _smplJoints[17] = ik.references.rightUpperArm;
            _smplJoints[18] = ik.references.leftForearm;
            _smplJoints[19] = ik.references.rightForearm;
            _smplJoints[20] = ik.references.leftHand;
            _smplJoints[21] = ik.references.rightHand;
            _smplJoints[22] = ik.references.leftHand; // Fallbacks for Pico's extra hand joints
            _smplJoints[23] = ik.references.rightHand;
        }


        [ContextMenu("Assign SMPL References to VRIK")]
        public void AssignSMPLReferences()
        {
            if (ik == null || smplRoot == null) return;

            VRIK.References refs = new VRIK.References();
            refs.root = smplRoot;
            
            Transform[] allBones = smplRoot.GetComponentsInChildren<Transform>(true);
            
            foreach (Transform t in allBones)
            {
                switch (t.name)
                {
                    case "Pelvis": refs.pelvis = t; break;
                    case "Spine1": refs.spine = t; break;
                    case "Spine3": refs.chest = t; break;
                    case "Neck": refs.neck = t; break;
                    case "Head": refs.head = t; break;
                    
                    case "L_Collar": refs.leftShoulder = t; break;
                    case "L_Shoulder": refs.leftUpperArm = t; break;
                    case "L_Elbow": refs.leftForearm = t; break;
                    case "L_Wrist": refs.leftHand = t; break;
                    
                    case "R_Collar": refs.rightShoulder = t; break;
                    case "R_Shoulder": refs.rightUpperArm = t; break;
                    case "R_Elbow": refs.rightForearm = t; break;
                    case "R_Wrist": refs.rightHand = t; break;
                    
                    case "L_Hip": refs.leftThigh = t; break;
                    case "L_Knee": refs.leftCalf = t; break;
                    case "L_Ankle": refs.leftFoot = t; break;
                    case "L_Foot": refs.leftToes = t; break;
                    
                    case "R_Hip": refs.rightThigh = t; break;
                    case "R_Knee": refs.rightCalf = t; break;
                    case "R_Ankle": refs.rightFoot = t; break;
                    case "R_Foot": refs.rightToes = t; break;
                }
            }

            ik.references = refs;
            Debug.Log("[EffortlessIK] SMPL skeleton bones mapped to VRIK references successfully!");
        }
        
        [ContextMenu("Toggle Neck Worn Mode")]
        public void ToggleTrackerMode()
        {
            SetNeckWornMode(!useNeckWornMode);
        }
        
        public void SetNeckWornMode(bool useNeckWorn)
        {
            if (isCalibrating || useNeckWornMode == useNeckWorn) return;
            useNeckWornMode = useNeckWorn;
            if (_hasCalibration)
                _hasCalibration = _providerRunning && InstantCalibrate();
        }
        

        [ContextMenu("Start Calibration")]
        public void Calibrate()
        {
            if (!_providerRunning || !isActiveAndEnabled || isCalibrating) return;
            StartCoroutine(CalibrationRoutine());
        }

        private IEnumerator CalibrationRoutine()
        {
            isCalibrating = true;
            _hasCalibration = false;
            onCalibrationStarted?.Invoke();
            
            Debug.Log($"[EffortlessIK] Calibration started. Please stretch arms fully (T-Pose) for {calibrationDuration} seconds...");
            
            float timer = 0f;
            float maxLeftReach = 0f;
            float maxRightReach = 0f;
            
            Transform activeHeadTracker = GetActiveHeadTracker();
            
            // Measure the maximum reach over N seconds
            while (timer < calibrationDuration)
            {
                timer += Time.deltaTime;
                
                if (activeHeadTracker != null && controller_l_tracker != null && controller_r_tracker != null)
                {
                    float leftDist = Vector3.Distance(activeHeadTracker.position, controller_l_tracker.position);
                    float rightDist = Vector3.Distance(activeHeadTracker.position, controller_r_tracker.position);
                    
                    if (leftDist > maxLeftReach) maxLeftReach = leftDist;
                    if (rightDist > maxRightReach) maxRightReach = rightDist;
                }
                
                yield return null;
            }
            
            if (_providerRunning && activeHeadTracker != null && activeHeadTracker.position.y <= 2.0f &&
                CalibrateWithArmReach(maxLeftReach, maxRightReach))
            {
                _hasCalibration = true;
                onCalibrationSucceeded?.Invoke();
                Debug.Log("[EffortlessIK] Auto-Proportion Calibration Complete!");

                yield return new WaitForEndOfFrame();
                if (IsTrackingDataValid && ik.solver.leftArm.target != null && ik.solver.rightArm.target != null)
                {
                    var bones = ik.references;
                    float leftLength = Vector3.Distance(bones.leftUpperArm.position, bones.leftForearm.position)
                        + Vector3.Distance(bones.leftForearm.position, bones.leftHand.position);
                    float rightLength = Vector3.Distance(bones.rightUpperArm.position, bones.rightForearm.position)
                        + Vector3.Distance(bones.rightForearm.position, bones.rightHand.position);
                    float leftReach = Vector3.Distance(bones.leftUpperArm.position, ik.solver.leftArm.target.position);
                    float rightReach = Vector3.Distance(bones.rightUpperArm.position, ik.solver.rightArm.target.position);
                    UTXR.Core.Logger.LogApp($"[EffortlessIK Arm Calibration] Solved reach (m) | " +
                        $"left boneLength={leftLength:F4}, shoulderToTarget={leftReach:F4} | " +
                        $"right boneLength={rightLength:F4}, shoulderToTarget={rightReach:F4}");
                }
            }
            else
            {
                Debug.LogError("[EffortlessIK] Calibration failed. Check head tracker height, both hand trackers, and VRIK references.", this);
                onCalibrationFailed?.Invoke();
            }
            yield return new WaitForSeconds(2f);
            isCalibrating = false;
            onCalibrationSessionEnded?.Invoke();
        }

        private bool CalibrateWithArmReach(float maxLeftReach, float maxRightReach)
        {
            if (ik == null || controller_l_tracker == null || controller_r_tracker == null ||
                ik.references.leftHand == null || ik.references.rightHand == null ||
                !(maxLeftReach > 0f && maxRightReach > 0f) ||
                !float.IsFinite(maxLeftReach) || !float.IsFinite(maxRightReach) || !InstantCalibrate())
                return false;

            ik.enabled = false;
            AdjustArmLengths(maxLeftReach, maxRightReach);
            ik.solver.Initiate(ik.transform);
            ik.enabled = true;
            return InstantCalibrate();
        }

        private void AdjustArmLengths(float maxLeftReach, float maxRightReach)
        {
            float handOffsetWorld = 0.05f; 
            float scale = ik.references.root.localScale.y;
            if (scale <= 0.001f) scale = 1f;
            
            // Use the maximum reach of both arms to ensure symmetrical arm lengths
            float maxReach = Mathf.Max(maxLeftReach, maxRightReach);
            
            // Left Arm
            float leftShoulderDist = Vector3.Distance(ik.references.head.position, ik.references.leftUpperArm.position);
            float rawLeftArmLength = maxReach - leftShoulderDist - handOffsetWorld;
            float realLeftArmLength = Mathf.Clamp(rawLeftArmLength, 0.4f * scale, 1.0f * scale);
            
            float localLeftArmLength = realLeftArmLength / scale;
            Vector3 leftArmDir = new Vector3(-1f, -1f, 0f).normalized; 
            
            ik.references.leftForearm.localPosition = leftArmDir * (localLeftArmLength / 2f);
            ik.references.leftHand.localPosition = leftArmDir * (localLeftArmLength / 2f);
            
            // Right Arm
            float rightShoulderDist = Vector3.Distance(ik.references.head.position, ik.references.rightUpperArm.position);
            float rawRightArmLength = maxReach - rightShoulderDist - handOffsetWorld;
            float realRightArmLength = Mathf.Clamp(rawRightArmLength, 0.4f * scale, 1.0f * scale);
            
            float localRightArmLength = realRightArmLength / scale;
            Vector3 rightArmDir = new Vector3(1f, -1f, 0f).normalized;
            
            ik.references.rightForearm.localPosition = rightArmDir * (localRightArmLength / 2f);
            ik.references.rightHand.localPosition = rightArmDir * (localRightArmLength / 2f);

            UTXR.Core.Logger.LogApp($"[EffortlessIK Arm Calibration] Estimated arm length (m) | min={0.4f * scale:F4}, max={1.0f * scale:F4} | " +
                $"left raw={rawLeftArmLength:F4}, clamped={realLeftArmLength:F4} | " +
                $"right raw={rawRightArmLength:F4}, clamped={realRightArmLength:F4}");
        }

        private Transform GetActiveHeadTracker()
        {
            Transform activeHeadTracker = head_tracker;
            
            if (useNeckWornMode && head_tracker != null)
            {
                if (virtualNeckTracker == null)
                {
                    GameObject go = new GameObject("Virtual_Neck_Tracker");
                    virtualNeckTracker = go.transform;
                    virtualNeckTracker.parent = head_tracker;
                }
                virtualNeckTracker.localPosition = neckWornOffset;
                virtualNeckTracker.localRotation = Quaternion.identity;
                
                activeHeadTracker = virtualNeckTracker;
            }
            
            return activeHeadTracker;
        }

        private bool InstantCalibrate()
        {
            if (ik == null || !ik.solver.initiated || head_tracker == null || calibrationSettings == null)
                return false;
            
            Transform activeHeadTracker = GetActiveHeadTracker();
            
            VRIKCalibrator.CalibrationData data = VRIKCalibrator.Calibrate(
                ik, 
                calibrationSettings, 
                activeHeadTracker, 
                null, 
                controller_l_tracker, 
                controller_r_tracker, 
                null, 
                null
            );
            
            if (data == null)
            {
                Debug.LogError("[EffortlessIK] VRIK Instant Calibration failed.");
            }
            return data != null && data.scale > 0f && float.IsFinite(data.scale);
        }
    }
}

