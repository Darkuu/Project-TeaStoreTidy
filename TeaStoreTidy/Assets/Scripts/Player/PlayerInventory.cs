using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;
using UnityEngine.Rendering.HighDefinition;

/// <summary>
/// Handles inventory interaction, save restoration, and held-item presentation.
/// Requires the existing CarryableItem, PlacementSpot, and HeldItemOverlayPass.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(FirstPersonController))]
public sealed class PlayerInventory : MonoBehaviour
{
    [Header("Interaction")]
    [SerializeField, Min(0.1f)] private float interactDistance = 3f;
    [SerializeField] private LayerMask interactLayers = ~0;
    [SerializeField, Min(1)] private int inventoryCapacity = 6;
    [SerializeField, Min(0f)] private float dropForwardDistance = 0.8f;
    [SerializeField, Min(0f)] private float dropDownOffset = 0.5f;

    [Header("Held Item View")]
    [SerializeField] private Vector3 heldLocalPosition =
        new Vector3(0.35f, -0.3f, 0.7f);

    [SerializeField] private Vector3 heldLocalEulerAngles;

    [Header("Pickup Animation")]
    [SerializeField, Min(0.05f)] private float pickupDuration = 0.5f;

    [Tooltip("Height of the arc while an item travels into your hand.")]
    [SerializeField, Min(0f)] private float pickupArcHeight = 0.18f;

    [Tooltip("Fraction of the pickup animation spent travelling.")]
    [SerializeField, Range(0.5f, 0.95f)]
    private float pickupTravelFraction = 0.78f;

    [SerializeField, Min(0f)] private float pickupLandingBounce = 0.035f;

    [Tooltip("Small visual tilt during pickup.")]
    [SerializeField] private Vector3 pickupTilt =
        new Vector3(-12f, 8f, -10f);

    [Header("Item Switch Animation")]
    [SerializeField, Min(0.05f)] private float switchDuration = 0.24f;

    [SerializeField] private Vector3 switchStartOffset =
        new Vector3(0.025f, -0.12f, -0.04f);

    [SerializeField] private Vector3 switchStartEuler =
        new Vector3(10f, -8f, 8f);

    [SerializeField, Min(0f)] private float switchPopHeight = 0.025f;
    [SerializeField, Min(0f)] private float scalePulse = 0.025f;

    [Header("Held Item Sway")]
    [SerializeField] private bool enableSway = true;

    [Tooltip("Local position offset per degree of camera movement.")]
    [SerializeField, Min(0f)] private float swayPositionAmount = 0.0012f;

    [SerializeField, Min(0f)] private float maxSwayPosition = 0.025f;

    [Tooltip("Item tilt per degree of camera movement.")]
    [SerializeField, Min(0f)] private float swayRotationAmount = 0.35f;

    [SerializeField, Min(0f)] private float maxSwayRotation = 4f;
    [SerializeField, Min(0.01f)] private float swayResponsiveness = 12f;

    [Header("Drop Collision Safety")]
    [Tooltip(
        "Environment layers only. Exclude Player and held-item layers."
    )]
    [SerializeField] private LayerMask dropObstacleLayers = ~0;

    [Tooltip("Approximate clearance needed by a dropped item.")]
    [SerializeField, Min(0.01f)] private float dropClearanceRadius = 0.12f;

    [SerializeField, Min(0f)] private float dropSurfacePadding = 0.03f;

    [Header("Inventory Audio")]
    [Tooltip("Use a dedicated AudioSource with Spatial Blend set to 0.")]
    [SerializeField] private AudioSource feedbackSource;

    [SerializeField] private AudioClip pickupClip;
    [SerializeField] private AudioClip switchClip;
    [SerializeField] private AudioClip dropClip;
    [SerializeField] private AudioClip placementClip;
    [SerializeField] private AudioClip inventoryFullClip;

    [SerializeField, Range(0f, 1f)] private float feedbackVolume = 0.7f;

    [SerializeField, Min(0f)]
    private float inventoryFullFeedbackCooldown = 0.4f;

