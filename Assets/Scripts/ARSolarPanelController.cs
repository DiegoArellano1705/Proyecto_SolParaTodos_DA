using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;
using UnityEngine.Rendering;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
using Unity.XR.CoreUtils;
#if UNITY_ANDROID
using UnityEngine.Android;
#endif

/// <summary>
/// Controlador completo del modo Realidad Aumentada (AR Foundation + ARCore) para "Sol Para Todos":
/// 1. Abre la cámara del dispositivo y escanea el logo oficial de Sol Para Todos (ARTrackedImageManager).
/// 2. Al detectar el logo, habilita la detección de superficies horizontales (piso o mesa) y muestra
///    el botón "Colocar Celda Solar" junto con una retícula guía en la superficie.
/// 3. Al colocar la celda solar, habilita el deslizador vertical "Ver Capas (0% - 100%)" y las 4
///    etiquetas flotantes interactivas para inspeccionar cada capa igual que en la escena 3D.
/// </summary>
public class ARSolarPanelController : MonoBehaviour
{
    private enum ARFlowState
    {
        ScanningLogo,
        ChooseMode,
        ReadyToPlace,
        InspectingPanel,
        BlockLabMode
    }

    [Header("Referencias AR Foundation")]
    [SerializeField] private ARSession arSession;
    [SerializeField] private XROrigin xrOrigin;
    [SerializeField] private ARTrackedImageManager trackedImageManager;
    [SerializeField] private XRReferenceImageLibrary referenceImageLibrary;
    [SerializeField] private ARPlaneManager planeManager;
    [SerializeField] private ARRaycastManager raycastManager;
    [SerializeField] private Camera arCamera;

    [Header("Prefabs de los Elementos Solares")]
    [SerializeField] private GameObject solarPanelPrefab;
    [SerializeField] private GameObject inversorPrefab;
    [SerializeField] private GameObject bateriaPrefab;

    [Header("Materiales Oficiales (Inversor y Batería)")]
    [SerializeField] private Material matBlack;
    [SerializeField] private Material matWhitePlastic;
    [SerializeField] private Material matDisplay;

    [Tooltip("Escala del panel solar al colocarse sobre una mesa o el piso (metros).")]
    [SerializeField] private float placedPanelScale = 0.22f;

    [Header("Parámetros de Despiece de Capas")]
    [SerializeField] private float topDisplacement = 0.85f;
    [SerializeField] private float midDisplacement = 0.52f;
    [SerializeField] private float botDisplacement = 0.24f;
    [SerializeField] private Vector3 localSeparationAxis = new Vector3(0.63f, 0.77f, 0f);

    private ARFlowState currentState = ARFlowState.ScanningLogo;
    private readonly List<ARRaycastHit> raycastHits = new List<ARRaycastHit>();

    // Retícula visual sobre la superficie detectada
    private GameObject placementReticle;
    private Pose latestSurfacePose;
    private bool hasValidSurfaceHit = false;

    // Instancia colocada del panel solar y sus 4 capas
    private GameObject placedPanelInstance;
    private Vector3 placedSurfaceAnchor;
    private Transform mallaMetalica;
    private Transform panelCristal;
    private Transform celdaCaptadora;
    private Transform baseChasis;
    private Vector3 initialTopPos;
    private Vector3 initialMidPos;
    private Vector3 initialBotPos;
    private readonly Renderer[] layerRenderers = new Renderer[4];
    private readonly RectTransform[] layerBadgeRects = new RectTransform[4];

    // Referencias de UI generadas dinámicamente
    private Canvas arCanvas;
    private Text statusBannerText;
    private Image statusBannerBg;
    private GameObject scanFrameOverlay;
    private GameObject modeMenuOverlay;
    private GameObject switchModesButtonGO;
    private GameObject placeButtonGO;
    private Button placeButton;
    private Text placeButtonText;
    private GameObject repositionButtonGO;
    private GameObject layersPanelRight;
    private Slider layersSlider;
    private Text layersPercentText;
    private GameObject labelsContainer;

    // Controlador de la segunda funcionalidad AR: Laboratorio Interactivo de Armado
    private ARBlockLabController blockLabController;

    // Sprites y fuentes
    private Font boldFont;
    private Font regFont;
    private Sprite pillSprite;
    private Sprite knobSprite;

    // Control de rotación táctil con 1 dedo al inspeccionar el panel
    private bool isDraggingSlider = false;
    private bool wasPointerDown = false;
    private Vector2 lastPointerPos;
    private float sceneEnterTime = 0f;

    private static readonly string[] LayerTitles =
    {
        "1. Malla Metálica  —  Protección Superior",
        "2. Panel de Cristal  —  Vidrio Templado Translúcido",
        "3. Celda Solar Captadora  —  Silicio Fotovoltaico",
        "4. Base / Chasis del Panel  —  Soporte Estructural"
    };

    private static readonly Color[] LayerAccentColors =
    {
        new Color(0.30f, 0.88f, 1.00f, 1f),
        new Color(0.70f, 0.94f, 1.00f, 1f),
        new Color(1.00f, 0.82f, 0.25f, 1f),
        new Color(0.82f, 0.88f, 0.94f, 1f)
    };

    private void Awake()
    {
        sceneEnterTime = Time.unscaledTime;
        Screen.orientation = ScreenOrientation.LandscapeLeft;
        Screen.autorotateToPortrait = false;
        Screen.autorotateToPortraitUpsideDown = false;
        Screen.autorotateToLandscapeLeft = true;
        Screen.autorotateToLandscapeRight = true;
        Application.targetFrameRate = 60;

#if UNITY_ANDROID && !UNITY_EDITOR
        if (!Permission.HasUserAuthorizedPermission(Permission.Camera))
        {
            Permission.RequestUserPermission(Permission.Camera);
        }
#endif

        ResolveARReferences();
        EnsureTrackedImageLibraryBound();
        EnsureEventSystem();
        InitResources();
        BuildARUI();
        CreatePlacementReticle();

        // Inicializar el Laboratorio Interactivo de Armado (segunda funcionalidad AR)
        blockLabController = GetComponent<ARBlockLabController>();
        if (blockLabController == null) blockLabController = gameObject.AddComponent<ARBlockLabController>();
        blockLabController.Initialize(
            raycastManager,
            planeManager,
            arCamera,
            arCanvas,
            boldFont,
            regFont,
            pillSprite,
            knobSprite,
            solarPanelPrefab,
            inversorPrefab,
            bateriaPrefab,
            matBlack,
            matWhitePlastic,
            matDisplay,
            UpdateStatusBanner);
    }

