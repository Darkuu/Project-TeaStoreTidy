using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;
using UnityEngine.Rendering.HighDefinition;

[DisallowMultipleComponent]
[RequireComponent(typeof(FirstPersonController))]
public sealed class PlayerInventory : MonoBehaviour
{
    [Header("Interaction")]
    [SerializeField, Min(0.1f)] private float interactDistance = 3f;
    [SerializeField] private LayerMask interactLayers = ~0;
    [SerializeField, Min(1)] private int inventoryCapacity = 6;

    [Tooltip("Small aim assistance radius. Set to zero for exact raycasts.")]
    [SerializeField, Min(0f)] private float interactionAssistRadius = 0.055f;

    [Tooltip("Prevents accidental repeated interactions.")]
    [SerializeField, Min(0f)] private float interactionCooldown = 0.12f;

    [Tooltip("Limits excessively fast mouse-wheel switching.")]
    [SerializeField, Min(0f)] private float cycleCooldown = 0.09f;

    [Header("Held Item View")]
    [SerializeField] private Vector3 heldLocalPosition =
        new Vector3(0.35f, -0.3f, 0.7f);

    [SerializeField] private Vector3 heldLocalEulerAngles;

    [Header("Pickup Animation")]
    [Tooltip("Duration of the incoming item's smooth travel into your hand.")]
    [SerializeField, Min(0.05f)] private float pickupDuration = 0.42f;

    [SerializeField, Min(0f)] private float pickupArcHeight = 0.045f;

    [SerializeField] private Vector3 pickupTilt =
        new Vector3(-4f, 2f, -3f);

    [Header("Item Switch Animation")]
    [Tooltip("Total duration of lowering the previous item and raising the next.")]
    [SerializeField, Min(0.05f)] private float switchDuration = 0.26f;

    [SerializeField, Range(0.2f, 0.8f)]
    private float switchLowerFraction = 0.42f;

    [SerializeField] private Vector3 switchStartOffset =
        new Vector3(0.025f, -0.18f, -0.045f);

    [SerializeField] private Vector3 switchStartEuler =
        new Vector3(14f, -8f, 8f);

    [SerializeField, Min(0f)] private float switchPopHeight = 0.012f;

    [Tooltip("Subtle scale effect during normal item switching, not pickup.")]
    [SerializeField, Range(0f, 0.1f)] private float scalePulse = 0.012f;

    [Header("Held Item Sway")]
    [SerializeField] private bool enableSway = true;

    [Tooltip("Position response to camera movement, normalized to 60 FPS.")]
    [SerializeField, Min(0f)] private float swayPositionAmount = 0.0012f;

    [SerializeField, Min(0f)] private float maxSwayPosition = 0.025f;
    [SerializeField, Min(0f)] private float swayRotationAmount = 0.35f;
    [SerializeField, Min(0f)] private float maxSwayRotation = 4f;

    [Tooltip("Higher values make the critically damped spring settle faster.")]
    [SerializeField, Min(0.01f)] private float swayResponsiveness = 16f;

    [Header("Movement Inertia")]
    [SerializeField] private bool enableMovementInertia = true;

    [Tooltip("Held-item offset per metre/second of player movement.")]
    [SerializeField, Min(0f)] private float movementInertiaAmount = 0.0025f;

    [SerializeField, Min(0f)] private float maxMovementInertia = 0.012f;

    [Tooltip("Ignore large position changes, such as teleports.")]
    [SerializeField, Min(0.1f)] private float teleportResetDistance = 1.5f;

    [Header("Drop Collision Safety")]
    [SerializeField, Min(0f)] private float dropForwardDistance = 0.8f;
    [SerializeField, Min(0f)] private float dropDownOffset = 0.5f;

    [Tooltip("Solid environment layers. Player and carried colliders are filtered.")]
    [SerializeField] private LayerMask dropObstacleLayers = ~0;

    [Tooltip("Approximate item radius. Increase for larger items.")]
    [SerializeField, Min(0.01f)] private float dropClearanceRadius = 0.12f;

    [SerializeField, Min(0f)] private float dropSurfacePadding = 0.03f;

    [Header("Inventory Audio")]
    [Tooltip("Use a dedicated, non-spatial AudioSource.")]
    [SerializeField] private AudioSource feedbackSource;