    [Header("Inventory Events")]
    [SerializeField] private UnityEvent onItemPickedUp = new UnityEvent();
    [SerializeField] private UnityEvent onItemSwitched = new UnityEvent();
    [SerializeField] private UnityEvent onItemDropped = new UnityEvent();
    [SerializeField] private UnityEvent onItemPlaced = new UnityEvent();
    [SerializeField] private UnityEvent onInventoryFull = new UnityEvent();

    private InputActionAsset inputActions;
    private Transform cameraTransform;
    private FirstPersonController playerController;

    private InputAction interactAction;
    private InputAction dropAction;
    private InputAction cycleItemsAction;

    private readonly List<CarryableItem> carriedItems =
        new List<CarryableItem>(6);

    private int selectedItemIndex = -1;
    private int skillCapacityBonus;
    private bool initialized;

    private CustomPassVolume overlayVolume;

    private enum HeldAnimation
    {
        None,
        Pickup,
        Switch
    }

    private CarryableItem presentedItem;
    private HeldAnimation heldAnimation;
    private float animationTime;

    // Captured after ShowInHand so item-specific held scales are preserved.
    private Vector3 heldBasePosition;
    private Quaternion heldBaseRotation;
    private Vector3 heldBaseScale;

    private Vector3 pickupStartWorldPosition;
    private Quaternion pickupStartWorldRotation;

    private Quaternion previousCameraRotation;
    private Vector3 swayPosition;
    private Vector3 swayEuler;

    private float nextInventoryFullFeedbackTime;

    public int SelectedItemIndex => selectedItemIndex;

    public int InventoryCapacity =>
        inventoryCapacity + skillCapacityBonus;

    public int BaseInventoryCapacity => inventoryCapacity;

    public InputActionAsset InputActions => inputActions;

