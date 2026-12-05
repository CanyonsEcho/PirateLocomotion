using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;

namespace GorillaLocomotion
{
    public class Player : MonoBehaviour
    {
        public enum TurnMode
        {
            None,
            Snap,
            Smooth
        }

        private static Player _instance;

        public static Player Instance { get { return _instance; } }

        public SphereCollider headCollider;
        public CapsuleCollider bodyCollider;

        public Transform leftHandFollower;
        public Transform rightHandFollower;

        public Transform rightHandTransform;
        public Transform leftHandTransform;

        private Vector3 lastLeftHandPosition;
        private Vector3 lastRightHandPosition;
        private Vector3 prevRawLeftHandPosition;
        private Vector3 prevRawRightHandPosition;
        private Vector3 lastHeadPosition;
        private Vector3 lastLeftHitNormal = Vector3.up;
        private Vector3 lastRightHitNormal = Vector3.up;

        private Rigidbody playerRigidBody;

        public int velocityHistorySize = 8;
        public float velocityWindowSeconds = 0.05f;
        public float peakLaunchGraceTime = 0.045f;
        public float maxArmLength = 1.5f;
        public float unStickDistance = 1f;

        public float velocityLimit = 0.25f;
        public float maxJumpSpeed = 7.0f;
        public float jumpMultiplier = 1.2f;
        public float minimumRaycastDistance = 0.05f;
        public float defaultSlideFactor = 0.03f;
        public float defaultPrecision = 0.995f;
        public float handLiftReleaseSpeed = 0.08f;
        public float slideSlipThreshold = 0.05f;
        public float slideFrictionScale = 15f;

        public bool syncFixedTimestep = true;
        public float bodyColliderVerticalOffset = -0.24f;
        public float bodyColliderBackOffset = -0.06f;

        private Vector3[] velocityHistory;
        private float[] velocityDeltaTimes;
        private int velocityIndex;
        private Vector3 currentVelocity;
        private Vector3 denormalizedVelocityAverage;
        private Vector3 recentPeakVelocity;
        private float recentPeakTime = -1f;
        private Vector3 lastPosition;

        public Vector3 rightHandOffset;
        public Vector3 leftHandOffset;

        public LayerMask locomotionEnabledLayers = 1;

        public List<MaterialAudio> materialAudio = new List<MaterialAudio>();
        public AudioClip defaultHitSound;
        public AudioSource leftHandAudioSource;
        public AudioSource rightHandAudioSource;

        public float hapticAmplitude = 0.5f;
        public float hapticDuration = 0.1f;
        public float minImpactSpeed = 0.25f;
        public float maxImpactSpeed = 6f;
        public float minHitVolume = 0.2f;
        public float maxHitVolume = 1f;
        public float hitPitchVariance = 0.05f;

        public TurnMode turnMode = TurnMode.Snap;
        public float snapTurnAngle = 45f;
        public float smoothTurnSpeed = 120f;
        public float turnDeadzone = 0.5f;

        public bool wasLeftHandTouching;
        public bool wasRightHandTouching;

        public bool disableMovement = false;

        private bool snapTurnReady = true;
        private bool syncedToXRRefreshRate;
        private float nextRefreshRateCheckTime;
        private readonly List<XRDisplaySubsystem> displaySubsystems = new List<XRDisplaySubsystem>();

#if UNITY_6000_0_OR_NEWER
        private PhysicsMaterial runtimeFrictionlessMaterial;
#else
        private PhysicMaterial runtimeFrictionlessMaterial;
#endif

        private Vector3 PlayerVelocity
        {
            get
            {
#if UNITY_6000_0_OR_NEWER
                return playerRigidBody.linearVelocity;
#else
                return playerRigidBody.velocity;
#endif
            }
            set
            {
#if UNITY_6000_0_OR_NEWER
                playerRigidBody.linearVelocity = value;
#else
                playerRigidBody.velocity = value;
#endif
            }
        }

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(gameObject);
                return;
            }

