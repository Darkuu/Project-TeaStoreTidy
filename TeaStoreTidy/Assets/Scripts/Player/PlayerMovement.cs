using UnityEngine;
using UnityEngine.InputSystem;

[DisallowMultipleComponent]
[RequireComponent(typeof(CharacterController))]
[RequireComponent(typeof(SprintController))]
public sealed class FirstPersonController : MonoBehaviour
{
    [Header("Input")]
    [SerializeField] private InputActionAsset inputActions;

    [Header("References")]
    [SerializeField] private Transform cameraTransform;

    [Tooltip("Optional. Used only for sprint FOV.")]
    [SerializeField] private Camera viewCamera;

    [Header("Movement")]
    [SerializeField, Min(0f)] private float moveSpeed = 4.5f;
    [SerializeField, Min(0f)] private float moveAcceleration = 22f;
    [SerializeField, Min(0f)] private float moveDeceleration = 28f;

    [Tooltip("Acceleration when reversing the current movement direction.")]
    [SerializeField, Min(0f)]
    private float directionChangeAcceleration = 35f;

    [SerializeField, Range(0f, 1f)] private float airControl = 0.5f;

    [SerializeField] private float gravity = -20f;
    [SerializeField, Min(1f)] private float terminalFallSpeed = 45f;

    [Tooltip("Small downward velocity used to maintain ground contact.")]
    [SerializeField, Min(0f)] private float groundedDownSpeed = 2f;

    [Header("Sprint Transition")]
    [SerializeField, Min(0.01f)] private float sprintBlendTime = 0.18f;

    [Header("Grounding")]
    [SerializeField] private bool enableGroundSnap = true;

    [Tooltip("Solid ground layers. Exclude Player where possible.")]
    [SerializeField] private LayerMask groundLayers = ~0;

    [Tooltip("Maximum short downward correction on stairs and slopes.")]
    [SerializeField, Range(0.01f, 0.5f)]
    private float groundSnapDistance = 0.22f;

    [Tooltip("Small extra distance to establish controller contact.")]
    [SerializeField, Range(0.001f, 0.05f)]
    private float groundSnapPadding = 0.015f;

    [Header("Look")]
    [Tooltip("Degrees per unit of mouse delta. Not multiplied by deltaTime.")]
    [SerializeField, Min(0f)] private float mouseSensitivity = 0.1f;

    [Tooltip("Degrees per second at full gamepad stick deflection.")]
    [SerializeField, Min(0f)] private float gamepadLookSpeed = 150f;

    [SerializeField] private bool invertLookY;

    [SerializeField, Range(1f, 89f)] private float maxLookAngle = 85f;

    [Header("Sprint FOV")]
    [SerializeField] private bool enableSprintFov = true;

    [SerializeField, Range(0f, 15f)] private float sprintFovIncrease = 4f;

    [SerializeField, Min(0.01f)] private float sprintFovBlendTime = 0.2f;

    [Header("Movement Audio")]
    [Tooltip("Optional dedicated AudioSource. Use Spatial Blend 0.")]
    [SerializeField] private AudioSource movementAudioSource;

    [SerializeField] private AudioClip[] footstepClips;
    [SerializeField] private AudioClip landingClip;

    [Tooltip("Horizontal distance travelled between footsteps.")]
    [SerializeField, Min(0.1f)] private float footstepDistance = 1.7f;

    [Tooltip("Minimum actual movement speed that can produce footsteps.")]
    [SerializeField, Min(0f)] private float minimumFootstepSpeed = 0.3f;

    [SerializeField, Range(0f, 1f)] private float footstepVolume = 0.45f;
    [SerializeField, Range(0f, 1f)] private float landingVolume = 0.55f;

    [Tooltip("Downward speed needed before a landing sound is played.")]
    [SerializeField, Min(0f)] private float minimumLandingSpeed = 4f;

    [Header("Safety")]
    [Tooltip("External position changes above this distance reset momentum.")]
    [SerializeField, Min(0.1f)] private float teleportResetDistance = 1.5f;

    private readonly RaycastHit[] groundHits = new RaycastHit[16];

    // Wall normals are collected during CharacterController.Move().
    private readonly Vector3[] wallNormals = new Vector3[8];
    private int wallNormalCount;

    private CharacterController controller;
    private SprintController sprintController;

    private InputAction moveAction;
    private InputAction lookAction;
    private InputAction sprintAction;