    [SerializeField] private AudioClip pickupClip;
    [SerializeField] private AudioClip switchClip;
    [SerializeField] private AudioClip dropClip;
    [SerializeField] private AudioClip placementClip;
    [SerializeField] private AudioClip inventoryFullClip;
    [SerializeField] private AudioClip blockedDropClip;

    [SerializeField, Range(0f, 1f)] private float feedbackVolume = 0.7f;

    [SerializeField, Min(0f)]
    private float inventoryFullFeedbackCooldown = 0.4f;

    [Header("Inventory Events")]
    [SerializeField] private UnityEvent onItemPickedUp = new UnityEvent();
    [SerializeField] private UnityEvent onItemSwitched = new UnityEvent();
    [SerializeField] private UnityEvent onItemDropped = new UnityEvent();
    [SerializeField] private UnityEvent onItemPlaced = new UnityEvent();
    [SerializeField] private UnityEvent onInventoryFull = new UnityEvent();

    private enum HeldAnimation
    {
        None,
        Pickup,
        Lower,
        Raise
    }

    private readonly List<CarryableItem> carriedItems =
        new List<CarryableItem>(6);

    // Reused physics buffers avoid per-query allocations.
    private readonly RaycastHit[] dropHits = new RaycastHit[32];
    private readonly Collider[] dropOverlaps = new Collider[32];

    private FirstPersonController playerController;
    private InputActionAsset inputActions;
    private Transform cameraTransform;

    private InputAction interactAction;
    private InputAction dropAction;
    private InputAction cycleItemsAction;

    private CustomPassVolume overlayVolume;
    private bool initialized;

    private int selectedItemIndex = -1;
    private int skillCapacityBonus;

    // The logical selection can differ from the visible item while
    // the previous item is lowering.
    private CarryableItem presentedItem;
    private Transform presentedTransform;
    private Transform presentedParent;

    // When set, the incoming item should use the pickup animation
    // after the outgoing item finishes lowering.
    private CarryableItem pendingPickupItem;

    private HeldAnimation heldAnimation;
    private float animationTime;

    private Vector3 heldBasePosition;
    private Quaternion heldBaseRotation;
    private Vector3 heldBaseScale;

    private Vector3 pickupStartWorldPosition;
    private Quaternion pickupStartWorldRotation;

    private Vector3 lowerStartPosition;
    private Quaternion lowerStartRotation;
    private Vector3 lowerStartScale;

    private Quaternion previousCameraRotation;
    private Vector3 previousPlayerPosition;

    private Vector3 swayPosition;
    private Vector3 swayPositionVelocity;
    private Vector3 swayEuler;
    private Vector3 swayEulerVelocity;

    private float nextInteractionTime;
    private float nextCycleTime;
    private float nextInventoryFullFeedbackTime;
    private float nextBlockedDropFeedbackTime;
    private float nextMissingItemCheckTime;

    public int SelectedItemIndex => selectedItemIndex;

    public int InventoryCapacity => inventoryCapacity + skillCapacityBonus;

    public int BaseInventoryCapacity => inventoryCapacity;

    public InputActionAsset InputActions => inputActions;

    public CarryableItem SelectedItem =>
        selectedItemIndex >= 0 && selectedItemIndex < carriedItems.Count
            ? carriedItems[selectedItemIndex]
            : null;

    public Quaternion CameraLocalRotation =>
        CameraTransform != null
            ? CameraTransform.localRotation
            : Quaternion.identity;

    public Transform CameraTransform
    {
        get
        {
            if (cameraTransform == null)
            {
                if (playerController == null)
                    playerController = GetComponent<FirstPersonController>();

                if (playerController != null)
                    cameraTransform = playerController.CameraTransform;
            }

            return cameraTransform;
        }
    }

    private void Awake()
    {
        playerController = GetComponent<FirstPersonController>();
        inputActions = playerController.InputActions;
        cameraTransform = playerController.CameraTransform;

        if (inputActions == null || cameraTransform == null)
        {
            Debug.LogError(
                "PlayerInventory requires an Input Actions asset " +
                "and Camera Transform from FirstPersonController.",
                this);

            enabled = false;
            return;
        }

        InputBindingPersistence.Apply(inputActions);

        InputActionMap playerMap =
            inputActions.FindActionMap("Player", false);

        interactAction = playerMap?.FindAction("Interact", false);
        dropAction = playerMap?.FindAction("Drop", false);
        cycleItemsAction = playerMap?.FindAction("CycleItems", false);

        if (interactAction == null ||
            dropAction == null ||
            cycleItemsAction == null)
        {
            Debug.LogError(
                "Required actions: Player/Interact, Player/Drop, " +
                "and Player/CycleItems.",
                this);

            enabled = false;
            return;
        }

        if (feedbackSource != null)
        {
            feedbackSource.playOnAwake = false;
            feedbackSource.spatialBlend = 0f;
        }

        SetupHeldItemOverlay();
        initialized = true;
    }