    private void EnsureTrackedImageLibraryBound()
    {
        if (trackedImageManager != null && referenceImageLibrary != null)
        {
            if (trackedImageManager.referenceLibrary == null)
            {
                trackedImageManager.referenceLibrary = referenceImageLibrary;
            }
            if (!trackedImageManager.enabled)
            {
                trackedImageManager.enabled = true;
            }
        }
    }

    private void OnEnable()
    {
        if (trackedImageManager != null)
        {
            trackedImageManager.trackablesChanged.AddListener(OnTrackedImagesChanged);
        }
    }

    private void OnDisable()
    {
        if (trackedImageManager != null)
        {
            trackedImageManager.trackablesChanged.RemoveListener(OnTrackedImagesChanged);
        }
    }

    private void Start()
    {
        SetFlowState(ARFlowState.ScanningLogo);
    }

    private void Update()
    {
        if (currentState == ARFlowState.ReadyToPlace)
        {
            UpdateSurfacePlacementReticle();
        }
        else if (currentState == ARFlowState.InspectingPanel)
        {
            HandlePanelRotationAndSliderTouch();
        }
    }

    private void LateUpdate()
    {
        if (currentState == ARFlowState.InspectingPanel && placedPanelInstance != null)
        {
            UpdateFloatingLayerLabels();
        }
    }

    private void ResolveARReferences()
    {
        if (arSession == null) arSession = FindAnyObjectByType<ARSession>();
        if (xrOrigin == null) xrOrigin = FindAnyObjectByType<XROrigin>();
        if (trackedImageManager == null) trackedImageManager = FindAnyObjectByType<ARTrackedImageManager>();
        if (planeManager == null) planeManager = FindAnyObjectByType<ARPlaneManager>();
        if (raycastManager == null) raycastManager = FindAnyObjectByType<ARRaycastManager>();
        if (arCamera == null) arCamera = xrOrigin != null && xrOrigin.Camera != null ? xrOrigin.Camera : Camera.main;
    }

    private void EnsureEventSystem()
    {
        EventSystem es = FindAnyObjectByType<EventSystem>();
        if (es == null)
        {
            GameObject esGO = new GameObject("EventSystem");
            es = esGO.AddComponent<EventSystem>();
        }

        StandaloneInputModule legacy = es.GetComponent<StandaloneInputModule>();
        if (legacy != null) Destroy(legacy);

        InputSystemUIInputModule uiModule = es.GetComponent<InputSystemUIInputModule>();
        if (uiModule == null)
        {
            uiModule = es.gameObject.AddComponent<InputSystemUIInputModule>();
        }
        uiModule.AssignDefaultActions();
    }

    private void InitResources()
    {
        boldFont = AppFlowManager.ModernFontBold;
        regFont = AppFlowManager.ModernFontRegular;
        if (boldFont == null)
        {
            boldFont = Font.CreateDynamicFontFromOSFont(new[] { "Roboto Medium", "Segoe UI Bold", "Arial" }, 26);
        }
        if (regFont == null)
        {
            regFont = Font.CreateDynamicFontFromOSFont(new[] { "Roboto", "Segoe UI", "Arial" }, 20);
        }
        Font fallback = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (boldFont == null) boldFont = fallback;
        if (regFont == null) regFont = fallback;

        pillSprite = AppFlowManager.RuntimeGlassPillSprite != null ? AppFlowManager.RuntimeGlassPillSprite : CreatePillSprite();
        knobSprite = AppFlowManager.RuntimeCircleKnobSprite != null ? AppFlowManager.RuntimeCircleKnobSprite : CreateCircleSprite();
    }

    // ========================================================================
    // ESTADOS DEL FLUJO AR (1. LOGO -> 2. SUPERFICIE -> 3. DESPIECE DE CAPAS)
    // ========================================================================

    private void OnTrackedImagesChanged(ARTrackablesChangedEventArgs<ARTrackedImage> args)
    {
        if (currentState != ARFlowState.ScanningLogo) return;

        foreach (ARTrackedImage img in args.added)
        {
            if (img != null && img.trackingState != TrackingState.None)
            {
                OnLogoRecognized();
                return;
            }
        }

        foreach (ARTrackedImage img in args.updated)
        {
            if (img != null && img.trackingState == TrackingState.Tracking)
            {
                OnLogoRecognized();
                return;
            }
        }
    }

    private void OnLogoRecognized()
    {
        if (currentState != ARFlowState.ScanningLogo) return;
        SetFlowState(ARFlowState.ChooseMode);
    }

    public void OnSelectAnatomyModeClicked()
    {
        if (blockLabController != null) blockLabController.SetLabActive(false);
        SetFlowState(placedPanelInstance != null && placedPanelInstance.activeSelf
            ? ARFlowState.InspectingPanel
            : ARFlowState.ReadyToPlace);
    }

    public void OnSelectBlockLabModeClicked()
    {
        if (placedPanelInstance != null) placedPanelInstance.SetActive(false);
        SetFlowState(ARFlowState.BlockLabMode);
        if (blockLabController != null) blockLabController.SetLabActive(true);
    }

    public void OnOpenModeMenuClicked()
    {
        if (blockLabController != null) blockLabController.SetLabActive(false);
        if (placedPanelInstance != null) placedPanelInstance.SetActive(false);
        SetFlowState(ARFlowState.ChooseMode);
    }