    private bool initialized;
    private bool powersMenuOpen;
    private bool collectingWallContacts;
    private bool grounded;
    private bool sprinting;

    private Vector3 horizontalVelocity;
    private Vector3 actualVelocity;
    private float verticalVelocity;
    private float cameraPitch;

    private float blendedSprintBonus;
    private float sprintBonusVelocity;

    private float baseFieldOfView;
    private float fovOffset;
    private float fovOffsetVelocity;
    private bool hasFovBaseline;

    private Vector3 previousFramePosition;
    private float footstepTravel;
    private int lastFootstepIndex = -1;

    public Transform CameraTransform => cameraTransform;
    public bool PowersMenuOpen => powersMenuOpen;
    public InputActionAsset InputActions => inputActions;

    public Vector3 Velocity => actualVelocity;
    public bool IsGrounded => grounded;
    public bool IsSprinting => sprinting;

    public float HorizontalSpeed =>
        new Vector2(actualVelocity.x, actualVelocity.z).magnitude;
    
    

    private void Awake()
    {
        controller = GetComponent<CharacterController>();
        sprintController = GetComponent<SprintController>();

        if (cameraTransform == null || inputActions == null)
        {
            Debug.LogError(
                "Assign the Camera Transform and Input Actions asset.",
                this);

            enabled = false;
            return;
        }

        // Retained for compatibility with your existing project.
        // Ideally, apply bindings once in a central input initializer.
        InputBindingPersistence.Apply(inputActions);

        InputActionMap playerMap =
            inputActions.FindActionMap("Player", false);

        moveAction = playerMap?.FindAction("Move", false);
        lookAction = playerMap?.FindAction("Look", false);
        sprintAction = playerMap?.FindAction("Sprint", false);

        if (moveAction == null || lookAction == null)
        {
            Debug.LogError(
                "Input actions must contain Player/Move and Player/Look.",
                this);

            enabled = false;
            return;
        }

        if (sprintAction == null)
        {
            Debug.LogWarning(
                "Player/Sprint was not found. Sprinting is unavailable.",
                this);
        }

        if (viewCamera == null)
            viewCamera = cameraTransform.GetComponentInChildren<Camera>();

        if (viewCamera != null)
        {
            baseFieldOfView = viewCamera.fieldOfView;
            hasFovBaseline = true;
        }

        if (movementAudioSource != null)
        {
            movementAudioSource.playOnAwake = false;
            movementAudioSource.spatialBlend = 0f;
        }

        RestoreCameraRotation(cameraTransform.localRotation);

        previousFramePosition = transform.position;
        initialized = true;
    }

    private void OnEnable()
    {
        if (!initialized)
            return;

        moveAction.Enable();
        lookAction.Enable();
        sprintAction?.Enable();

        ResetMovement();
        SetPowersMenuOpen(powersMenuOpen);
    }

    private void OnDisable()
    {
        moveAction?.Disable();
        lookAction?.Disable();
        sprintAction?.Disable();

        ResetMovement();

        if (sprintController != null)
            sprintController.SetPaused(true);

        ResetFov();
    }
    private void OnValidate()
    {
        gravity = Mathf.Min(gravity, -0.01f);
    }
    