    private void OnEnable()
    {
        if (!initialized)
            return;

        interactAction.Enable();
        dropAction.Enable();
        cycleItemsAction.Enable();

        if (overlayVolume != null)
            overlayVolume.enabled = true;

        nextInteractionTime = 0f;
        nextCycleTime = 0f;
        pendingPickupItem = null;

        RemoveMissingItems();
        ShowSelectedItem(HeldAnimation.None);
    }

    private void OnDisable()
    {
        interactAction?.Disable();
        dropAction?.Disable();
        cycleItemsAction?.Disable();

        pendingPickupItem = null;
        FinishHeldPresentation();

        if (overlayVolume != null)
            overlayVolume.enabled = false;
    }

    private void Update()
    {
        if (!initialized || cameraTransform == null)
            return;

        if (Time.unscaledTime >= nextMissingItemCheckTime)
        {
            nextMissingItemCheckTime = Time.unscaledTime + 0.2f;
            RemoveMissingItems();
        }

        if (playerController.PowersMenuOpen || Time.timeScale <= 0f)
            return;

        // Drop and interact take priority over scrolling.
        if (dropAction.WasPressedThisFrame() && SelectedItem != null)
        {
            DropSelectedItem();
            return;
        }

        if (interactAction.WasPressedThisFrame() &&
            Time.unscaledTime >= nextInteractionTime)
        {
            nextInteractionTime =
                Time.unscaledTime + interactionCooldown;

            TryInteract();
            return;
        }

        CycleSelectedItem();
    }

    private void LateUpdate()
    {
        if (!initialized || cameraTransform == null)
            return;

        UpdateHeldPresentation();
    }

    private void TryInteract()
    {
        RemoveMissingItems();

        if (!TryGetInteractionHit(out RaycastHit hit))
            return;

        CarryableItem selected = SelectedItem;

        if (selected != null)
        {
            PlacementSpot spot =
                hit.collider.GetComponentInParent<PlacementSpot>();

            if (spot != null)
            {
                // Resolve an outgoing-item transition before placement.
                EnsureSelectedItemPresented();
                FinishHeldPresentation();

                if (spot.TryPlace(selected))
                {
                    RemoveSelectedItem();

                    PlayFeedback(placementClip);
                    onItemPlaced?.Invoke();
                    return;
                }

                ShowSelectedItem(HeldAnimation.None);
            }
        }

        CarryableItem item =
            hit.collider.GetComponentInParent<CarryableItem>();

        if (item == null || carriedItems.Contains(item))
            return;

        if (carriedItems.Count >= InventoryCapacity)
        {
            if (Time.unscaledTime >= nextInventoryFullFeedbackTime)
            {
                nextInventoryFullFeedbackTime =
                    Time.unscaledTime + inventoryFullFeedbackCooldown;

                PlayFeedback(inventoryFullClip);
                onInventoryFull?.Invoke();
            }

            return;
        }

        // Capture before ShowInHand or Stow changes the item's pose.
        pickupStartWorldPosition = item.transform.position;
        pickupStartWorldRotation = item.transform.rotation;

        bool hasOutgoingItem =
            presentedItem != null &&
            presentedTransform != null &&
            presentedTransform.parent == presentedParent;

        carriedItems.Add(item);
        selectedItemIndex = carriedItems.Count - 1;
        pendingPickupItem = item;

        if (hasOutgoingItem)
        {
            // Immediately enter the carried state so world physics
            // cannot continue while the previous item lowers.
            // Only the incoming item is hidden here.
            item.ShowInHand(
                cameraTransform,
                heldLocalPosition,
                heldLocalEulerAngles);

            item.Stow();

            RequestItemSwitch();
        }
        else
        {
            ShowSelectedItem(HeldAnimation.Pickup);
        }

        PlayFeedback(pickupClip);
        onItemPickedUp?.Invoke();
    }