    private void SetFlowState(ARFlowState nextState)
    {
        currentState = nextState;

        if (scanFrameOverlay != null) scanFrameOverlay.SetActive(nextState == ARFlowState.ScanningLogo);
        if (modeMenuOverlay != null) modeMenuOverlay.SetActive(nextState == ARFlowState.ChooseMode);
        if (switchModesButtonGO != null)
        {
            switchModesButtonGO.SetActive(
                nextState == ARFlowState.ReadyToPlace ||
                nextState == ARFlowState.InspectingPanel ||
                nextState == ARFlowState.BlockLabMode);
        }
        if (placeButtonGO != null) placeButtonGO.SetActive(nextState == ARFlowState.ReadyToPlace);
        if (repositionButtonGO != null) repositionButtonGO.SetActive(nextState == ARFlowState.InspectingPanel);
        if (layersPanelRight != null) layersPanelRight.SetActive(nextState == ARFlowState.InspectingPanel);
        if (labelsContainer != null) labelsContainer.SetActive(nextState == ARFlowState.InspectingPanel);

        if (placementReticle != null && nextState != ARFlowState.ReadyToPlace)
        {
            placementReticle.SetActive(false);
        }

        if (planeManager != null)
        {
            bool detectAndShowPlanes = (nextState == ARFlowState.ReadyToPlace || nextState == ARFlowState.BlockLabMode);
            planeManager.enabled = detectAndShowPlanes;
            foreach (ARPlane plane in planeManager.trackables)
            {
                if (plane != null) plane.gameObject.SetActive(detectAndShowPlanes);
            }
        }

        switch (nextState)
        {
            case ARFlowState.ScanningLogo:
                UpdateStatusBanner("📷 Apunta la cámara al logo de Sol Para Todos", new Color(0.06f, 0.16f, 0.28f, 0.90f));
                break;

            case ARFlowState.ChooseMode:
                UpdateStatusBanner("✅ ¡Logo detectado! Elige una experiencia de Realidad Aumentada", new Color(0.05f, 0.28f, 0.22f, 0.94f));
                break;

            case ARFlowState.ReadyToPlace:
                UpdateStatusBanner("🧩 Examinación de Anatomía • Apunta a una mesa o piso liso y pulsa Colocar", new Color(0.05f, 0.26f, 0.20f, 0.92f));
                break;

            case ARFlowState.InspectingPanel:
                UpdateStatusBanner("🧩 Examinación de Anatomía • Usa el deslizador derecho para separar capas", new Color(0.06f, 0.18f, 0.30f, 0.90f));
                break;

            case ARFlowState.BlockLabMode:
                // El banner lo gestiona ARBlockLabController
                break;
        }
    }

    private void UpdateStatusBanner(string msg, Color bgColor)
    {
        if (statusBannerText != null) statusBannerText.text = msg;
        if (statusBannerBg != null) statusBannerBg.color = bgColor;
    }

    private void UpdateSurfacePlacementReticle()
    {
        if (raycastManager == null || arCamera == null) return;

        Vector2 screenCenter = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
        raycastHits.Clear();

        if (raycastManager.Raycast(screenCenter, raycastHits, TrackableType.PlaneWithinPolygon))
        {
            hasValidSurfaceHit = true;
            latestSurfacePose = raycastHits[0].pose;

            if (placementReticle != null)
            {
                placementReticle.SetActive(true);
                placementReticle.transform.position = latestSurfacePose.position + Vector3.up * 0.005f;
                Vector3 camForward = arCamera.transform.forward;
                camForward.y = 0f;
                if (camForward.sqrMagnitude > 0.001f)
                {
                    placementReticle.transform.rotation = Quaternion.LookRotation(camForward.normalized, Vector3.up);
                }
            }

            if (placeButtonText != null)
            {
                placeButtonText.text = "☀️ Colocar Celda Solar Aquí";
            }
        }
        else
        {
            hasValidSurfaceHit = false;
            if (placementReticle != null) placementReticle.SetActive(false);

            if (placeButtonText != null)
            {
                placeButtonText.text = "🔍 Buscando superficie lisa (mesa/piso)...";
            }
        }
    }

    public void OnPlacePanelButtonClicked()
    {
        if (currentState != ARFlowState.ReadyToPlace) return;

        if (!hasValidSurfaceHit)
        {
            // Fallback útil en Editor o si el usuario mueve rápido: si estamos en Editor, colocar frente a cámara
#if UNITY_EDITOR
            if (arCamera != null)
            {
                latestSurfacePose = new Pose(
                    arCamera.transform.position + arCamera.transform.forward * 1.2f - Vector3.up * 0.25f,
                    Quaternion.identity);
                hasValidSurfaceHit = true;
            }
            else
            {
                return;
            }
#else
            UpdateStatusBanner("⚠️ Mueve lentamente el celular sobre la mesa o el piso hasta ver el círculo cian", new Color(0.32f, 0.20f, 0.04f, 0.94f));
            return;
#endif
        }

        SpawnOrMoveSolarPanel(latestSurfacePose.position);
        SetFlowState(ARFlowState.InspectingPanel);
    }

    public void OnRepositionButtonClicked()
    {
        if (placedPanelInstance != null)
        {
            placedPanelInstance.SetActive(false);
        }
        if (layersSlider != null)
        {
            layersSlider.SetValueWithoutNotify(0f);
            OnLayersSliderChanged(0f);
        }
        SetFlowState(ARFlowState.ReadyToPlace);
    }

    public void OnBackToCourtyardClicked()
    {
        // Evitar que un toque residual al entrar desde SampleScene dispare el botón de regreso
        if (Time.unscaledTime - sceneEnterTime < 0.8f) return;

        AppFlowManager.SkipIntroOnNextLoad = true;
        SceneManager.LoadScene("SampleScene");
    }