    public CarryableItem SelectedItem =>
        selectedItemIndex >= 0 &&
        selectedItemIndex < carriedItems.Count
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
            // Allows access before this component's Awake has run.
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
                "PlayerInventory requires FirstPersonController to provide " +
                "an Input Actions asset and a valid Camera Transform.",
                this
            );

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
                "Input actions asset must have Player/Interact, " +
                "Player/Drop, and Player/CycleItems actions.",
                this
            );

            enabled = false;
            return;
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

        UpdateSelectedItemView(HeldAnimation.None);
    }

    private void OnDisable()
    {
        interactAction?.Disable();
        dropAction?.Disable();
        cycleItemsAction?.Disable();

        FinishHeldPresentation();

        if (overlayVolume != null)
            overlayVolume.enabled = false;
    }

    private void Update()
    {
        if (!initialized || cameraTransform == null)
            return;

        RemoveMissingItems();

        if (playerController.PowersMenuOpen || Time.timeScale <= 0f)
            return;

        CycleSelectedItem();

        if (SelectedItem != null && dropAction.WasPressedThisFrame())
        {
            DropSelectedItem();
            return;
        }

        if (interactAction.WasPressedThisFrame())
            TryInteract();
    }

    private void LateUpdate()
    {
        if (!initialized || cameraTransform == null)
            return;

        // Apply presentation after normal Update camera movement.
        UpdateHeldPresentation();
    }

    private void TryInteract()
    {
        if (!Physics.Raycast(
                cameraTransform.position,
                cameraTransform.forward,
                out RaycastHit hit,
                interactDistance,
                interactLayers,
                QueryTriggerInteraction.Collide))
        {
            return;
        }

        CarryableItem selected = SelectedItem;

        if (selected != null)
        {
            PlacementSpot spot =
                hit.collider.GetComponentInParent<PlacementSpot>();

            if (spot != null)
            {
                // Release presentation before placement can change parenting.
                FinishHeldPresentation();

                if (spot.TryPlace(selected))
                {
                    RemoveSelectedItem();

                    PlayFeedback(placementClip);
                    onItemPlaced?.Invoke();
                    return;
                }

                // Placement failed: resume presenting the selected item.
                UpdateSelectedItemView(HeldAnimation.None);
            }
        }

        CarryableItem item =
            hit.collider.GetComponentInParent<CarryableItem>();

        if (item == null || carriedItems.Contains(item))
            return;

        // Only report capacity feedback when looking at a carryable item.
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

        // Preserve the original world pose before ShowInHand reparents it.
        Vector3 startPosition = item.transform.position;
        Quaternion startRotation = item.transform.rotation;

        carriedItems.Add(item);
        selectedItemIndex = carriedItems.Count - 1;

        UpdateSelectedItemView(
            HeldAnimation.Pickup,
            startPosition,
            startRotation
        );

        PlayFeedback(pickupClip);
        onItemPickedUp?.Invoke();
    }

    private void DropSelectedItem()
    {
        CarryableItem item = SelectedItem;

        if (item == null)
            return;

        Vector3 dropPosition = GetDropPosition();

        // Essential: release the transform reference BEFORE Drop.
        // Otherwise a subsequent inventory refresh could overwrite
        // the dropped item's new world position.
        FinishHeldPresentation();

        item.Drop(dropPosition);
        RemoveSelectedItem();

        PlayFeedback(dropClip);
        onItemDropped?.Invoke();
    }

    private Vector3 GetDropPosition()
    {
        Vector3 origin = cameraTransform.position;

        Vector3 desiredPosition =
            origin +
            cameraTransform.forward * dropForwardDistance -
            Vector3.up * dropDownOffset;

        Vector3 displacement = desiredPosition - origin;
        float distance = displacement.magnitude;

        if (distance <= 0.001f)
            return desiredPosition;

        Vector3 direction = displacement / distance;

        if (Physics.SphereCast(
                origin,
                dropClearanceRadius,
                direction,
                out RaycastHit hit,
                distance,
                dropObstacleLayers,
                QueryTriggerInteraction.Ignore))
        {
            // SphereCast distance already accounts for the sphere radius.
            float safeDistance = Mathf.Max(
                0f,
                hit.distance - dropSurfacePadding
            );

            return origin + direction * safeDistance;
        }

        return desiredPosition;
    }

    private void CycleSelectedItem()
    {
        if (selectedItemIndex < 0 || carriedItems.Count <= 1)
            return;

        float scroll = cycleItemsAction.ReadValue<Vector2>().y;

        if (Mathf.Abs(scroll) <= 0.1f)
            return;

        int direction = scroll > 0f ? -1 : 1;

        selectedItemIndex =
            (selectedItemIndex + direction + carriedItems.Count) %
            carriedItems.Count;

        UpdateSelectedItemView(HeldAnimation.Switch);

        PlayFeedback(switchClip);
        onItemSwitched?.Invoke();
    }

    private void RemoveSelectedItem()
    {
        if (selectedItemIndex < 0 ||
            selectedItemIndex >= carriedItems.Count)
        {
            return;
        }

        carriedItems.RemoveAt(selectedItemIndex);

        selectedItemIndex = carriedItems.Count == 0
            ? -1
            : Mathf.Min(selectedItemIndex, carriedItems.Count - 1);

        UpdateSelectedItemView(HeldAnimation.Switch);
    }

    private void RemoveMissingItems()
    {
        bool changed = false;

        // Preserve selection when an earlier inventory item is destroyed.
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

        UpdateSelectedItemView(HeldAnimation.Switch);
    }

    private void UpdateSelectedItemView(
        HeldAnimation animation,
        Vector3 pickupPosition = default,
        Quaternion pickupRotation = default)
    {
        FinishHeldPresentation();

        for (int i = 0; i < carriedItems.Count; i++)
        {
            CarryableItem item = carriedItems[i];

            if (item == null)
                continue;

            if (i == selectedItemIndex)
            {
                item.ShowInHand(
                    cameraTransform,
                    heldLocalPosition,
                    heldLocalEulerAngles
                );
            }
            else
            {
                item.Stow();
            }
        }

        CarryableItem selected = SelectedItem;

        if (selected == null)
            return;

        presentedItem = selected;

        Transform itemTransform = selected.transform;

        heldBasePosition = itemTransform.localPosition;
        heldBaseRotation = itemTransform.localRotation;
        heldBaseScale = itemTransform.localScale;

        heldAnimation = animation;
        animationTime = 0f;

        pickupStartWorldPosition = pickupPosition;
        pickupStartWorldRotation = pickupRotation;

        ResetSway();

        // Apply the initial pose immediately to avoid a teleport frame.
        ApplyHeldPose();
    }

    private void UpdateHeldPresentation()
    {
        if (presentedItem == null)
            return;

        // Never manipulate an item that is no longer selected.
        if (presentedItem != SelectedItem)
        {
            presentedItem = null;
            heldAnimation = HeldAnimation.None;
            animationTime = 0f;
            return;
        }

        bool menuOpen = playerController.PowersMenuOpen;
        float dt = menuOpen ? 0f : Time.deltaTime;

        UpdateSway(dt);

        if (heldAnimation != HeldAnimation.None)
        {
            animationTime += dt;

            float duration = heldAnimation == HeldAnimation.Pickup
                ? pickupDuration
                : switchDuration;

            if (animationTime >= Mathf.Max(0.05f, duration))
                heldAnimation = HeldAnimation.None;
        }

        ApplyHeldPose();
    }

    private void ApplyHeldPose()
    {
        if (presentedItem == null)
            return;

        Transform itemTransform = presentedItem.transform;
        Transform parent = itemTransform.parent;

        Vector3 position = heldBasePosition;
        Quaternion rotation = heldBaseRotation;
        float pulse = 0f;

        if (heldAnimation == HeldAnimation.Pickup)
        {
            float t = Mathf.Clamp01(
                animationTime / Mathf.Max(0.05f, pickupDuration)
            );

            float travelFraction =
                Mathf.Clamp(pickupTravelFraction, 0.5f, 0.95f);

            if (t < travelFraction)
            {
                float travelT = t / travelFraction;
                float easedT = Mathf.SmoothStep(0f, 1f, travelT);

                // Recalculate the destination as the camera moves.
                Vector3 targetWorldPosition = parent != null
                    ? parent.TransformPoint(heldBasePosition)
                    : heldBasePosition;

                Quaternion targetWorldRotation = parent != null
                    ? parent.rotation * heldBaseRotation
                    : heldBaseRotation;

                Vector3 worldPosition = Vector3.Lerp(
                    pickupStartWorldPosition,
                    targetWorldPosition,
                    easedT
                );

                // A smooth arc with zero extra displacement at each end.
                float arc = Mathf.Sin(travelT * Mathf.PI);
                arc *= arc;

                worldPosition +=
                    Vector3.up * (arc * pickupArcHeight);

                Quaternion worldRotation = Quaternion.Slerp(
                    pickupStartWorldRotation,
                    targetWorldRotation,
                    easedT
                );

                worldRotation *= Quaternion.Euler(
                    pickupTilt * arc
                );

                position = parent != null
                    ? parent.InverseTransformPoint(worldPosition)
                    : worldPosition;

                rotation = parent != null
                    ? Quaternion.Inverse(parent.rotation) * worldRotation
                    : worldRotation;
            }
            else
            {
                float landingT =
                    (t - travelFraction) / (1f - travelFraction);

                // Soft landing bounce with zero velocity at both ends.
                float bounce = Mathf.Sin(landingT * Mathf.PI);
                bounce *= bounce;

                position +=
                    Vector3.up * (pickupLandingBounce * bounce);

                pulse = bounce;
            }
        }
        else if (heldAnimation == HeldAnimation.Switch)
        {
            float t = Mathf.Clamp01(
                animationTime / Mathf.Max(0.05f, switchDuration)
            );

            float easedT = Mathf.SmoothStep(0f, 1f, t);
            float remaining = 1f - easedT;

            pulse = Mathf.Sin(t * Mathf.PI);
            pulse *= pulse;

            position += switchStartOffset * remaining;
            position += Vector3.up * (switchPopHeight * pulse);

            rotation *= Quaternion.Euler(
                switchStartEuler * remaining
            );
        }

        // Gradually introduce sway during pickup.
        float swayWeight = heldAnimation == HeldAnimation.Pickup
            ? Mathf.SmoothStep(
                0f,
                1f,
                Mathf.Clamp01(
                    animationTime / Mathf.Max(0.05f, pickupDuration)
                )
            )
            : 1f;

        itemTransform.localPosition =
            position + swayPosition * swayWeight;

        itemTransform.localRotation =
            rotation * Quaternion.Euler(swayEuler * swayWeight);

        itemTransform.localScale =
            heldBaseScale * (1f + scalePulse * pulse);
    }

    private void UpdateSway(float dt)
    {
        Quaternion currentRotation = cameraTransform.rotation;

        Quaternion delta =
            Quaternion.Inverse(previousCameraRotation) * currentRotation;

        previousCameraRotation = currentRotation;

        // Keep tracking the camera during pause without advancing sway.
        if (dt <= 0f)
            return;

        Vector3 targetPosition = Vector3.zero;
        Vector3 targetEuler = Vector3.zero;

        if (enableSway)
        {
            Vector3 angles = delta.eulerAngles;

            float pitch = Mathf.DeltaAngle(0f, angles.x);
            float yaw = Mathf.DeltaAngle(0f, angles.y);

            // Normalize to a 60 FPS reference so strength is less
            // dependent on frame rate.
            float frameNormalization =
                1f / Mathf.Max(dt * 60f, 0.001f);

            pitch *= frameNormalization;
            yaw *= frameNormalization;

            targetPosition = Vector3.ClampMagnitude(
                new Vector3(-yaw, pitch, 0f) * swayPositionAmount,
                maxSwayPosition
            );

            targetEuler = new Vector3(
                Mathf.Clamp(
                    -pitch * swayRotationAmount,
                    -maxSwayRotation,
                    maxSwayRotation
                ),
                Mathf.Clamp(
                    yaw * swayRotationAmount,
                    -maxSwayRotation,
                    maxSwayRotation
                ),
                Mathf.Clamp(
                    -yaw * swayRotationAmount * 0.5f,
                    -maxSwayRotation,
                    maxSwayRotation
                )
            );
        }

        float blend = 1f - Mathf.Exp(-swayResponsiveness * dt);

        swayPosition = Vector3.Lerp(
            swayPosition,
            targetPosition,
            blend
        );

        swayEuler = Vector3.Lerp(
            swayEuler,
            targetEuler,
            blend
        );
    }

    private void ResetSway()
    {
        swayPosition = Vector3.zero;
        swayEuler = Vector3.zero;

        if (cameraTransform != null)
            previousCameraRotation = cameraTransform.rotation;
    }

    private void FinishHeldPresentation()
    {
        CarryableItem previousItem = presentedItem;

        // Release ownership first. Inventory refreshes must not restore
        // an item's old hand-space transform after it is dropped/placed.
        presentedItem = null;
        heldAnimation = HeldAnimation.None;
        animationTime = 0f;

        if (previousItem != null)
        {
            Transform itemTransform = previousItem.transform;

            itemTransform.localPosition = heldBasePosition;
            itemTransform.localRotation = heldBaseRotation;
            itemTransform.localScale = heldBaseScale;
        }

        ResetSway();
    }

    private void PlayFeedback(AudioClip clip)
    {
        if (feedbackSource == null || clip == null)
            return;

        feedbackSource.PlayOneShot(clip, feedbackVolume);
    }

    public List<string> GetCarriedItemIds()
    {
        var ids = new List<string>(carriedItems.Count);

        foreach (CarryableItem item in carriedItems)
        {
            if (item != null)
                ids.Add(item.PersistentId);
        }

        return ids;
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
        FinishHeldPresentation();
        carriedItems.Clear();

        if (itemIds != null && itemsById != null)
        {
            foreach (string itemId in itemIds)
            {
                if (carriedItems.Count >= InventoryCapacity)
                    break;

                if (string.IsNullOrEmpty(itemId))
                    continue;

                if (itemsById.TryGetValue(itemId, out CarryableItem item) &&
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
            : Mathf.Clamp(savedSelectedIndex, 0, carriedItems.Count - 1);

        // Save restoration should not replay pickup feedback.
        UpdateSelectedItemView(HeldAnimation.None);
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
                "Add a 'HeldItemOverlay' layer in Project Settings > " +
                "Tags and Layers to enable held item rendering through walls.",
                this
            );

            return;
        }

        GameObject passObject =
            new GameObject("Held Item Overlay Pass");

        passObject.transform.SetParent(transform, false);

        overlayVolume = passObject.AddComponent<CustomPassVolume>();
        overlayVolume.isGlobal = true;
        overlayVolume.injectionPoint =
            CustomPassInjectionPoint.BeforePostProcess;

        HeldItemOverlayPass overlayPass =
            overlayVolume.AddPassOfType<HeldItemOverlayPass>();

        overlayPass.layerMask = 1 << overlayLayer;
    }
}