    private bool TryGetInteractionHit(out RaycastHit hit)
    {
        Vector3 origin = cameraTransform.position;
        Vector3 direction = cameraTransform.forward;

        bool directHit = Physics.Raycast(
            origin,
            direction,
            out hit,
            interactDistance,
            interactLayers,
            QueryTriggerInteraction.Collide);

        // Precise interaction always takes priority.
        if (directHit && IsInteractionTarget(hit.collider))
            return true;

        if (interactionAssistRadius <= 0f)
            return false;

        // Do not search beyond the direct ray's blocker.
        float assistDistance = directHit
            ? Mathf.Min(interactDistance, hit.distance)
            : interactDistance;

        if (assistDistance <= 0f)
            return false;

        if (Physics.SphereCast(
                origin,
                interactionAssistRadius,
                direction,
                out RaycastHit assistedHit,
                assistDistance,
                interactLayers,
                QueryTriggerInteraction.Collide) &&
            IsInteractionTarget(assistedHit.collider))
        {
            hit = assistedHit;
            return true;
        }

        return false;
    }

    private bool IsInteractionTarget(Collider collider)
    {
        if (collider == null)
            return false;

        if (SelectedItem != null &&
            collider.GetComponentInParent<PlacementSpot>() != null)
        {
            return true;
        }

        CarryableItem item =
            collider.GetComponentInParent<CarryableItem>();

        return item != null && !carriedItems.Contains(item);
    }

    private void CycleSelectedItem()
    {
        if (carriedItems.Count <= 1 ||
            selectedItemIndex < 0 ||
            Time.unscaledTime < nextCycleTime)
        {
            return;
        }

        float scroll = cycleItemsAction.ReadValue<Vector2>().y;

        if (Mathf.Abs(scroll) <= 0.1f)
            return;

        nextCycleTime = Time.unscaledTime + cycleCooldown;

        // Explicit scrolling overrides the queued pickup animation.
        pendingPickupItem = null;

        int direction = scroll > 0f ? -1 : 1;

        selectedItemIndex =
            (selectedItemIndex + direction + carriedItems.Count) %
            carriedItems.Count;

        RequestItemSwitch();

        PlayFeedback(switchClip);
        onItemSwitched?.Invoke();
    }

    private void RequestItemSwitch()
    {
        if (!initialized || !isActiveAndEnabled)
            return;

        // Update the destination without restarting the lowering phase.
        if (heldAnimation == HeldAnimation.Lower &&
            presentedItem != null &&
            presentedTransform != null)
        {
            return;
        }

        if (presentedItem == null || presentedTransform == null)
        {
            ShowSelectedItem(HeldAnimation.Raise);
            return;
        }

        if (presentedTransform.parent != presentedParent)
        {
            ReleasePresentationReference();
            ShowSelectedItem(HeldAnimation.Raise);
            return;
        }

        if (presentedItem == SelectedItem)
            return;

        // Capture the visible pose, including interrupted pickup,
        // raise animations, and sway.
        lowerStartPosition = presentedTransform.localPosition;
        lowerStartRotation = presentedTransform.localRotation;
        lowerStartScale = presentedTransform.localScale;

        heldAnimation = HeldAnimation.Lower;
        animationTime = 0f;
    }

    private void DropSelectedItem()
    {
        RemoveMissingItems();

        CarryableItem item = SelectedItem;

        if (item == null)
            return;

        if (!TryGetDropPosition(out Vector3 dropPosition))
        {
            if (Time.unscaledTime >= nextBlockedDropFeedbackTime)
            {
                nextBlockedDropFeedbackTime =
                    Time.unscaledTime + 0.3f;

                PlayFeedback(blockedDropClip);
            }

            return;
        }

        EnsureSelectedItemPresented();
        FinishHeldPresentation();

        item.Drop(dropPosition);
        RemoveSelectedItem();

        PlayFeedback(dropClip);
        onItemDropped?.Invoke();
    }