    private void SpawnOrMoveSolarPanel(Vector3 worldPos)
    {
        if (solarPanelPrefab == null)
        {
            Debug.LogError("[ARSolarPanelController] No hay Prefab de CeldaFotovoltaica asignado.");
            return;
        }

        if (placedPanelInstance == null)
        {
            placedPanelInstance = Instantiate(solarPanelPrefab, worldPos, Quaternion.identity);
            placedPanelInstance.name = "AR_CeldaFotovoltaica";
            placedPanelInstance.transform.localScale = Vector3.one * placedPanelScale;

            // Desactivar cualquier PanelExploder heredado del prefab para evitar conflictos de UI
            PanelExploder existingExploder = placedPanelInstance.GetComponentInChildren<PanelExploder>(true);
            if (existingExploder != null) existingExploder.enabled = false;

            BindPanelLayers(placedPanelInstance.transform);
        }
        else
        {
            placedPanelInstance.SetActive(true);
            placedPanelInstance.transform.position = worldPos;
        }

        // Asegurar capas en 0% antes de medir bounds para centrar al milímetro sobre el círculo azul
        if (layersSlider != null)
        {
            layersSlider.SetValueWithoutNotify(0f);
        }
        OnLayersSliderChanged(0f);

        // Orientar el panel hacia el usuario manteniendo la base apoyada sobre el plano horizontal
        if (arCamera != null)
        {
            Vector3 dirToUser = arCamera.transform.position - worldPos;
            dirToUser.y = 0f;
            if (dirToUser.sqrMagnitude > 0.001f)
            {
                // En el prefab CeldaFotovoltaica, la cara frontal de la celda apunta hacia +X local
                Quaternion lookUser = Quaternion.LookRotation(dirToUser.normalized, Vector3.up);
                placedPanelInstance.transform.rotation = lookUser * Quaternion.Euler(0f, -90f, 0f);
            }
        }

        // Centrar exactamente X, Y y Z del panel sobre el centro del círculo azul (corrige pivote desplazado del FBX)
        AlignPanelToSurfaceCenter(placedPanelInstance, worldPos);
        placedSurfaceAnchor = worldPos;
    }

    private void AlignPanelToSurfaceCenter(GameObject panelGO, Vector3 targetSurfacePos)
    {
        Renderer[] renderers = panelGO.GetComponentsInChildren<Renderer>(true);
        if (renderers == null || renderers.Length == 0) return;

        Bounds combined = renderers[0].bounds;
        for (int i = 1; i < renderers.Length; i++)
        {
            if (renderers[i] != null) combined.Encapsulate(renderers[i].bounds);
        }

        float deltaX = targetSurfacePos.x - combined.center.x;
        float deltaY = targetSurfacePos.y - combined.min.y;
        float deltaZ = targetSurfacePos.z - combined.center.z;
        panelGO.transform.position += new Vector3(deltaX, deltaY, deltaZ);
    }

    private void BindPanelLayers(Transform root)
    {
        mallaMetalica = root.Find("MallaMetalicaPanel");
        panelCristal = root.Find("PanelCristal_PanelSolar");
        if (panelCristal == null) panelCristal = root.Find("PanelSolar");
        celdaCaptadora = root.Find("CeldaSolar");
        baseChasis = root.Find("BaseChasisPanelSolar");

        // Asegurar transparencia nítida en el cristal del panel en AR
        if (panelCristal != null)
        {
            MeshRenderer mr = panelCristal.GetComponent<MeshRenderer>();
            if (mr != null)
            {
                mr.shadowCastingMode = ShadowCastingMode.Off;
                if (mr.sharedMaterial != null && mr.sharedMaterial.HasProperty("_BaseColor"))
                {
                    Material matCopy = new Material(mr.sharedMaterial);
                    matCopy.SetColor("_BaseColor", new Color(0.55f, 0.88f, 1.0f, 0.30f));
                    mr.material = matCopy;
                }
            }
        }

        if (mallaMetalica != null)
        {
            initialTopPos = mallaMetalica.localPosition;
            layerRenderers[0] = mallaMetalica.GetComponent<Renderer>();
        }
        if (panelCristal != null)
        {
            initialMidPos = panelCristal.localPosition;
            layerRenderers[1] = panelCristal.GetComponent<Renderer>();
        }
        if (celdaCaptadora != null)
        {
            initialBotPos = celdaCaptadora.localPosition;
            layerRenderers[2] = celdaCaptadora.GetComponent<Renderer>();
        }
        if (baseChasis != null)
        {
            layerRenderers[3] = baseChasis.GetComponent<Renderer>();
        }
    }

    private void OnLayersSliderChanged(float value)
    {
        float p = Mathf.Clamp01(value);
        Vector3 axis = localSeparationAxis.normalized;

        if (mallaMetalica != null) mallaMetalica.localPosition = initialTopPos + axis * (topDisplacement * p);
        if (panelCristal != null) panelCristal.localPosition = initialMidPos + axis * (midDisplacement * p);
        if (celdaCaptadora != null) celdaCaptadora.localPosition = initialBotPos + axis * (botDisplacement * p);

        if (layersPercentText != null)
        {
            layersPercentText.text = $"Ver Capas\n{Mathf.RoundToInt(p * 100f)}%";
        }
    }

    private void HandlePanelRotationAndSliderTouch()
    {
        if (placedPanelInstance == null) return;

        bool isPressed = false;
        Vector2 pointerPos = Vector2.zero;

        if (Touchscreen.current != null && Touchscreen.current.primaryTouch.press.isPressed)
        {
            isPressed = true;
            pointerPos = Touchscreen.current.primaryTouch.position.ReadValue();
        }
        else if (Mouse.current != null && Mouse.current.leftButton.isPressed)
        {
            isPressed = true;
            pointerPos = Mouse.current.position.ReadValue();
        }

        if (isPressed && !wasPointerDown)
        {
            isDraggingSlider = IsPointNearRect(layersSlider != null ? layersSlider.GetComponent<RectTransform>() : null, pointerPos, 45f);
            lastPointerPos = pointerPos;
        }
        else if (isPressed && wasPointerDown)
        {
            if (!isDraggingSlider && !IsPointNearRect(repositionButtonGO != null ? repositionButtonGO.GetComponent<RectTransform>() : null, pointerPos, 15f))
            {
                float dx = pointerPos.x - lastPointerPos.x;
                placedPanelInstance.transform.RotateAround(placedSurfaceAnchor, Vector3.up, -dx * 0.35f);
            }
            lastPointerPos = pointerPos;
        }
        else if (!isPressed)
        {
            isDraggingSlider = false;
        }

        wasPointerDown = isPressed;
    }

    private bool IsPointNearRect(RectTransform rt, Vector2 screenPos, float pad)
    {
        if (rt == null || !rt.gameObject.activeInHierarchy) return false;
        Vector3[] corners = new Vector3[4];
        rt.GetWorldCorners(corners);
        return screenPos.x >= corners[0].x - pad && screenPos.x <= corners[2].x + pad &&
               screenPos.y >= corners[0].y - pad && screenPos.y <= corners[2].y + pad;
    }