            _instance = this;
            InitializeValues();
            if (ShouldSyncTimestep)
            {
                SyncFixedTimestep();
            }
        }

        // never retune global physics on a headless dedicated server (no XR display, shared simulation)
        private bool ShouldSyncTimestep
        {
            get
            {
#if UNITY_SERVER
                return false;
#else
                return syncFixedTimestep && !Application.isBatchMode;
#endif
            }
        }

        private void OnDestroy()
        {
            if (runtimeFrictionlessMaterial != null)
            {
                Destroy(runtimeFrictionlessMaterial);
            }
            if (_instance == this)
            {
                _instance = null;
            }
        }

        public void InitializeValues()
        {
            playerRigidBody = GetComponent<Rigidbody>();
            EnsureFrictionlessColliders();

            int bufferSize = Mathf.Max(32, velocityHistorySize);
            velocityHistory = new Vector3[bufferSize];
            velocityDeltaTimes = new float[bufferSize];
            velocityIndex = 0;
            denormalizedVelocityAverage = Vector3.zero;
            recentPeakVelocity = Vector3.zero;
            recentPeakTime = -1f;

            float scale = GetScale();
            SyncBodyCollider(scale);

            Vector3 initialLeft = leftHandTransform != null && headCollider != null ? CurrentLeftHandPosition(scale) : transform.position;
            Vector3 initialRight = rightHandTransform != null && headCollider != null ? CurrentRightHandPosition(scale) : transform.position;
            lastLeftHandPosition = leftHandFollower != null ? leftHandFollower.position : initialLeft;
            lastRightHandPosition = rightHandFollower != null ? rightHandFollower.position : initialRight;
            prevRawLeftHandPosition = initialLeft;
            prevRawRightHandPosition = initialRight;
            lastHeadPosition = headCollider != null ? headCollider.transform.position : transform.position;
            lastPosition = transform.position;
            lastLeftHitNormal = Vector3.up;
            lastRightHitNormal = Vector3.up;
        }

        private void EnsureFrictionlessColliders()
        {
            bool needHeadMat = headCollider != null && headCollider.sharedMaterial == null;
            bool needBodyMat = bodyCollider != null && bodyCollider.sharedMaterial == null;
            if (!needHeadMat && !needBodyMat) return;

            if (runtimeFrictionlessMaterial == null)
            {
#if UNITY_6000_0_OR_NEWER
                runtimeFrictionlessMaterial = new PhysicsMaterial("GorillaRuntimeFrictionless")
                {
                    dynamicFriction = 0f,
                    staticFriction = 0f,
                    bounciness = 0f,
                    frictionCombine = PhysicsMaterialCombine.Minimum,
                    bounceCombine = PhysicsMaterialCombine.Minimum
                };
#else
                runtimeFrictionlessMaterial = new PhysicMaterial("GorillaRuntimeFrictionless")
                {
                    dynamicFriction = 0f,
                    staticFriction = 0f,
                    bounciness = 0f,
                    frictionCombine = PhysicMaterialCombine.Minimum,
                    bounceCombine = PhysicMaterialCombine.Minimum
                };
#endif
            }

            if (needHeadMat) headCollider.sharedMaterial = runtimeFrictionlessMaterial;
            if (needBodyMat) bodyCollider.sharedMaterial = runtimeFrictionlessMaterial;
        }

        private void SyncFixedTimestep()
        {
            displaySubsystems.Clear();
#if UNITY_2020_2_OR_NEWER
            SubsystemManager.GetSubsystems(displaySubsystems);
#else
            SubsystemManager.GetInstances(displaySubsystems);
#endif
            for (int i = 0; i < displaySubsystems.Count; i++)
            {
                XRDisplaySubsystem display = displaySubsystems[i];
                if (display != null && display.running && display.TryGetDisplayRefreshRate(out float refreshRate))
                {
                    if (refreshRate >= 45f && refreshRate <= 240f)
                    {
                        Time.fixedDeltaTime = 1f / refreshRate;
                        syncedToXRRefreshRate = true;
                        return;
                    }
                }
            }

            // avoid unity's 50hz default when XR display has not reported a refresh rate yet
            if (Time.fixedDeltaTime > 1f / 72f)
            {
                Time.fixedDeltaTime = 1f / 90f;
            }
        }

        private float GetScale()
        {
            return Mathf.Max(0.01f, Mathf.Abs(transform.lossyScale.x));
        }

        private void SyncBodyCollider(float scale)
        {
            if (bodyCollider == null || headCollider == null) return;

            float headYaw = headCollider.transform.eulerAngles.y;
            Quaternion yawRotation = Quaternion.Euler(0f, headYaw, 0f);
            Vector3 worldOffset = yawRotation * new Vector3(0f, bodyColliderVerticalOffset * scale, bodyColliderBackOffset * scale);
            bodyCollider.transform.SetPositionAndRotation(headCollider.transform.position + worldOffset, yawRotation);
        }

        private Vector3 CurrentLeftHandPosition(float scale)
        {
            Vector3 target = PositionWithOffset(leftHandTransform, leftHandOffset * scale);
            Vector3 headPos = headCollider.transform.position;
            Vector3 delta = target - headPos;
            float scaledMaxArm = maxArmLength * scale;
            if (delta.sqrMagnitude < scaledMaxArm * scaledMaxArm)
            {
                return target;
            }
            return headPos + delta.normalized * scaledMaxArm;
        }

        private Vector3 CurrentRightHandPosition(float scale)
        {
            Vector3 target = PositionWithOffset(rightHandTransform, rightHandOffset * scale);
            Vector3 headPos = headCollider.transform.position;
            Vector3 delta = target - headPos;
            float scaledMaxArm = maxArmLength * scale;
            if (delta.sqrMagnitude < scaledMaxArm * scaledMaxArm)
            {
                return target;
            }
            return headPos + delta.normalized * scaledMaxArm;
        }

        private Vector3 PositionWithOffset(Transform transformToModify, Vector3 offsetVector)
        {
            return transformToModify.position + transformToModify.rotation * offsetVector;
        }

        private void Update()
        {
            if (ShouldSyncTimestep && !syncedToXRRefreshRate && Time.unscaledTime >= nextRefreshRateCheckTime)
            {
                nextRefreshRateCheckTime = Time.unscaledTime + 1f;
                SyncFixedTimestep();
            }

            HandleTurning(Time.deltaTime);
        }

        private void LateUpdate()
        {
            if (headCollider == null || leftHandTransform == null || rightHandTransform == null) return;

            float scale = GetScale();
            if (leftHandFollower != null)
            {
                if (!wasLeftHandTouching)
                {
                    leftHandFollower.position = CurrentLeftHandPosition(scale);
                }
                leftHandFollower.rotation = leftHandTransform.rotation;
            }

            if (rightHandFollower != null)
            {
                if (!wasRightHandTouching)
                {
                    rightHandFollower.position = CurrentRightHandPosition(scale);
                }
                rightHandFollower.rotation = rightHandTransform.rotation;
            }
        }

        private void HandleTurning(float dt)
        {
            if (turnMode == TurnMode.None || disableMovement) return;

            InputDevice rightDevice = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            if (!rightDevice.isValid || !rightDevice.TryGetFeatureValue(CommonUsages.primary2DAxis, out Vector2 axis))
            {
                return;
            }

            float absX = Mathf.Abs(axis.x);
            if (turnMode == TurnMode.Snap)
            {
                if (!snapTurnReady && absX < turnDeadzone * 0.5f)
                {
                    snapTurnReady = true;
                }
                else if (snapTurnReady && absX >= turnDeadzone)
                {
                    Turn(Mathf.Sign(axis.x) * snapTurnAngle);
                    snapTurnReady = false;
                }
            }
            else if (turnMode == TurnMode.Smooth && absX >= turnDeadzone)
            {
                float remapped = Mathf.InverseLerp(turnDeadzone, 1f, absX);
                Turn(Mathf.Sign(axis.x) * remapped * smoothTurnSpeed * dt);
            }
        }

        private void FixedUpdate()
        {
            float dt = Time.fixedDeltaTime;
            if (dt <= 0f || playerRigidBody == null || headCollider == null || leftHandTransform == null || rightHandTransform == null) return;

            float scale = GetScale();
            float raycastRadius = minimumRaycastDistance * scale;
            float scaledUnStick = unStickDistance * scale;

            bool leftEffectTriggered = false;
            bool rightEffectTriggered = false;
            bool leftHandColliding = false;
            bool rightHandColliding = false;
            Vector3 finalPosition;
            Vector3 rigidBodyMovement;
            Vector3 firstIterationLeftHand = Vector3.zero;
            Vector3 firstIterationRightHand = Vector3.zero;
            float leftSlip = 0.001f;
            float rightSlip = 0.001f;
            Vector3 leftNormal = lastLeftHitNormal;
            Vector3 rightNormal = lastRightHitNormal;
            RaycastHit hitInfo;

            SyncBodyCollider(scale);

            Vector3 currentLeftPos = CurrentLeftHandPosition(scale);
            Vector3 currentRightPos = CurrentRightHandPosition(scale);
            float leftImpactSpeed = (currentLeftPos - prevRawLeftHandPosition).magnitude / dt;
            float rightImpactSpeed = (currentRightPos - prevRawRightHandPosition).magnitude / dt;

            // pass 1: left hand
            if (EvaluateHandPass1(
                currentLeftPos,
                lastLeftHandPosition,
                wasLeftHandTouching,
                lastLeftHitNormal,
                raycastRadius,
                dt,
                scale,
                out firstIterationLeftHand,
                out leftSlip,
                out leftNormal,
                out RaycastHit hitInfoLeft))
            {
                leftHandColliding = true;
                if (!wasLeftHandTouching && !leftEffectTriggered)
                {
                    PlayCollisionEffects(hitInfoLeft, true, leftImpactSpeed);
                    leftEffectTriggered = true;
                }
            }

            // pass 1: right hand
            if (EvaluateHandPass1(
                currentRightPos,
                lastRightHandPosition,
                wasRightHandTouching,
                lastRightHitNormal,
                raycastRadius,
                dt,
                scale,
                out firstIterationRightHand,
                out rightSlip,
                out rightNormal,
                out RaycastHit hitInfoRight))
            {
                rightHandColliding = true;
                if (!wasRightHandTouching && !rightEffectTriggered)
                {
                    PlayCollisionEffects(hitInfoRight, false, rightImpactSpeed);
                    rightEffectTriggered = true;
                }
            }

            // retain tangential velocity on slippery surfaces; stop cleanly on grippy surfaces
            bool hadPass1Collision = leftHandColliding || rightHandColliding;
            float effectiveSlip = 0.001f;
            Vector3 retainedSlideVelocity = Vector3.zero;
            // disableMovement: hands still rest on surfaces, but they can't push, stop or slide the body
            if (hadPass1Collision && !disableMovement)
            {
                Vector3 contactNormal;
                if (leftHandColliding && rightHandColliding)
                {
                    effectiveSlip = Mathf.Min(leftSlip, rightSlip);
                    contactNormal = (leftNormal + rightNormal).sqrMagnitude > 1e-6f
                        ? (leftNormal + rightNormal).normalized
                        : leftNormal;
                }
                else if (leftHandColliding)
                {
                    effectiveSlip = leftSlip;
                    contactNormal = leftNormal;
                }
                else
                {
                    effectiveSlip = rightSlip;
                    contactNormal = rightNormal;
                }

                if (effectiveSlip > slideSlipThreshold)
                {
                    Vector3 rbVel = PlayerVelocity;
                    Vector3 tangentVel = Vector3.ProjectOnPlane(rbVel, contactNormal);
                    float grip = 1f - effectiveSlip;
                    retainedSlideVelocity = tangentVel * Mathf.Exp(-grip * slideFrictionScale * dt);
                    float outwardNormalSpeed = Mathf.Max(0f, Vector3.Dot(rbVel, contactNormal));
                    PlayerVelocity = retainedSlideVelocity + contactNormal * outwardNormalSpeed;
                }
                else
                {
                    PlayerVelocity = Vector3.zero;
                }
            }

            // average only when both hands collide on this step so alternating running stays full strength
            if (leftHandColliding && rightHandColliding)
            {
                rigidBodyMovement = (firstIterationLeftHand + firstIterationRightHand) * 0.5f;
            }
            else
            {
                rigidBodyMovement = firstIterationLeftHand + firstIterationRightHand;
            }

            if (disableMovement)
            {
                rigidBodyMovement = Vector3.zero;
            }

            // check valid head movement
            float headRadius = headCollider.radius * scale;
            Vector3 headDelta = headCollider.transform.position + rigidBodyMovement - lastHeadPosition;
            if (IterativeCollisionSphereCast(lastHeadPosition, headRadius, headDelta, defaultPrecision, out finalPosition, false, out _))
            {
                rigidBodyMovement = finalPosition - headCollider.transform.position;
                Vector3 verifyDelta = headCollider.transform.position - lastHeadPosition + rigidBodyMovement;
                if (Physics.Raycast(lastHeadPosition, verifyDelta, out hitInfo, verifyDelta.magnitude + headRadius * defaultPrecision * 0.999f, locomotionEnabledLayers.value))
                {
                    rigidBodyMovement = lastHeadPosition - headCollider.transform.position;
                }
            }

            if (rigidBodyMovement != Vector3.zero)
            {
                transform.position += rigidBodyMovement;
            }

            SyncBodyCollider(scale);
            lastHeadPosition = headCollider.transform.position;

            bool singleHandFinal = !(leftHandColliding && rightHandColliding);

            // pass 2: final left hand position
            Vector3 postMoveLeftPos = CurrentLeftHandPosition(scale);
            Vector3 leftFinalDelta = postMoveLeftPos - lastLeftHandPosition;
            if (IterativeCollisionSphereCast(lastLeftHandPosition, raycastRadius, leftFinalDelta, defaultPrecision, out finalPosition, singleHandFinal, out RaycastHit hitInfoLeftFinal))
            {
                lastLeftHandPosition = finalPosition;
                if (hitInfoLeftFinal.normal.sqrMagnitude > 1e-6f)
                {
                    leftNormal = hitInfoLeftFinal.normal.normalized;
                }
                if (!leftHandColliding)
                {
                    leftSlip = GetSlipFromHit(hitInfoLeftFinal, singleHandFinal);
                }
                leftHandColliding = true;
                if (!wasLeftHandTouching && !leftEffectTriggered)
                {
                    PlayCollisionEffects(hitInfoLeftFinal, true, leftImpactSpeed);
                    leftEffectTriggered = true;
                }
            }
            else
            {
                lastLeftHandPosition = postMoveLeftPos;
            }

            // pass 2: final right hand position
            Vector3 postMoveRightPos = CurrentRightHandPosition(scale);
            Vector3 rightFinalDelta = postMoveRightPos - lastRightHandPosition;
            if (IterativeCollisionSphereCast(lastRightHandPosition, raycastRadius, rightFinalDelta, defaultPrecision, out finalPosition, singleHandFinal, out RaycastHit hitInfoRightFinal))
            {
                lastRightHandPosition = finalPosition;
                if (hitInfoRightFinal.normal.sqrMagnitude > 1e-6f)
                {
                    rightNormal = hitInfoRightFinal.normal.normalized;
                }
                if (!rightHandColliding)
                {
                    rightSlip = GetSlipFromHit(hitInfoRightFinal, singleHandFinal);
                }
                rightHandColliding = true;
                if (!wasRightHandTouching && !rightEffectTriggered)
                {
                    PlayCollisionEffects(hitInfoRightFinal, false, rightImpactSpeed);
                    rightEffectTriggered = true;
                }
            }
            else
            {
                lastRightHandPosition = postMoveRightPos;
            }

            // recompute effective slip if a hand first collided during pass 2
            if (leftHandColliding || rightHandColliding)
            {
                effectiveSlip = leftHandColliding && rightHandColliding
                    ? Mathf.Min(leftSlip, rightSlip)
                    : (leftHandColliding ? leftSlip : rightSlip);

                if (!hadPass1Collision && effectiveSlip > slideSlipThreshold)
                {
                    Vector3 pass2Normal = leftHandColliding && rightHandColliding
                        ? ((leftNormal + rightNormal).sqrMagnitude > 1e-6f ? (leftNormal + rightNormal).normalized : leftNormal)
                        : (leftHandColliding ? leftNormal : rightNormal);
                    Vector3 tangentVel = Vector3.ProjectOnPlane(PlayerVelocity, pass2Normal);
                    retainedSlideVelocity = tangentVel * Mathf.Exp(-(1f - effectiveSlip) * slideFrictionScale * dt);
                }
            }

            StoreVelocities(dt);
            ApplyLaunchVelocity(leftHandColliding, rightHandColliding, leftNormal, rightNormal, effectiveSlip, retainedSlideVelocity, scale);

            // unstick left hand if trapped behind geometry
            if (leftHandColliding && (postMoveLeftPos - lastLeftHandPosition).magnitude > scaledUnStick)
            {
                Vector3 headToHand = postMoveLeftPos - headCollider.transform.position;
                float checkDist = headToHand.magnitude - raycastRadius;
                if (checkDist <= 0f || !Physics.SphereCast(headCollider.transform.position, raycastRadius * defaultPrecision, headToHand, out hitInfo, checkDist, locomotionEnabledLayers.value))
                {
                    lastLeftHandPosition = postMoveLeftPos;
                    leftHandColliding = false;
                }
            }

            // unstick right hand if trapped behind geometry
            if (rightHandColliding && (postMoveRightPos - lastRightHandPosition).magnitude > scaledUnStick)
            {
                Vector3 headToHand = postMoveRightPos - headCollider.transform.position;
                float checkDist = headToHand.magnitude - raycastRadius;
                if (checkDist <= 0f || !Physics.SphereCast(headCollider.transform.position, raycastRadius * defaultPrecision, headToHand, out hitInfo, checkDist, locomotionEnabledLayers.value))
                {
                    lastRightHandPosition = postMoveRightPos;
                    rightHandColliding = false;
                }
            }

            if (leftHandFollower != null)
            {
                leftHandFollower.SetPositionAndRotation(lastLeftHandPosition, leftHandTransform.rotation);
            }
            if (rightHandFollower != null)
            {
                rightHandFollower.SetPositionAndRotation(lastRightHandPosition, rightHandTransform.rotation);
            }

            prevRawLeftHandPosition = postMoveLeftPos;
            prevRawRightHandPosition = postMoveRightPos;
            lastLeftHitNormal = leftNormal;
            lastRightHitNormal = rightNormal;
            wasLeftHandTouching = leftHandColliding;
            wasRightHandTouching = rightHandColliding;
        }

        private bool EvaluateHandPass1(
            Vector3 currentHandPos,
            Vector3 lastHandPos,
            bool wasTouching,
            Vector3 prevNormal,
            float raycastRadius,
            float dt,
            float scale,
            out Vector3 firstIterationMove,
            out float slip,
            out Vector3 hitNormal,
            out RaycastHit hitInfo)
        {
            firstIterationMove = Vector3.zero;
            slip = 0.001f;
            hitNormal = prevNormal;
            hitInfo = default;

            Vector3 handDelta = currentHandPos - lastHandPos;
            float releaseThreshold = handLiftReleaseSpeed * scale * dt;
            bool liftingAway = wasTouching && Vector3.Dot(handDelta, prevNormal) > releaseThreshold;

            // only keep a 1g contact probe while moving into or along a surface, never while lifting off
            Vector3 distanceTraveled = liftingAway ? handDelta : handDelta + Physics.gravity * (dt * dt);

            if (!IterativeCollisionSphereCast(lastHandPos, raycastRadius, distanceTraveled, defaultPrecision, out Vector3 finalPosition, true, out hitInfo))
            {
                return false;
            }

            hitNormal = hitInfo.normal.sqrMagnitude > 1e-6f ? hitInfo.normal.normalized : prevNormal;
            if (wasTouching && Vector3.Dot(handDelta, hitNormal) > releaseThreshold)
            {
                return false;
            }

            slip = GetSlipFromHit(hitInfo, true);

            // keep normal push 100% solid and never pull the body back into the surface; scale only tangential grip by slip
            Vector3 rawOffset = wasTouching ? (lastHandPos - currentHandPos) : (finalPosition - currentHandPos);
            float normalDot = Vector3.Dot(rawOffset, hitNormal);
            Vector3 normalPush = normalDot > 0f ? hitNormal * normalDot : Vector3.zero;
            Vector3 tangentPush = Vector3.ProjectOnPlane(rawOffset, hitNormal) * (1f - slip);
            firstIterationMove = normalPush + tangentPush;

            return true;
        }

        private float GetSlipFromHit(RaycastHit hit, bool singleHand)
        {
            Surface surf = hit.collider != null ? hit.collider.GetComponent<Surface>() : null;
            float slip = surf != null ? surf.slipPercentage : (!singleHand ? defaultSlideFactor : 0.001f);
            return Mathf.Clamp01(slip);
        }

        private void ApplyLaunchVelocity(bool leftHandColliding, bool rightHandColliding, Vector3 leftNormal, Vector3 rightNormal, float effectiveSlip, Vector3 retainedSlideVelocity, float scale)
        {
            bool anyHandColliding = leftHandColliding || rightHandColliding;
            bool wasAnyHandTouching = wasLeftHandTouching || wasRightHandTouching;
            bool justReleased = !anyHandColliding && wasAnyHandTouching;
            float now = Time.fixedTime;

            // strip inward velocity before tracking peaks so landing from a fall never slams into the surface
            Vector3 outwardAverage = denormalizedVelocityAverage;
            if (leftHandColliding)
            {
                float inwardLeft = Vector3.Dot(outwardAverage, leftNormal);
                if (inwardLeft < 0f) outwardAverage -= leftNormal * inwardLeft;
            }
            if (rightHandColliding)
            {
                float inwardRight = Vector3.Dot(outwardAverage, rightNormal);
                if (inwardRight < 0f) outwardAverage -= rightNormal * inwardRight;
            }

            if (anyHandColliding)
            {
                if (now - recentPeakTime > peakLaunchGraceTime ||
                    Vector3.Dot(outwardAverage, recentPeakVelocity) < 0f)
                {
                    recentPeakVelocity = Vector3.zero;
                }

                if (outwardAverage.sqrMagnitude >= recentPeakVelocity.sqrMagnitude)
                {
                    recentPeakVelocity = outwardAverage;
                    recentPeakTime = now;
                }
            }

            if ((anyHandColliding || justReleased) && !disableMovement)
            {
                Vector3 launchSource = outwardAverage;
                if (now - recentPeakTime <= peakLaunchGraceTime &&
                    recentPeakVelocity.sqrMagnitude > launchSource.sqrMagnitude &&
                    Vector3.Dot(currentVelocity, recentPeakVelocity) >= -0.25f)
                {
                    launchSource = recentPeakVelocity;
                }

                if (leftHandColliding)
                {
                    float inwardLeft = Vector3.Dot(launchSource, leftNormal);
                    if (inwardLeft < 0f) launchSource -= leftNormal * inwardLeft;
                }
                if (rightHandColliding)
                {
                    float inwardRight = Vector3.Dot(launchSource, rightNormal);
                    if (inwardRight < 0f) launchSource -= rightNormal * inwardRight;
                }

                float scaledVelocityLimit = velocityLimit * scale;
                float scaledMaxJumpSpeed = maxJumpSpeed * scale;
                float sourceSpeed = launchSource.magnitude;

                if (sourceSpeed > scaledVelocityLimit * 0.5f)
                {
                    float ramp = scaledVelocityLimit > 0f
                        ? Mathf.InverseLerp(scaledVelocityLimit * 0.5f, scaledVelocityLimit, sourceSpeed)
                        : 1f;
                    float effectiveMultiplier = Mathf.Lerp(0f, jumpMultiplier, ramp);
                    Vector3 launchVelocity = launchSource * effectiveMultiplier;

                    if (launchVelocity.magnitude > scaledMaxJumpSpeed)
                    {
                        launchVelocity = launchVelocity.normalized * scaledMaxJumpSpeed;
                    }

                    if (effectiveSlip > slideSlipThreshold)
                    {
                        Vector3 combined = retainedSlideVelocity + launchVelocity * (1f - effectiveSlip);
                        float maxAllowed = Mathf.Max(scaledMaxJumpSpeed, retainedSlideVelocity.magnitude);
                        if (combined.magnitude > maxAllowed)
                        {
                            combined = combined.normalized * maxAllowed;
                        }
                        PlayerVelocity = combined;
                    }
                    else if (!justReleased || launchVelocity.sqrMagnitude > PlayerVelocity.sqrMagnitude)
                    {
                        PlayerVelocity = launchVelocity;
                    }
                }
            }

            if (!anyHandColliding)
            {
                recentPeakVelocity = Vector3.zero;
            }
        }

        private bool IterativeCollisionSphereCast(Vector3 startPosition, float sphereRadius, Vector3 movementVector, float precision, out Vector3 endPosition, bool singleHand, out RaycastHit outHit)
        {
            RaycastHit hitInfo;
            if (CollisionsSphereCast(startPosition, sphereRadius * precision, movementVector, precision, out endPosition, out hitInfo))
            {
                Vector3 firstPosition = endPosition;
                RaycastHit firstHit = hitInfo;
                float slipPercentage = GetSlipFromHit(firstHit, singleHand);
                Vector3 movementToProjectedAboveCollisionPlane = Vector3.ProjectOnPlane(startPosition + movementVector - firstPosition, firstHit.normal) * slipPercentage;

                if (CollisionsSphereCast(endPosition, sphereRadius, movementToProjectedAboveCollisionPlane, precision * precision, out endPosition, out hitInfo))
                {
                    outHit = hitInfo;
                    return true;
                }
                else if (CollisionsSphereCast(movementToProjectedAboveCollisionPlane + firstPosition, sphereRadius, startPosition + movementVector - (movementToProjectedAboveCollisionPlane + firstPosition), precision * precision * precision, out endPosition, out hitInfo))
                {
                    outHit = hitInfo;
                    return true;
                }
                else
                {
                    endPosition = firstPosition;
                    outHit = firstHit;
                    return true;
                }
            }
            else if (CollisionsSphereCast(startPosition, sphereRadius * precision * 0.66f, movementVector.normalized * (movementVector.magnitude + sphereRadius * precision * 0.34f), precision * 0.66f, out endPosition, out hitInfo))
            {
                endPosition = startPosition;
                outHit = hitInfo;
                return true;
            }
            else
            {
                endPosition = Vector3.zero;
                outHit = default;
                return false;
            }
        }

        private bool CollisionsSphereCast(Vector3 startPosition, float sphereRadius, Vector3 movementVector, float precision, out Vector3 finalPosition, out RaycastHit hitInfo)
        {
            RaycastHit innerHit;
            if (Physics.SphereCast(startPosition, sphereRadius * precision, movementVector, out hitInfo, movementVector.magnitude + sphereRadius * (1f - precision), locomotionEnabledLayers.value))
            {
                finalPosition = hitInfo.point + hitInfo.normal * sphereRadius;

                Vector3 toFinal = finalPosition - startPosition;
                if (Physics.SphereCast(startPosition, sphereRadius * precision * precision, toFinal, out innerHit, toFinal.magnitude + sphereRadius * (1f - precision * precision), locomotionEnabledLayers.value))
                {
                    finalPosition = startPosition + toFinal.normalized * Mathf.Max(0f, hitInfo.distance - sphereRadius * (1f - precision * precision));
                    hitInfo = innerHit;
                }
                else if (Physics.Raycast(startPosition, toFinal, out innerHit, toFinal.magnitude + sphereRadius * precision * precision * 0.999f, locomotionEnabledLayers.value))
                {
                    finalPosition = startPosition;
                    hitInfo = innerHit;
                    return true;
                }
                return true;
            }
            else if (Physics.Raycast(startPosition, movementVector, out hitInfo, movementVector.magnitude + sphereRadius * precision * 0.999f, locomotionEnabledLayers.value))
            {
                finalPosition = startPosition;
                return true;
            }
            else
            {
                finalPosition = Vector3.zero;
                return false;
            }
        }

        public bool IsHandTouching(bool forLeftHand)
        {
            return forLeftHand ? wasLeftHandTouching : wasRightHandTouching;
        }

        public void Turn(float degrees)
        {
            if (Mathf.Approximately(degrees, 0f)) return;

            Vector3 pivot = headCollider != null ? headCollider.transform.position : transform.position;
            Quaternion rot = Quaternion.Euler(0f, degrees, 0f);

            transform.RotateAround(pivot, Vector3.up, degrees);

            denormalizedVelocityAverage = rot * denormalizedVelocityAverage;
            recentPeakVelocity = rot * recentPeakVelocity;
            if (playerRigidBody != null)
            {
                PlayerVelocity = rot * PlayerVelocity;
            }

            if (velocityHistory != null)
            {
                for (int i = 0; i < velocityHistory.Length; i++)
                {
                    velocityHistory[i] = rot * velocityHistory[i];
                }
            }

            lastLeftHandPosition = pivot + rot * (lastLeftHandPosition - pivot);
            lastRightHandPosition = pivot + rot * (lastRightHandPosition - pivot);
            prevRawLeftHandPosition = pivot + rot * (prevRawLeftHandPosition - pivot);
            prevRawRightHandPosition = pivot + rot * (prevRawRightHandPosition - pivot);
            lastHeadPosition = headCollider != null ? headCollider.transform.position : transform.position;
            lastPosition = transform.position;
            lastLeftHitNormal = rot * lastLeftHitNormal;
            lastRightHitNormal = rot * lastRightHitNormal;

            SyncBodyCollider(GetScale());
        }

        private void StoreVelocities(float dt)
        {
            if (velocityHistory == null || velocityHistory.Length == 0) return;

            velocityIndex = (velocityIndex + 1) % velocityHistory.Length;
            currentVelocity = (transform.position - lastPosition) / dt;
            velocityHistory[velocityIndex] = currentVelocity;
            velocityDeltaTimes[velocityIndex] = dt;
            lastPosition = transform.position;

            float targetWindow = Mathf.Max(dt, velocityWindowSeconds);
            float elapsed = 0f;
            Vector3 weightedSum = Vector3.zero;
            float totalWeight = 0f;

            for (int i = 0; i < velocityHistory.Length; i++)
            {
                int idx = (velocityIndex - i + velocityHistory.Length) % velocityHistory.Length;
                float sampleDt = velocityDeltaTimes[idx];
                if (sampleDt <= 0f) break;

                float remaining = targetWindow - elapsed;
                if (remaining <= 0f) break;

                float usedDt = Mathf.Min(sampleDt, remaining);
                float ageRatio = (elapsed + usedDt * 0.5f) / targetWindow;
                float weight = usedDt * Mathf.Lerp(1f, 0.35f, ageRatio);

                weightedSum += velocityHistory[idx] * weight;
                totalWeight += weight;
                elapsed += sampleDt;
            }

            denormalizedVelocityAverage = totalWeight > 0f ? weightedSum / totalWeight : Vector3.zero;
        }

        private string GetMaterialNameFromHit(RaycastHit hit)
        {
            if (hit.collider == null) return string.Empty;

            Surface surf = hit.collider.GetComponent<Surface>();
            if (surf != null && !string.IsNullOrEmpty(surf.materialName)) return surf.materialName;

            MeshFilter mf = hit.collider.GetComponent<MeshFilter>();
            Renderer rend = hit.collider.GetComponent<Renderer>();
            if (mf != null && rend != null && mf.sharedMesh != null)
            {
                Mesh mesh = mf.sharedMesh;
                int triangleIndex = hit.triangleIndex;
                if (triangleIndex >= 0)
                {
                    int triCountSum = 0;
                    int subMeshCount = mesh.subMeshCount;
                    for (int i = 0; i < subMeshCount; i++)
                    {
                        int triCount = (int)(mesh.GetIndexCount(i) / 3);
                        if (triangleIndex < triCountSum + triCount)
                        {
                            Material[] mats = rend.sharedMaterials;
                            if (i < mats.Length && mats[i] != null)
                            {
                                return mats[i].name;
                            }
                            break;
                        }
                        triCountSum += triCount;
                    }
                }
            }

            if (hit.collider.sharedMaterial != null) return hit.collider.sharedMaterial.name;

            return hit.collider.gameObject.tag;
        }

        private void PlayCollisionEffects(RaycastHit hit, bool leftHand, float impactSpeed)
        {
            AudioSource collisionAudioSource = leftHand ? leftHandAudioSource : rightHandAudioSource;
            string matName = GetMaterialNameFromHit(hit);
            MaterialAudio exactMatch = null;
            MaterialAudio wildcardMatch = null;

            for (int i = 0; i < materialAudio.Count; i++)
            {
                MaterialAudio m = materialAudio[i];
                if (m == null) continue;
                if (string.IsNullOrEmpty(m.materialName))
                {
                    if (wildcardMatch == null) wildcardMatch = m;
                }
                else if (m.materialName == matName)
                {
                    exactMatch = m;
                    break;
                }
            }

            MaterialAudio found = exactMatch ?? wildcardMatch;
            float impactFactor = Mathf.InverseLerp(minImpactSpeed, maxImpactSpeed, impactSpeed);
            float volume = Mathf.Lerp(minHitVolume, maxHitVolume, impactFactor);

            if (collisionAudioSource == null)
            {
                // explicit Unity null checks: '??' skips Unity's overloaded null and can return a destroyed/fake-null component
                collisionAudioSource = GetComponent<AudioSource>();
                if (collisionAudioSource == null)
                {
                    collisionAudioSource = gameObject.AddComponent<AudioSource>();
                }

                if (leftHand) leftHandAudioSource = collisionAudioSource;
                else rightHandAudioSource = collisionAudioSource;
            }

            AudioClip clipToPlay = found != null && found.audioClip != null ? found.audioClip : defaultHitSound;
            if (clipToPlay != null)
            {
                collisionAudioSource.pitch = 1f + Random.Range(-hitPitchVariance, hitPitchVariance);
                collisionAudioSource.PlayOneShot(clipToPlay, volume);
            }

            if (impactSpeed >= minImpactSpeed * 0.5f)
            {
                float scaledAmplitude = Mathf.Lerp(hapticAmplitude * 0.2f, hapticAmplitude, impactFactor);
                TriggerHaptic(leftHand, scaledAmplitude);
            }
        }

        private void TriggerHaptic(bool left, float amplitude)
        {
            XRNode node = left ? XRNode.LeftHand : XRNode.RightHand;
            InputDevice device = InputDevices.GetDeviceAtXRNode(node);
            if (device.isValid && amplitude > 0f &&
                device.TryGetHapticCapabilities(out HapticCapabilities capabilities) &&
                capabilities.supportsImpulse)
            {
                device.SendHapticImpulse(0u, Mathf.Clamp01(amplitude), hapticDuration);
            }
        }
    }

    [System.Serializable]
    public class MaterialAudio
    {
        public string materialName;
        public AudioClip audioClip;
    }
}