    private bool TryGetDropPosition(out Vector3 position)
    {
        Vector3 origin = cameraTransform.position;

        Vector3 desired =
            origin +
            cameraTransform.forward * dropForwardDistance -
            Vector3.up * dropDownOffset;

        Vector3 displacement = desired - origin;
        float distance = displacement.magnitude;

        if (distance <= 0.001f)
        {
            position = desired;
            return HasDropClearance(position);
        }

        Vector3 direction = displacement / distance;
        float safeDistance = distance;

        int hitCount = Physics.SphereCastNonAlloc(
            origin,
            dropClearanceRadius,
            direction,
            dropHits,
            distance,
            dropObstacleLayers,
            QueryTriggerInteraction.Ignore);

        // NonAlloc query results are not sorted.
        for (int i = 0; i < hitCount; i++)
        {
            if (IgnoreDropCollider(dropHits[i].collider))
                continue;

            safeDistance = Mathf.Min(
                safeDistance,
                Mathf.Max(
                    0f,
                    dropHits[i].distance - dropSurfacePadding));
        }

        // A full buffer may omit a nearer obstacle.
        if (hitCount == dropHits.Length)
        {
            position = origin;
            return false;
        }

        // Validate against overlaps, including initial-overlap cases
        // that a spherecast may not detect.
        const int attempts = 8;

        for (int i = 0; i < attempts; i++)
        {
            float fraction = 1f - i / (float)(attempts - 1);

            Vector3 candidate =
                origin + direction * (safeDistance * fraction);

            if (HasDropClearance(candidate))
            {
                position = candidate;
                return true;
            }
        }

        position = origin;
        return false;
    }

    private bool HasDropClearance(Vector3 position)
    {
        int count = Physics.OverlapSphereNonAlloc(
            position,
            dropClearanceRadius + dropSurfacePadding,
            dropOverlaps,
            dropObstacleLayers,
            QueryTriggerInteraction.Ignore);

        if (count == dropOverlaps.Length)
            return false;

        for (int i = 0; i < count; i++)
        {
            if (!IgnoreDropCollider(dropOverlaps[i]))
                return false;
        }

        return true;
    }

    private bool IgnoreDropCollider(Collider collider)
    {
        if (collider == null)
            return true;

        if (collider.transform.IsChildOf(transform))
            return true;

        CarryableItem item =
            collider.GetComponentInParent<CarryableItem>();

        return item != null && carriedItems.Contains(item);
    }

    private void RemoveSelectedItem()
    {
        if (selectedItemIndex < 0 ||
            selectedItemIndex >= carriedItems.Count)
        {
            return;
        }

        pendingPickupItem = null;

        carriedItems.RemoveAt(selectedItemIndex);

        selectedItemIndex = carriedItems.Count == 0
            ? -1
            : Mathf.Min(selectedItemIndex, carriedItems.Count - 1);

        ShowSelectedItem(HeldAnimation.Raise);
    }

    private void RemoveMissingItems()
    {
        bool changed = false;

        for (int i = carriedItems.Count - 1; i >= 0; i--)
        {
            if (carriedItems[i] != null)
                continue;

            carriedItems.RemoveAt(i);

            if (i < selectedItemIndex)
                selectedItemIndex--;

            changed = true;
        }

        if (!changed)
            return;

        selectedItemIndex = carriedItems.Count == 0
            ? -1
            : Mathf.Clamp(selectedItemIndex, 0, carriedItems.Count - 1);

        if (pendingPickupItem == null ||
            pendingPickupItem != SelectedItem)
        {
            pendingPickupItem = null;
        }

        RequestItemSwitch();
    }

    private void EnsureSelectedItemPresented()
    {
        // Destructive actions should operate on the logical selection,
        // even when the previous item is still visibly lowering.
        pendingPickupItem = null;

        if (presentedItem != SelectedItem ||
            heldAnimation == HeldAnimation.Lower)
        {
            ShowSelectedItem(HeldAnimation.None);
        }
    }

    private void ShowSelectedItem(HeldAnimation animation)
    {
        CarryableItem selected = SelectedItem;

        // A collected item travels from its captured world pose instead
        // of using the ordinary switch-raise animation.
        if (pendingPickupItem != null &&
            pendingPickupItem == selected &&
            animation == HeldAnimation.Raise)
        {
            animation = HeldAnimation.Pickup;
        }

        pendingPickupItem = null;
        FinishHeldPresentation();

        if (!initialized ||
            !isActiveAndEnabled ||
            cameraTransform == null)
        {
            return;
        }

        for (int i = 0; i < carriedItems.Count; i++)
        {
            CarryableItem item = carriedItems[i];

            if (item == null)
                continue;

            if (item == selected)
            {
                item.ShowInHand(
                    cameraTransform,
                    heldLocalPosition,
                    heldLocalEulerAngles);
            }
            else
            {
                item.Stow();
            }
        }

        if (selected == null)
            return;

        presentedItem = selected;
        presentedTransform = selected.transform;
        presentedParent = presentedTransform.parent;

        // Capture the item-specific held scale and pose.
        heldBasePosition = presentedTransform.localPosition;
        heldBaseRotation = presentedTransform.localRotation;
        heldBaseScale = presentedTransform.localScale;

        heldAnimation = animation;
        animationTime = 0f;

        ResetSway();

        // Apply immediately so there is no resting-pose teleport frame.
        ApplyHeldPose();
    }