    private void UpdateFloatingLayerLabels()
    {
        if (arCamera == null || labelsContainer == null) return;

        Transform[] targets = { mallaMetalica, panelCristal, celdaCaptadora, baseChasis };
        float[] placedScreenY = new float[4];

        for (int i = 0; i < 4; i++)
        {
            RectTransform badge = layerBadgeRects[i];
            if (badge == null) continue;

            Vector3 worldPoint;
            if (layerRenderers[i] != null)
            {
                worldPoint = layerRenderers[i].bounds.center;
            }
            else if (targets[i] != null)
            {
                worldPoint = targets[i].position;
            }
            else
            {
                badge.gameObject.SetActive(false);
                continue;
            }

            Vector3 sp = arCamera.WorldToScreenPoint(worldPoint);
            if (sp.z < 0.05f)
            {
                badge.gameObject.SetActive(false);
                continue;
            }

            // Evitar superposición vertical entre etiquetas cuando las capas están juntas
            float finalY = sp.y;
            for (int prev = 0; prev < i; prev++)
            {
                if (Mathf.Abs(finalY - placedScreenY[prev]) < 36f)
                {
                    finalY = placedScreenY[prev] - 38f;
                }
            }
            placedScreenY[i] = finalY;

            badge.gameObject.SetActive(true);
            badge.position = new Vector3(
                Mathf.Clamp(sp.x, 165f, Screen.width - 210f),
                Mathf.Clamp(finalY, 95f, Screen.height - 95f),
                0f);
        }
    }

    // ========================================================================
    // CONSTRUCCIÓN DE RETÍCULA Y HUD AR FROSTED GLASS
    // ========================================================================

    private void CreatePlacementReticle()
    {
        placementReticle = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        placementReticle.name = "AR_PlacementReticle";
        Destroy(placementReticle.GetComponent<Collider>());
        placementReticle.transform.localScale = new Vector3(0.26f, 0.002f, 0.26f);

        MeshRenderer mr = placementReticle.GetComponent<MeshRenderer>();
        Shader unlit = Shader.Find("Universal Render Pipeline/Unlit");
        if (unlit == null) unlit = Shader.Find("Unlit/Color");
        Material mat = new Material(unlit);
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", new Color(0.0f, 0.85f, 1.0f, 0.72f));
        else mat.color = new Color(0.0f, 0.85f, 1.0f, 0.72f);
        mr.material = mat;
        mr.shadowCastingMode = ShadowCastingMode.Off;

        placementReticle.SetActive(false);
    }

    private void BuildARUI()
    {
        GameObject canvasGO = new GameObject("AR_HUD_Canvas");
        arCanvas = canvasGO.AddComponent<Canvas>();
        arCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
        arCanvas.sortingOrder = 10;

        CanvasScaler scaler = canvasGO.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        scaler.matchWidthOrHeight = 0.5f;

        canvasGO.AddComponent<GraphicRaycaster>();

        // 1. Botón Superior Izquierdo: "← Volver al Patio 3D"
        CreateGlassButton(
            canvasGO.transform,
            "Btn_BackTo3D",
            "← Volver al Patio 3D",
            new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(30f, -24f), new Vector2(250f, 54f),
            new Color(0.08f, 0.14f, 0.24f, 0.92f),
            new Color(0.0f, 0.84f, 1.0f, 0.85f),
            Color.white,
            OnBackToCourtyardClicked);

        // 1b. Botón Superior Derecho: "☰ Modos AR" (permite alternar entre Anatomía y Laboratorio de Armado)
        Button modesBtn = CreateGlassButton(
            canvasGO.transform,
            "Btn_ARModes",
            "☰ Modos AR",
            new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f),
            new Vector2(-30f, -24f), new Vector2(195f, 54f),
            new Color(0.08f, 0.18f, 0.30f, 0.92f),
            new Color(1.0f, 0.82f, 0.24f, 0.88f),
            new Color(1.0f, 0.92f, 0.55f, 1f),
            OnOpenModeMenuClicked);
        switchModesButtonGO = modesBtn.gameObject;
        switchModesButtonGO.SetActive(false);

        // 2. Banner Superior Central de Instrucciones
        GameObject bannerGO = new GameObject("AR_StatusBanner");
        bannerGO.transform.SetParent(canvasGO.transform, false);
        RectTransform rtBanner = bannerGO.AddComponent<RectTransform>();
        rtBanner.anchorMin = new Vector2(0.5f, 1f);
        rtBanner.anchorMax = new Vector2(0.5f, 1f);
        rtBanner.pivot = new Vector2(0.5f, 1f);
        rtBanner.anchoredPosition = new Vector2(18f, -24f);
        rtBanner.sizeDelta = new Vector2(920f, 56f);

        statusBannerBg = bannerGO.AddComponent<Image>();
        statusBannerBg.sprite = pillSprite;
        statusBannerBg.type = Image.Type.Sliced;
        statusBannerBg.color = new Color(0.06f, 0.16f, 0.28f, 0.90f);

        Outline bannerOut = bannerGO.AddComponent<Outline>();
        bannerOut.effectColor = new Color(0.0f, 0.84f, 1.0f, 0.65f);
        bannerOut.effectDistance = new Vector2(1.5f, -1.5f);

        GameObject bannerTxtGO = new GameObject("Text");
        bannerTxtGO.transform.SetParent(bannerGO.transform, false);
        RectTransform rtBannerTxt = bannerTxtGO.AddComponent<RectTransform>();
        rtBannerTxt.anchorMin = Vector2.zero;
        rtBannerTxt.anchorMax = Vector2.one;
        rtBannerTxt.offsetMin = new Vector2(18f, 4f);
        rtBannerTxt.offsetMax = new Vector2(-18f, -4f);

        statusBannerText = bannerTxtGO.AddComponent<Text>();
        statusBannerText.font = boldFont;
        statusBannerText.fontSize = 18;
        statusBannerText.fontStyle = FontStyle.Bold;
        statusBannerText.alignment = TextAnchor.MiddleCenter;
        statusBannerText.color = Color.white;