    private void OnApplicationFocus(bool hasFocus)
    {
        if (!initialized)
            return;

        if (!hasFocus)
        {
            ResetMovement();
            sprintController.SetPaused(true);

            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        // On focus return, clicking the game reacquires the cursor.
    }

    private void Update()
    {
        if (!initialized)
            return;

        bool simulationAllowed =
            !powersMenuOpen &&
            Time.timeScale > 0f &&
            Application.isFocused &&
            controller.enabled;

        if (!simulationAllowed)
        {
            sprintController.SetPaused(true);
            actualVelocity = Vector3.zero;
            sprinting = false;
            previousFramePosition = transform.position;
            return;
        }

        if (Mouse.current != null &&
            Mouse.current.leftButton.wasPressedThisFrame)
        {
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }

        // This project uses cursor lock as gameplay-input ownership.
        if (Cursor.lockState != CursorLockMode.Locked)
        {
            sprintController.SetPaused(true);
            ResetMovement();
            UpdateSprintFov(Time.deltaTime);
            return;
        }

        sprintController.SetPaused(false);

        Vector3 externalMovement =
            transform.position - previousFramePosition;

        if (externalMovement.sqrMagnitude >
            teleportResetDistance * teleportResetDistance)
        {
            ResetMovement();
        }

        Look();
        Move(Time.deltaTime);
        UpdateSprintFov(Time.deltaTime);

        previousFramePosition = transform.position;
    }

    public void SetPowersMenuOpen(bool isOpen)
    {
        powersMenuOpen = isOpen;

        if (isOpen)
        {
            horizontalVelocity = Vector3.zero;
            actualVelocity = Vector3.zero;
            blendedSprintBonus = 0f;
            sprintBonusVelocity = 0f;
            sprinting = false;
            footstepTravel = 0f;
        }

        if (sprintController != null)
        {
            sprintController.SetPaused(
                isOpen ||
                !isActiveAndEnabled ||
                !Application.isFocused ||
                Time.timeScale <= 0f);
        }

        Cursor.lockState = isOpen
            ? CursorLockMode.None
            : CursorLockMode.Locked;

        Cursor.visible = isOpen;
    }

    // Compatibility with existing upgrade code.
    public void SetSprintUpgrades(
        float extraStamina,
        float extraRecharge,
        float extraSpeed)
    {
        if (sprintController == null)
            sprintController = GetComponent<SprintController>();

        sprintController.SetSprintUpgrades(
            extraStamina,
            extraRecharge,
            extraSpeed);
    }

    private void Look()
    {
        Vector2 lookInput = lookAction.ReadValue<Vector2>();

        // Mouse delta is displacement; stick input is a turning rate.
        bool usingGamepad =
            lookAction.activeControl != null &&
            lookAction.activeControl.device is Gamepad;

        float sensitivity = usingGamepad
            ? gamepadLookSpeed * Time.deltaTime
            : mouseSensitivity;

        lookInput *= sensitivity;

        transform.Rotate(
            Vector3.up,
            lookInput.x,
            Space.World);

        float verticalLook = invertLookY
            ? -lookInput.y
            : lookInput.y;

        cameraPitch = Mathf.Clamp(
            cameraPitch - verticalLook,
            -maxLookAngle,
            maxLookAngle);

        cameraTransform.localRotation =
            Quaternion.Euler(cameraPitch, 0f, 0f);
    }

    public void RestoreCameraRotation(Quaternion localRotation)
    {
        cameraPitch = Mathf.Clamp(
            Mathf.DeltaAngle(0f, localRotation.eulerAngles.x),
            -maxLookAngle,
            maxLookAngle);

        if (cameraTransform != null)
        {
            cameraTransform.localRotation =
                Quaternion.Euler(cameraPitch, 0f, 0f);
        }
    }

    private void Move(float deltaTime)
    {
        if (deltaTime <= 0f)
            return;

        bool wasGrounded = grounded || controller.isGrounded;

        Vector2 input = Vector2.ClampMagnitude(
            moveAction.ReadValue<Vector2>(),
            1f);

        // Use input processors for the main stick deadzone.
        // This tiny threshold only rejects numerical noise.
        bool hasInput = input.sqrMagnitude > 0.0001f;

        if (!hasInput)
            input = Vector2.zero;

        Vector3 direction =
            transform.right * input.x +
            transform.forward * input.y;

        bool sprintHeld =
            sprintAction != null && sprintAction.IsPressed();

        float requestedSprintBonus = Mathf.Max(
            0f,
            sprintController.Tick(
                sprintHeld,
                hasInput,
                deltaTime));

        blendedSprintBonus = Mathf.SmoothDamp(
            blendedSprintBonus,
            requestedSprintBonus,
            ref sprintBonusVelocity,
            Mathf.Max(0.01f, sprintBlendTime),
            Mathf.Infinity,
            deltaTime);

        Vector3 targetVelocity =
            direction * (moveSpeed + blendedSprintBonus);

        float acceleration = hasInput
            ? moveAcceleration
            : moveDeceleration;

        if (hasInput &&
            Vector3.Dot(horizontalVelocity, targetVelocity) < 0f)
        {
            acceleration = directionChangeAcceleration;
        }

        if (!wasGrounded)
            acceleration *= airControl;

        horizontalVelocity = Vector3.MoveTowards(
            horizontalVelocity,
            targetVelocity,
            acceleration * deltaTime);

        if (wasGrounded && verticalVelocity < 0f)
            verticalVelocity = -groundedDownSpeed;

        verticalVelocity = Mathf.Max(
            verticalVelocity + gravity * deltaTime,
            -terminalFallSpeed);

        float downwardSpeedBeforeMove =
            Mathf.Max(0f, -verticalVelocity);

        Vector3 startPosition = transform.position;

        wallNormalCount = 0;
        collectingWallContacts = true;

        CollisionFlags collisions = controller.Move(
            (horizontalVelocity + Vector3.up * verticalVelocity) *
            deltaTime);

        grounded = (collisions & CollisionFlags.Below) != 0;

        if ((collisions & CollisionFlags.Above) != 0 &&
            verticalVelocity > 0f)
        {
            verticalVelocity = 0f;
        }

        // Only snap when stepping down from previously grounded movement.
        // Never pull a freely falling player down to distant ground.
        if (enableGroundSnap &&
            wasGrounded &&
            !grounded &&
            verticalVelocity <= 0f &&
            TryGetGroundSnap(out float snapDistance))
        {
            CollisionFlags snapFlags = controller.Move(
                Vector3.down * (snapDistance + groundSnapPadding));

            grounded =
                (snapFlags & CollisionFlags.Below) != 0 ||
                controller.isGrounded;
        }

        collectingWallContacts = false;

        if (grounded && verticalVelocity < 0f)
            verticalVelocity = -groundedDownSpeed;

        RemoveBlockedHorizontalVelocity();

        Vector3 displacement = transform.position - startPosition;
        actualVelocity = displacement / deltaTime;

        // FOV and other effects use actual movement and an eligible
        // sprint bonus, rather than just the held sprint button.
        sprinting =
            requestedSprintBonus > 0.01f &&
            hasInput &&
            HorizontalSpeed > minimumFootstepSpeed;

        UpdateMovementAudio(
            displacement,
            wasGrounded,
            downwardSpeedBeforeMove);
    }

    private bool TryGetGroundSnap(out float distance)
    {
        distance = 0f;

        // Intended for a normal, upright CharacterController.
        Vector3 scale = transform.lossyScale;

        float horizontalScale = Mathf.Max(
            Mathf.Abs(scale.x),
            Mathf.Abs(scale.z));

        float verticalScale = Mathf.Abs(scale.y);

        float worldRadius = controller.radius * horizontalScale;
        float worldHeight = Mathf.Max(
            controller.height * verticalScale,
            worldRadius * 2f);

        float skin = controller.skinWidth *
            Mathf.Max(horizontalScale, verticalScale);

        // Slightly smaller than the controller to avoid snagging edges.
        float probeRadius = Mathf.Max(
            0.01f,
            worldRadius - skin);

        Vector3 center =
            transform.TransformPoint(controller.center);

        Vector3 bottom =
            center - Vector3.up * (worldHeight * 0.5f);

        float lift = Mathf.Max(0.03f, skin);

        Vector3 origin =
            bottom + Vector3.up * (probeRadius + lift);

        int count = Physics.SphereCastNonAlloc(
            origin,
            probeRadius,
            Vector3.down,
            groundHits,
            lift + groundSnapDistance,
            groundLayers,
            QueryTriggerInteraction.Ignore);

        if (count == groundHits.Length)
            return false;

        float nearestDistance = float.PositiveInfinity;
        RaycastHit nearestHit = default;
        bool found = false;

        for (int i = 0; i < count; i++)
        {
            RaycastHit hit = groundHits[i];

            if (hit.collider == null ||
                hit.collider.transform.IsChildOf(transform))
            {
                continue;
            }

            if (hit.distance < nearestDistance)
            {
                nearestDistance = hit.distance;
                nearestHit = hit;
                found = true;
            }
        }

        if (!found)
            return false;

        float minimumGroundNormalY = Mathf.Cos(
            controller.slopeLimit * Mathf.Deg2Rad);

        // Do not snap through a steep surface to another surface below.
        if (nearestHit.normal.y < minimumGroundNormalY)
            return false;

        distance = Mathf.Max(0f, nearestHit.distance - lift);

        return distance <= groundSnapDistance;
    }

    private void OnControllerColliderHit(ControllerColliderHit hit)
    {
        if (!collectingWallContacts ||
            wallNormalCount >= wallNormals.Length)
        {
            return;
        }

        float walkableNormalY = Mathf.Cos(
            controller.slopeLimit * Mathf.Deg2Rad);

        // Ignore walkable ground and ceilings.
        if (hit.normal.y >= walkableNormalY ||
            hit.normal.y < -0.01f)
        {
            return;
        }

        Vector3 horizontalNormal = new Vector3(
            hit.normal.x,
            0f,
            hit.normal.z);

        if (horizontalNormal.sqrMagnitude <= 0.0001f)
            return;

        wallNormals[wallNormalCount++] =
            horizontalNormal.normalized;
    }

    private void RemoveBlockedHorizontalVelocity()
    {
        // Multiple passes help at corners with more than one wall.
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < wallNormalCount; i++)
            {
                Vector3 normal = wallNormals[i];
                float intoWall = Vector3.Dot(horizontalVelocity, normal);

                if (intoWall < 0f)
                    horizontalVelocity -= normal * intoWall;
            }
        }
    }

    private void UpdateSprintFov(float deltaTime)
    {
        if (viewCamera == null || !hasFovBaseline || deltaTime <= 0f)
            return;

        float targetOffset =
            enableSprintFov && sprinting
                ? sprintFovIncrease
                : 0f;

        fovOffset = Mathf.SmoothDamp(
            fovOffset,
            targetOffset,
            ref fovOffsetVelocity,
            Mathf.Max(0.01f, sprintFovBlendTime),
            Mathf.Infinity,
            deltaTime);

        viewCamera.fieldOfView = Mathf.Clamp(
            baseFieldOfView + fovOffset,
            1f,
            179f);
    }

    // Use this instead of directly changing the camera's FOV when
    // applying a user FOV setting.
    public void SetBaseFieldOfView(float fieldOfView)
    {
        baseFieldOfView = Mathf.Clamp(fieldOfView, 1f, 179f);
        hasFovBaseline = true;

        if (viewCamera != null)
        {
            viewCamera.fieldOfView = Mathf.Clamp(
                baseFieldOfView + fovOffset,
                1f,
                179f);
        }
    }

    private void ResetFov()
    {
        fovOffset = 0f;
        fovOffsetVelocity = 0f;

        if (viewCamera != null && hasFovBaseline)
            viewCamera.fieldOfView = baseFieldOfView;
    }

    private void UpdateMovementAudio(
        Vector3 displacement,
        bool wasGrounded,
        float downwardSpeedBeforeMove)
    {
        if (movementAudioSource == null)
            return;

        bool landed = !wasGrounded && grounded;

        if (landed)
        {
            footstepTravel = 0f;

            if (landingClip != null &&
                downwardSpeedBeforeMove >= minimumLandingSpeed)
            {
                movementAudioSource.PlayOneShot(
                    landingClip,
                    landingVolume);
            }

            // Avoid a simultaneous landing sound and footstep.
            return;
        }

        if (!grounded)
        {
            footstepTravel = 0f;
            return;
        }

        if (HorizontalSpeed < minimumFootstepSpeed)
            return;

        float horizontalDistance = new Vector2(
            displacement.x,
            displacement.z).magnitude;

        footstepTravel += horizontalDistance;

        if (footstepTravel < footstepDistance)
            return;

        // At most one footstep per frame, even after a long frame.
        footstepTravel %= Mathf.Max(0.1f, footstepDistance);

        PlayFootstep();
    }

    private void PlayFootstep()
    {
        if (footstepClips == null || footstepClips.Length == 0)
            return;

        int count = footstepClips.Length;
        int index;

        // Avoid immediately repeating the same clip.
        if (count > 1 && lastFootstepIndex >= 0)
        {
            index = Random.Range(0, count - 1);

            if (index >= lastFootstepIndex)
                index++;
        }
        else
        {
            index = Random.Range(0, count);
        }

        lastFootstepIndex = index;

        AudioClip clip = footstepClips[index];

        if (clip != null)
        {
            movementAudioSource.PlayOneShot(
                clip,
                footstepVolume);
        }
    }

    public void ResetMovement()
    {
        horizontalVelocity = Vector3.zero;
        actualVelocity = Vector3.zero;
        verticalVelocity = 0f;

        blendedSprintBonus = 0f;
        sprintBonusVelocity = 0f;

        grounded = false;
        sprinting = false;

        footstepTravel = 0f;
        wallNormalCount = 0;
        collectingWallContacts = false;

        previousFramePosition = transform.position;
    }
}