    private void UpdateHeldPresentation()
    {
        if (presentedItem == null || presentedTransform == null)
        {
            ReleasePresentationReference();

            // If the outgoing item was destroyed during a transition,
            // do not leave the incoming selection hidden.
            if (SelectedItem != null)
                ShowSelectedItem(HeldAnimation.Raise);

            return;
        }

        // Another system has taken ownership of the transform.
        if (presentedTransform.parent != presentedParent)
        {
            ReleasePresentationReference();
            return;
        }

        if (heldAnimation != HeldAnimation.Lower &&
            presentedItem != SelectedItem)
        {
            RequestItemSwitch();
        }

        float dt = playerController.PowersMenuOpen
            ? 0f
            : Time.deltaTime;

        UpdateSway(dt);

        if (dt > 0f && heldAnimation != HeldAnimation.None)
        {
            animationTime += dt;

            if (animationTime >= GetAnimationDuration())
            {
                if (heldAnimation == HeldAnimation.Lower)
                {
                    // ShowSelectedItem converts this to Pickup when
                    // a newly collected item is waiting.
                    ShowSelectedItem(HeldAnimation.Raise);
                    return;
                }

                heldAnimation = HeldAnimation.None;
                animationTime = 0f;
            }
        }

        ApplyHeldPose();
    }

    private float GetAnimationDuration()
    {
        float lowerFraction =
            Mathf.Clamp(switchLowerFraction, 0.2f, 0.8f);

        switch (heldAnimation)
        {
            case HeldAnimation.Pickup:
                return Mathf.Max(0.05f, pickupDuration);

            case HeldAnimation.Lower:
                return Mathf.Max(
                    0.025f,
                    switchDuration * lowerFraction);

            case HeldAnimation.Raise:
                return Mathf.Max(
                    0.025f,
                    switchDuration * (1f - lowerFraction));

            default:
                return 0f;
        }
    }

    private void ApplyHeldPose()
    {
        if (presentedItem == null || presentedTransform == null)
            return;

        Vector3 position = heldBasePosition;
        Quaternion rotation = heldBaseRotation;
        Vector3 scale = heldBaseScale;

        float pulse = 0f;
        float swayWeight = 1f;

        if (heldAnimation != HeldAnimation.None)
        {
            float t = Mathf.Clamp01(
                animationTime / GetAnimationDuration());

            switch (heldAnimation)
            {
                case HeldAnimation.Pickup:
                {
                    // One uninterrupted motion into the hand:
                    // no separate landing bounce or scale pulse.
                    float easedT = SmootherStep(t);
                    float arc = SmoothPulse(t);

                    Vector3 targetWorldPosition =
                        presentedParent != null
                            ? presentedParent.TransformPoint(heldBasePosition)
                            : heldBasePosition;

                    Quaternion targetWorldRotation =
                        presentedParent != null
                            ? presentedParent.rotation * heldBaseRotation
                            : heldBaseRotation;

                    Vector3 worldPosition = Vector3.LerpUnclamped(
                        pickupStartWorldPosition,
                        targetWorldPosition,
                        easedT);

                    worldPosition +=
                        Vector3.up * (pickupArcHeight * arc);

                    Quaternion worldRotation = Quaternion.Slerp(
                        pickupStartWorldRotation,
                        targetWorldRotation,
                        easedT);

                    worldRotation *= Quaternion.Euler(
                        pickupTilt * arc);

                    position = presentedParent != null
                        ? presentedParent.InverseTransformPoint(worldPosition)
                        : worldPosition;

                    rotation = presentedParent != null
                        ? Quaternion.Inverse(presentedParent.rotation) *
                          worldRotation
                        : worldRotation;

                    swayWeight = easedT;
                    pulse = 0f;
                    break;
                }

                case HeldAnimation.Lower:
                {
                    float easedT = SmootherStep(t);

                    position = Vector3.LerpUnclamped(
                        lowerStartPosition,
                        heldBasePosition + switchStartOffset,
                        easedT);

                    rotation = Quaternion.Slerp(
                        lowerStartRotation,
                        heldBaseRotation *
                        Quaternion.Euler(switchStartEuler),
                        easedT);

                    scale = Vector3.LerpUnclamped(
                        lowerStartScale,
                        heldBaseScale,
                        easedT);

                    // The captured starting pose already contains sway.
                    swayWeight = 0f;
                    break;
                }

                case HeldAnimation.Raise:
                {
                    float remaining = 1f - SmootherStep(t);

                    pulse = SmoothPulse(t);

                    position += switchStartOffset * remaining;
                    position += Vector3.up * (switchPopHeight * pulse);

                    rotation *= Quaternion.Euler(
                        switchStartEuler * remaining);

                    swayWeight = SmootherStep(t);
                    break;
                }
            }
        }

        presentedTransform.localPosition =
            position + swayPosition * swayWeight;

        presentedTransform.localRotation =
            rotation * Quaternion.Euler(swayEuler * swayWeight);

        presentedTransform.localScale =
            scale * (1f + scalePulse * pulse);
    }