        // 3. Marco guía central para escanear el logo
        scanFrameOverlay = new GameObject("AR_LogoScanFrame");
        scanFrameOverlay.transform.SetParent(canvasGO.transform, false);
        RectTransform rtScan = scanFrameOverlay.AddComponent<RectTransform>();
        rtScan.anchorMin = new Vector2(0.5f, 0.5f);
        rtScan.anchorMax = new Vector2(0.5f, 0.5f);
        rtScan.pivot = new Vector2(0.5f, 0.5f);
        rtScan.sizeDelta = new Vector2(360f, 360f);

        Image scanImg = scanFrameOverlay.AddComponent<Image>();
        scanImg.sprite = pillSprite;
        scanImg.type = Image.Type.Sliced;
        scanImg.color = new Color(0.0f, 0.84f, 1.0f, 0.03f);
        scanImg.raycastTarget = false;

        Outline scanOutline = scanFrameOverlay.AddComponent<Outline>();
        scanOutline.effectColor = new Color(1.0f, 0.82f, 0.22f, 0.90f);
        scanOutline.effectDistance = new Vector2(3f, -3f);

        GameObject scanLbl = new GameObject("ScanHint");
        scanLbl.transform.SetParent(scanFrameOverlay.transform, false);
        RectTransform rtScanLbl = scanLbl.AddComponent<RectTransform>();
        rtScanLbl.anchorMin = new Vector2(0f, 0f);
        rtScanLbl.anchorMax = new Vector2(1f, 0f);
        rtScanLbl.pivot = new Vector2(0.5f, 1f);
        rtScanLbl.anchoredPosition = new Vector2(0f, -14f);
        rtScanLbl.sizeDelta = new Vector2(120f, 40f);
        Text txtScan = scanLbl.AddComponent<Text>();
        txtScan.text = "Enfoca aquí el logo de SOL PARA TODOS";
        txtScan.font = boldFont;
        txtScan.fontSize = 16;
        txtScan.alignment = TextAnchor.MiddleCenter;
        txtScan.color = new Color(1.0f, 0.90f, 0.42f, 1f);
        txtScan.raycastTarget = false;