    private void UpdateSway(float dt)
    {
        Quaternion currentRotation = cameraTransform.rotation;
        Vector3 currentPlayerPosition = transform.position;

        Quaternion delta =
            Quaternion.Inverse(previousCameraRotation) *
            currentRotation;

        Vector3 movement =
            currentPlayerPosition - previousPlayerPosition;

        previousCameraRotation = currentRotation;
        previousPlayerPosition = currentPlayerPosition;

        // Continue tracking reference poses during pause.
        if (dt <= 0f)
            return;

        bool teleported =
            movement.sqrMagnitude >
            teleportResetDistance * teleportResetDistance;

        bool snappedCamera =
            Quaternion.Angle(Quaternion.identity, delta) > 45f;

        if (teleported || snappedCamera)
        {
            ResetSway();
            return;
        }

        Vector3 targetPosition = Vector3.zero;
        Vector3 targetEuler = Vector3.zero;

        if (enableSway)
        {
            Vector3 angles = delta.eulerAngles;

            float normalization =
                1f / Mathf.Max(dt * 60f, 0.001f);

            float pitch =
                Mathf.DeltaAngle(0f, angles.x) * normalization;

            float yaw =
                Mathf.DeltaAngle(0f, angles.y) * normalization;

            targetPosition = Vector3.ClampMagnitude(
                new Vector3(-yaw, pitch, 0f) * swayPositionAmount,
                maxSwayPosition);

            targetEuler = new Vector3(
                Mathf.Clamp(
                    -pitch * swayRotationAmount,
                    -maxSwayRotation,
                    maxSwayRotation),
                Mathf.Clamp(
                    yaw * swayRotationAmount,
                    -maxSwayRotation,
                    maxSwayRotation),
                Mathf.Clamp(
                    -yaw * swayRotationAmount * 0.5f,
                    -maxSwayRotation,
                    maxSwayRotation));
        }

        if (enableMovementInertia)
        {
            Vector3 localVelocity =
                cameraTransform.InverseTransformDirection(movement / dt);

            // Horizontal drag without duplicating vertical head bob.
            Vector3 inertia = new Vector3(
                -localVelocity.x,
                0f,
                -localVelocity.z) * movementInertiaAmount;

            targetPosition += Vector3.ClampMagnitude(
                inertia,
                maxMovementInertia);
        }

        Spring(
            ref swayPosition,
            ref swayPositionVelocity,
            targetPosition,
            swayResponsiveness,
            dt);

        Spring(
            ref swayEuler,
            ref swayEulerVelocity,
            targetEuler,
            swayResponsiveness,
            dt);
    }

    // Exact critically damped spring step for a target held constant
    // over the current frame.
    private static void Spring(
        ref Vector3 value,
        ref Vector3 velocity,
        Vector3 target,
        float responsiveness,
        float dt)
    {
        float omega = Mathf.Max(0.01f, responsiveness);
        float decay = Mathf.Exp(-omega * dt);

        Vector3 offset = value - target;
        Vector3 impulse = velocity + offset * omega;

        value = target + (offset + impulse * dt) * decay;
        velocity = (velocity - impulse * (omega * dt)) * decay;
    }

    // Zero velocity and acceleration at both endpoints.
    private static float SmootherStep(float t)
    {
        t = Mathf.Clamp01(t);
        return t * t * t * (t * (t * 6f - 15f) + 10f);
    }

    private static float SmoothPulse(float t)
    {
        t = Mathf.Clamp01(t);

        float envelope = 4f * t * (1f - t);
        return envelope * envelope * envelope;
    }