        // 4. Botón Inferior Central: "☀️ Colocar Celda Solar" (aparece al detectar el logo)
        placeButton = CreateGlassButton(
            canvasGO.transform,
            "Btn_PlaceSolarPanel",
            "☀️ Colocar Celda Solar",
            new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0f, 34f), new Vector2(420f, 68f),
            new Color(0.06f, 0.72f, 0.48f, 0.96f),
            new Color(1.0f, 0.86f, 0.30f, 0.95f),
            new Color(0.03f, 0.12f, 0.10f, 1f),
            OnPlacePanelButtonClicked);
        placeButtonGO = placeButton.gameObject;
        placeButtonText = placeButtonGO.GetComponentInChildren<Text>(true);
        if (placeButtonText != null) placeButtonText.fontSize = 20;

        // 5. Botón Inferior Central: "🔄 Reposicionar Celda" (cuando ya está colocada)
        Button reposBtn = CreateGlassButton(
            canvasGO.transform,
            "Btn_RepositionPanel",
            "🔄 Mover a Otra Superficie",
            new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0f, 28f), new Vector2(300f, 52f),
            new Color(0.08f, 0.18f, 0.30f, 0.92f),
            new Color(1.0f, 0.78f, 0.20f, 0.85f),
            new Color(1.0f, 0.92f, 0.58f, 1f),
            OnRepositionButtonClicked);
        repositionButtonGO = reposBtn.gameObject;

        // 6. Panel Derecho Vertical: Deslizador "Ver Capas" (0% a 100%)
        BuildVerticalLayersSlider(canvasGO.transform);

        // 7. Contenedor de las 4 Etiquetas Flotantes
        BuildFloatingLayerBadges(canvasGO.transform);

        // 8. Menú de 2 Funcionalidades AR (tras detectar el logo)
        BuildModeMenuOverlay(canvasGO.transform);
    }

    private void BuildModeMenuOverlay(Transform parent)
    {
        modeMenuOverlay = new GameObject("AR_ModeChooserOverlay");
        modeMenuOverlay.transform.SetParent(parent, false);
        RectTransform rt = modeMenuOverlay.AddComponent<RectTransform>();
        rt.anchorMin = new Vector2(0.5f, 0.5f);
        rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = new Vector2(0f, -15f);
        rt.sizeDelta = new Vector2(1140f, 340f);

        // Tarjeta 1: Examinación de Anatomía de Panel Solar
        CreateModeCardButton(
            modeMenuOverlay.transform,
            "Btn_ModeAnatomy",
            "🧩 Examinación de Anatomía\nde Panel Solar",
            "Coloca una celda solar sobre una mesa o el piso y separa sus 4 capas internas para ver cada pieza.",
            new Vector2(-285f, 0f),
            new Color(0.05f, 0.19f, 0.34f, 0.95f),
            new Color(0.0f, 0.86f, 1.0f, 0.95f),
            OnSelectAnatomyModeClicked);

        // Tarjeta 2: Laboratorio Interactivo de Armado
        CreateModeCardButton(
            modeMenuOverlay.transform,
            "Btn_ModeBlockLab",
            "⚡ Laboratorio Interactivo\nde Armado",
            "Instala el sistema solar por bloques (Panel Solar, Inversor y Batería 12V), conéctalos con cableado y verifica la energía.",
            new Vector2(285f, 0f),
            new Color(0.05f, 0.25f, 0.22f, 0.95f),
            new Color(1.0f, 0.82f, 0.22f, 0.95f),
            OnSelectBlockLabModeClicked);

        modeMenuOverlay.SetActive(false);
    }

    private void CreateModeCardButton(
        Transform parent, string name, string title, string subtitle,
        Vector2 anchoredPos, Color bgColor, Color borderColor,
        UnityEngine.Events.UnityAction onClick)
    {
        GameObject go = new GameObject(name);
        go.transform.SetParent(parent, false);
        RectTransform rt = go.AddComponent<RectTransform>();
        rt.anchorMin = new Vector2(0.5f, 0.5f);
        rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = anchoredPos;
        rt.sizeDelta = new Vector2(530f, 290f);

        Image img = go.AddComponent<Image>();
        img.sprite = pillSprite;
        img.type = Image.Type.Sliced;
        img.color = bgColor;

        Outline outline = go.AddComponent<Outline>();
        outline.effectColor = borderColor;
        outline.effectDistance = new Vector2(2.5f, -2.5f);

        Button btn = go.AddComponent<Button>();
        btn.targetGraphic = img;
        btn.onClick.AddListener(onClick);

        GameObject tGO = new GameObject("Title");
        tGO.transform.SetParent(go.transform, false);
        RectTransform rtT = tGO.AddComponent<RectTransform>();
        rtT.anchorMin = new Vector2(0f, 0.50f);
        rtT.anchorMax = new Vector2(1f, 1f);
        rtT.offsetMin = new Vector2(22f, 4f);
        rtT.offsetMax = new Vector2(-22f, -18f);
        Text txtTitle = tGO.AddComponent<Text>();
        txtTitle.text = title;
        txtTitle.font = boldFont;
        txtTitle.fontSize = 26;
        txtTitle.fontStyle = FontStyle.Bold;
        txtTitle.alignment = TextAnchor.MiddleCenter;
        txtTitle.color = borderColor;
        txtTitle.raycastTarget = false;

        GameObject sGO = new GameObject("Subtitle");
        sGO.transform.SetParent(go.transform, false);
        RectTransform rtS = sGO.AddComponent<RectTransform>();
        rtS.anchorMin = new Vector2(0f, 0f);
        rtS.anchorMax = new Vector2(1f, 0.52f);
        rtS.offsetMin = new Vector2(24f, 18f);
        rtS.offsetMax = new Vector2(-24f, -4f);
        Text txtSub = sGO.AddComponent<Text>();
        txtSub.text = subtitle;
        txtSub.font = regFont;
        txtSub.fontSize = 17;
        txtSub.alignment = TextAnchor.MiddleCenter;
        txtSub.color = new Color(0.92f, 0.96f, 1.0f, 0.95f);
        txtSub.raycastTarget = false;
    }

    private void BuildVerticalLayersSlider(Transform parent)
    {
        layersPanelRight = new GameObject("AR_LayersPanel_Right");
        layersPanelRight.transform.SetParent(parent, false);
        RectTransform rtPanel = layersPanelRight.AddComponent<RectTransform>();
        rtPanel.anchorMin = new Vector2(1f, 0.5f);
        rtPanel.anchorMax = new Vector2(1f, 0.5f);
        rtPanel.pivot = new Vector2(1f, 0.5f);
        rtPanel.anchoredPosition = new Vector2(-28f, -10f);
        rtPanel.sizeDelta = new Vector2(126f, 430f);

        Image bg = layersPanelRight.AddComponent<Image>();
        bg.sprite = pillSprite;
        bg.type = Image.Type.Sliced;
        bg.color = new Color(0.05f, 0.13f, 0.22f, 0.90f);

        Outline outline = layersPanelRight.AddComponent<Outline>();
        outline.effectColor = new Color(0.0f, 0.84f, 1.0f, 0.75f);
        outline.effectDistance = new Vector2(1.5f, -1.5f);

        GameObject lblGO = new GameObject("Lbl_LayersPercent");
        lblGO.transform.SetParent(layersPanelRight.transform, false);
        RectTransform rtLbl = lblGO.AddComponent<RectTransform>();
        rtLbl.anchorMin = new Vector2(0f, 1f);
        rtLbl.anchorMax = new Vector2(1f, 1f);
        rtLbl.pivot = new Vector2(0.5f, 1f);
        rtLbl.anchoredPosition = new Vector2(0f, -12f);
        rtLbl.sizeDelta = new Vector2(0f, 56f);

        layersPercentText = lblGO.AddComponent<Text>();
        layersPercentText.text = "Ver Capas\n0%";
        layersPercentText.font = boldFont;
        layersPercentText.fontSize = 16;
        layersPercentText.fontStyle = FontStyle.Bold;
        layersPercentText.alignment = TextAnchor.MiddleCenter;
        layersPercentText.color = new Color(0.45f, 0.92f, 1.0f, 1f);

        GameObject sliderGO = new GameObject("VerticalSlider_ARLayers");
        sliderGO.transform.SetParent(layersPanelRight.transform, false);
        RectTransform rtSlider = sliderGO.AddComponent<RectTransform>();
        rtSlider.anchorMin = new Vector2(0.5f, 0f);
        rtSlider.anchorMax = new Vector2(0.5f, 1f);
        rtSlider.pivot = new Vector2(0.5f, 0.5f);
        rtSlider.offsetMin = new Vector2(-24f, 24f);
        rtSlider.offsetMax = new Vector2(24f, -76f);

        layersSlider = sliderGO.AddComponent<Slider>();
        layersSlider.direction = Slider.Direction.BottomToTop;
        layersSlider.minValue = 0f;
        layersSlider.maxValue = 1f;
        layersSlider.value = 0f;

        GameObject trackBg = new GameObject("Background");
        trackBg.transform.SetParent(sliderGO.transform, false);
        RectTransform rtTrack = trackBg.AddComponent<RectTransform>();
        rtTrack.anchorMin = new Vector2(0.5f, 0f);
        rtTrack.anchorMax = new Vector2(0.5f, 1f);
        rtTrack.sizeDelta = new Vector2(12f, 0f);
        Image trackImg = trackBg.AddComponent<Image>();
        trackImg.sprite = pillSprite;
        trackImg.type = Image.Type.Sliced;
        trackImg.color = new Color(0.16f, 0.26f, 0.38f, 0.95f);

        GameObject fillArea = new GameObject("Fill Area");
        fillArea.transform.SetParent(sliderGO.transform, false);
        RectTransform rtFillArea = fillArea.AddComponent<RectTransform>();
        rtFillArea.anchorMin = new Vector2(0.5f, 0f);
        rtFillArea.anchorMax = new Vector2(0.5f, 1f);
        rtFillArea.sizeDelta = new Vector2(12f, 0f);

        GameObject fillGO = new GameObject("Fill");
        fillGO.transform.SetParent(fillArea.transform, false);
        RectTransform rtFill = fillGO.AddComponent<RectTransform>();
        rtFill.anchorMin = Vector2.zero;
        rtFill.anchorMax = Vector2.one;
        rtFill.sizeDelta = Vector2.zero;
        Image fillImg = fillGO.AddComponent<Image>();
        fillImg.sprite = pillSprite;
        fillImg.type = Image.Type.Sliced;
        fillImg.color = new Color(1.0f, 0.78f, 0.22f, 1f);

        GameObject handleArea = new GameObject("Handle Slide Area");
        handleArea.transform.SetParent(sliderGO.transform, false);
        RectTransform rtHandleArea = handleArea.AddComponent<RectTransform>();
        rtHandleArea.anchorMin = Vector2.zero;
        rtHandleArea.anchorMax = Vector2.one;
        rtHandleArea.sizeDelta = Vector2.zero;

        GameObject handleGO = new GameObject("Handle");
        handleGO.transform.SetParent(handleArea.transform, false);
        RectTransform rtHandle = handleGO.AddComponent<RectTransform>();
        rtHandle.sizeDelta = new Vector2(44f, 44f);
        Image handleImg = handleGO.AddComponent<Image>();
        handleImg.sprite = knobSprite;
        handleImg.color = Color.white;

        layersSlider.fillRect = rtFill;
        layersSlider.handleRect = rtHandle;
        layersSlider.targetGraphic = handleImg;
        layersSlider.onValueChanged.AddListener(OnLayersSliderChanged);
    }

    private void BuildFloatingLayerBadges(Transform parent)
    {
        labelsContainer = new GameObject("AR_LayerLabelsContainer");
        labelsContainer.transform.SetParent(parent, false);
        RectTransform rtCont = labelsContainer.AddComponent<RectTransform>();
        rtCont.anchorMin = Vector2.zero;
        rtCont.anchorMax = Vector2.one;
        rtCont.sizeDelta = Vector2.zero;

        for (int i = 0; i < 4; i++)
        {
            GameObject badgeGO = new GameObject($"AR_LayerBadge_{i + 1}");
            badgeGO.transform.SetParent(labelsContainer.transform, false);
            RectTransform rt = badgeGO.AddComponent<RectTransform>();
            rt.sizeDelta = new Vector2(360f, 36f);

            Image bg = badgeGO.AddComponent<Image>();
            bg.sprite = pillSprite;
            bg.type = Image.Type.Sliced;
            bg.color = new Color(0.05f, 0.10f, 0.18f, 0.88f);
            bg.raycastTarget = false;

            Outline outline = badgeGO.AddComponent<Outline>();
            outline.effectColor = new Color(LayerAccentColors[i].r, LayerAccentColors[i].g, LayerAccentColors[i].b, 0.80f);
            outline.effectDistance = new Vector2(1.2f, -1.2f);

            GameObject txtGO = new GameObject("Label");
            txtGO.transform.SetParent(badgeGO.transform, false);
            RectTransform rtTxt = txtGO.AddComponent<RectTransform>();
            rtTxt.anchorMin = Vector2.zero;
            rtTxt.anchorMax = Vector2.one;
            rtTxt.offsetMin = new Vector2(12f, 2f);
            rtTxt.offsetMax = new Vector2(-12f, -2f);

            Text txt = txtGO.AddComponent<Text>();
            txt.text = LayerTitles[i];
            txt.font = boldFont;
            txt.fontSize = 13;
            txt.fontStyle = FontStyle.Bold;
            txt.alignment = TextAnchor.MiddleCenter;
            txt.color = LayerAccentColors[i];
            txt.raycastTarget = false;

            layerBadgeRects[i] = rt;
        }
    }

    private Button CreateGlassButton(
        Transform parent, string name, string label,
        Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot,
        Vector2 anchoredPos, Vector2 size,
        Color bgColor, Color borderColor, Color textColor,
        UnityEngine.Events.UnityAction onClick)
    {
        GameObject go = new GameObject(name);
        go.transform.SetParent(parent, false);
        RectTransform rt = go.AddComponent<RectTransform>();
        rt.anchorMin = anchorMin;
        rt.anchorMax = anchorMax;
        rt.pivot = pivot;
        rt.anchoredPosition = anchoredPos;
        rt.sizeDelta = size;

        Image img = go.AddComponent<Image>();
        img.sprite = pillSprite;
        img.type = Image.Type.Sliced;
        img.color = bgColor;

        Outline outline = go.AddComponent<Outline>();
        outline.effectColor = borderColor;
        outline.effectDistance = new Vector2(1.8f, -1.8f);

        Button btn = go.AddComponent<Button>();
        btn.targetGraphic = img;
        btn.onClick.AddListener(onClick);

        GameObject txtGO = new GameObject("Text");
        txtGO.transform.SetParent(go.transform, false);
        RectTransform rtTxt = txtGO.AddComponent<RectTransform>();
        rtTxt.anchorMin = Vector2.zero;
        rtTxt.anchorMax = Vector2.one;
        rtTxt.offsetMin = new Vector2(10f, 4f);
        rtTxt.offsetMax = new Vector2(-10f, -4f);

        Text txt = txtGO.AddComponent<Text>();
        txt.text = label;
        txt.font = boldFont;
        txt.fontSize = 16;
        txt.fontStyle = FontStyle.Bold;
        txt.alignment = TextAnchor.MiddleCenter;
        txt.color = textColor;
        txt.raycastTarget = false;

        return btn;
    }

    private static Sprite CreatePillSprite()
    {
        int size = 64;
        int r = 18;
        Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        Color[] cols = new Color[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int dx = Mathf.Max(0, Mathf.Max(r - x, x - (size - 1 - r)));
                int dy = Mathf.Max(0, Mathf.Max(r - y, y - (size - 1 - r)));
                float a = Mathf.Clamp01(r + 0.5f - Mathf.Sqrt(dx * dx + dy * dy));
                cols[y * size + x] = new Color(1f, 1f, 1f, a);
            }
        }
        tex.SetPixels(cols);
        tex.Apply();
        return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, new Vector4(r, r, r, r));
    }

    private static Sprite CreateCircleSprite()
    {
        int size = 64;
        float r = size * 0.5f;
        Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        Color[] cols = new Color[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = x - r + 0.5f;
                float dy = y - r + 0.5f;
                float a = Mathf.Clamp01(r - Mathf.Sqrt(dx * dx + dy * dy));
                cols[y * size + x] = new Color(1f, 1f, 1f, a);
            }
        }
        tex.SetPixels(cols);
        tex.Apply();
        return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
    }
}