    private void ResetSway()
    {
        swayPosition = Vector3.zero;
        swayPositionVelocity = Vector3.zero;
        swayEuler = Vector3.zero;
        swayEulerVelocity = Vector3.zero;

        if (cameraTransform != null)
            previousCameraRotation = cameraTransform.rotation;

        previousPlayerPosition = transform.position;
    }

    private void FinishHeldPresentation()
    {
        // Restore only while the item still has its original hand parent.
        if (presentedItem != null &&
            presentedTransform != null &&
            presentedTransform.parent == presentedParent)
        {
            presentedTransform.localPosition = heldBasePosition;
            presentedTransform.localRotation = heldBaseRotation;
            presentedTransform.localScale = heldBaseScale;
        }

        ReleasePresentationReference();
    }

    private void ReleasePresentationReference()
    {
        presentedItem = null;
        presentedTransform = null;
        presentedParent = null;

        heldAnimation = HeldAnimation.None;
        animationTime = 0f;

        ResetSway();
    }

    private void PlayFeedback(AudioClip clip)
    {
        if (feedbackSource != null && clip != null)
            feedbackSource.PlayOneShot(clip, feedbackVolume);
    }

    public List<string> GetCarriedItemIds()
    {
        var ids = new List<string>(carriedItems.Count);
        GetCarriedItemIds(ids);
        return ids;
    }

    // Reusable-list overload for allocation-free callers.
    public void GetCarriedItemIds(List<string> destination)
    {
        if (destination == null)
            return;

        destination.Clear();

        for (int i = 0; i < carriedItems.Count; i++)
        {
            CarryableItem item = carriedItems[i];

            if (item != null)
                destination.Add(item.PersistentId);
        }
    }

    public bool IsCarrying(CarryableItem item)
    {
        return item != null && carriedItems.Contains(item);
    }

    public void RestoreInventoryCapacity(int capacity)
    {
        if (capacity > 0)
            inventoryCapacity = capacity;
    }

    public void SetSkillCapacityBonus(int amount)
    {
        skillCapacityBonus = Mathf.Max(0, amount);
    }

    public void RestoreInventory(
        List<string> itemIds,
        int savedSelectedIndex,
        Dictionary<string, CarryableItem> itemsById)
    {
        pendingPickupItem = null;
        FinishHeldPresentation();
        carriedItems.Clear();

        if (itemIds != null && itemsById != null)
        {
            for (int i = 0; i < itemIds.Count; i++)
            {
                if (carriedItems.Count >= InventoryCapacity)
                    break;

                string itemId = itemIds[i];

                if (string.IsNullOrEmpty(itemId))
                    continue;

                if (itemsById.TryGetValue(
                        itemId,
                        out CarryableItem item) &&
                    item != null &&
                    !carriedItems.Contains(item))
                {
                    item.gameObject.SetActive(true);
                    carriedItems.Add(item);
                }
            }
        }

        selectedItemIndex = carriedItems.Count == 0
            ? -1
            : Mathf.Clamp(
                savedSelectedIndex,
                0,
                carriedItems.Count - 1);

        nextInteractionTime = 0f;
        nextCycleTime = 0f;

        // No pickup animation or feedback during save restoration.
        ShowSelectedItem(HeldAnimation.None);
    }

    public void RestoreCameraLocalRotation(Quaternion localRotation)
    {
        Transform viewTransform = CameraTransform;

        if (viewTransform == null)
            return;

        if (playerController != null)
            playerController.RestoreCameraRotation(localRotation);
        else
            viewTransform.localRotation = localRotation;

        ResetSway();
    }

    private void SetupHeldItemOverlay()
    {
        int overlayLayer = LayerMask.NameToLayer("HeldItemOverlay");

        if (overlayLayer < 0)
        {
            Debug.LogWarning(
                "Add a 'HeldItemOverlay' layer to enable " +
                "held-item overlay rendering.",
                this);

            return;
        }

        GameObject passObject =
            new GameObject("Held Item Overlay Pass");

        passObject.transform.SetParent(transform, false);

        overlayVolume =
            passObject.AddComponent<CustomPassVolume>();

        overlayVolume.isGlobal = true;
        overlayVolume.injectionPoint =
            CustomPassInjectionPoint.BeforePostProcess;

        HeldItemOverlayPass overlayPass =
            overlayVolume.AddPassOfType<HeldItemOverlayPass>();

        overlayPass.layerMask = 1 << overlayLayer;
    }
}