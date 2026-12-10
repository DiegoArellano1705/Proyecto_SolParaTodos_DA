using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

/// <summary>
/// Laboratorio Interactivo de Armado ("Instalación del Sistema Fotovoltaico por Bloques") en AR:
/// - Permite colocar los 4 bloques del sistema solar (Panel, Inversor, Batería, Vivienda) sobre la superficie escaneada.
/// - Permite trasladar (arrastrando o moviendo al círculo guía), escalar y rotar en X, Y y Z cada bloque.
/// - Permite conectar cables dinámicos 3D entre bloques (toque origen -> toque destino) y borrar cables para corregir.
/// - Incluye botón "Verificar" que valida el circuito real (Panel -> Inversor -> Batería -> Vivienda):
///   si es correcto, muestra palomita verde, resalta en verde brillante los bordes/cables y activa pulsos de energía.
/// </summary>
public class ARBlockLabController : MonoBehaviour
{
    public enum BlockType
    {
        PanelSolar = 0,
        Inversor = 1,
        Bateria = 2
    }

    private class PlacedBlock
    {
        public BlockType type;
        public GameObject wrapperRoot;   // Pivote exacto en el centro inferior (sobre la mesa/piso)
        public GameObject modelInstance;
        public GameObject selectionRing; // Anillo/borde inferior (cian = seleccionado, verde = verificado)
        public Vector3 baseScale;
        public float userScaleFactor = 1f;
        public Vector3 userEuler = Vector3.zero;
        public float baseSurfaceY;
    }

    private class CableConnection
    {
        public BlockType from;
        public BlockType to;
        public GameObject cableGO;
        public LineRenderer line;
        public List<GameObject> pulses = new List<GameObject>();
    }

    [Header("Prefabs de los 3 Bloques del Sistema Solar")]
    [SerializeField] private GameObject panelSolarPrefab;
    [SerializeField] private GameObject inversorPrefab;
    [SerializeField] private GameObject bateriaPrefab;

    // Materiales oficiales de Assets/Materials para Inversor y Batería
    private Material matBlackAsset;
    private Material matWhitePlasticAsset;
    private Material matDisplayAsset;

    // Referencias inyectadas por ARSolarPanelController
    private ARRaycastManager raycastManager;
    private ARPlaneManager planeManager;
    private Camera arCamera;
    private Canvas hudCanvas;
    private Font boldFont;
    private Font regFont;
    private Sprite pillSprite;
    private Sprite knobSprite;
    private System.Action<string, Color> updateBannerCallback;

    private bool isLabActive = false;
    private readonly List<ARRaycastHit> raycastHits = new List<ARRaycastHit>();
    private GameObject labReticle;
    private Pose latestSurfacePose;
    private bool hasSurfaceHit = false;

    // Estado de bloques y cables
    private readonly Dictionary<BlockType, PlacedBlock> placedBlocks = new Dictionary<BlockType, PlacedBlock>();
    private readonly List<CableConnection> cables = new List<CableConnection>();
    private BlockType? selectedBlock = null;
    private bool isCablingMode = false;
    private BlockType? cableStartBlock = null;
    private bool isCircuitVerified = false;

    // Arrastre con 1 dedo para trasladar el bloque seleccionado
    private bool isDraggingBlock = false;
    private bool wasPointerDown = false;

    // UI del Laboratorio
    private GameObject labUIRoot;
    private readonly Button[] blockButtons = new Button[3];
    private readonly Image[] blockButtonBgs = new Image[3];
    private Button cableModeButton;
    private Image cableModeBg;
    private Text cableModeText;
    private Button clearCablesButton;
    private Button verifyButton;

    // Panel derecho de Transformación (Mover, Escala, Rotación X/Y/Z)
    private GameObject transformPanel;
    private Text selectedBlockTitle;
    private Slider scaleSlider;
    private Slider rotXSlider;
    private Slider rotYSlider;
    private Slider rotZSlider;
    private Text scaleValText;
    private Text rotXValText;
    private Text rotYValText;
    private Text rotZValText;
    private bool suppressSliderEvents = false;

    // Insignia de Palomita Verde al verificar correctamente
    private GameObject verifiedCheckBadge;

    // Materiales compartidos
    private Material matRingCyan;
    private Material matRingGreen;
    private Material matRingIdle;
    private Material matCableNormal;
    private Material matCableGreen;
    private Material matPulseGold;

    private static readonly string[] BlockLabels =
    {
        "1. ☀️ Panel",
        "2. ⚙️ Inversor",
        "3. 🔋 Batería"
    };

    private static readonly string[] BlockFullNames =
    {
        "☀️ Panel Solar",
        "⚙️ Inversor DC/AC",
        "🔋 Batería 12V"
    };

    private static readonly float[] TargetTabletopSize =
    {
        0.24f, // Panel Solar (~24 cm)
        0.16f, // Inversor (~16 cm)
        0.17f  // Batería (~17 cm)
    };

    public void Initialize(
        ARRaycastManager raycastMgr,
        ARPlaneManager planeMgr,
        Camera cam,
        Canvas canvas,
        Font bold,
        Font reg,
        Sprite pill,
        Sprite knob,
        GameObject panelFallbackPrefab,
        GameObject invPrefab,
        GameObject batPrefab,
        Material blackMat,
        Material whitePlasticMat,
        Material displayMat,
        System.Action<string, Color> bannerCallback)
    {
        raycastManager = raycastMgr;
        planeManager = planeMgr;
        arCamera = cam;
        hudCanvas = canvas;
        boldFont = bold;
        regFont = reg;
        pillSprite = pill;
        knobSprite = knob;
        updateBannerCallback = bannerCallback;

        if (panelSolarPrefab == null) panelSolarPrefab = panelFallbackPrefab;
        if (inversorPrefab == null) inversorPrefab = invPrefab;
        if (bateriaPrefab == null) bateriaPrefab = batPrefab;
        matBlackAsset = blackMat;
        matWhitePlasticAsset = whitePlasticMat;
        matDisplayAsset = displayMat;

        InitMaterials();
        CreateLabReticle();
        BuildLabUI();
        SetLabActive(false);
    }

    public void SetLabActive(bool active)
    {
        isLabActive = active;

        if (labUIRoot != null) labUIRoot.SetActive(active);
        if (labReticle != null && !active) labReticle.SetActive(false);

        foreach (var kv in placedBlocks)
        {
            if (kv.Value.wrapperRoot != null) kv.Value.wrapperRoot.SetActive(active);
        }
        foreach (var c in cables)
        {
            if (c.cableGO != null) c.cableGO.SetActive(active);
            foreach (var p in c.pulses) if (p != null) p.SetActive(active && isCircuitVerified);
        }

        if (active)
        {
            if (planeManager != null)
            {
                planeManager.enabled = true;
                foreach (ARPlane p in planeManager.trackables)
                {
                    if (p != null) p.gameObject.SetActive(true);
                }
            }

            RefreshTransformPanel();
            RefreshBlockButtonStyles();
            UpdateDefaultLabBanner();
        }
    }

    private void Update()
    {
        if (!isLabActive) return;

        UpdateLabReticle();
        HandleTouchInteraction();
        UpdateCablesVisuals();
        AnimateEnergyPulses();
    }

    private void UpdateDefaultLabBanner()
    {
        if (isCircuitVerified)
        {
            updateBannerCallback?.Invoke("✅ ¡Instalación Correcta! Generando energía limpia (Panel ➔ Inversor ➔ Batería 12V)", new Color(0.05f, 0.42f, 0.22f, 0.95f));
        }
        else if (isCablingMode)
        {
            if (cableStartBlock.HasValue)
            {
                updateBannerCallback?.Invoke($"🔌 Cable desde {BlockFullNames[(int)cableStartBlock.Value]} ➔ Toca el bloque destino", new Color(0.08f, 0.24f, 0.38f, 0.94f));
            }
            else
            {
                updateBannerCallback?.Invoke("🔌 Modo Cableado: Toca un bloque origen y luego el bloque destino", new Color(0.08f, 0.24f, 0.38f, 0.94f));
            }
        }
        else if (placedBlocks.Count < 3)
        {
            updateBannerCallback?.Invoke($"⚡ Laboratorio de Armado ({placedBlocks.Count}/3 bloques) • Apunta a la mesa/piso y elige un bloque abajo", new Color(0.06f, 0.16f, 0.28f, 0.92f));
        }
        else
        {
            updateBannerCallback?.Invoke("⚡ ¡3 bloques listos! Usa 🔌 Cablear para conectarlos en orden y pulsa ✅ Verificar", new Color(0.06f, 0.22f, 0.32f, 0.92f));
        }
    }

    // ========================================================================
    // RETÍCULA Y COLOCACIÓN DE LOS 4 BLOQUES
    // ========================================================================

    private void UpdateLabReticle()
    {
        if (raycastManager == null || arCamera == null) return;

        Vector2 screenCenter = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
        raycastHits.Clear();

        if (raycastManager.Raycast(screenCenter, raycastHits, TrackableType.PlaneWithinPolygon))
        {
            hasSurfaceHit = true;
            latestSurfacePose = raycastHits[0].pose;

            if (labReticle != null)
            {
                labReticle.SetActive(!isCablingMode);
                labReticle.transform.position = latestSurfacePose.position + Vector3.up * 0.004f;
            }
        }
        else
        {
            hasSurfaceHit = false;
            if (labReticle != null) labReticle.SetActive(false);
        }
    }

    private void OnBlockButtonClicked(BlockType type)
    {
        // Si estamos en modo cableado, tocar el botón del bloque también sirve para conectar cables súper fácil
        if (isCablingMode && placedBlocks.ContainsKey(type))
        {
            HandleCableTapOnBlock(type);
            return;
        }

        isCablingMode = false;
        cableStartBlock = null;
        RefreshCableButtonVisual();

        if (placedBlocks.ContainsKey(type))
        {
            SelectBlock(type);
            return;
        }

        // Verificar orden sugerido: se pueden colocar en orden 1 -> 2 -> 3 -> 4 (o libre si ya colocó el anterior)
        int nextExpected = placedBlocks.Count;
        if ((int)type > nextExpected)
        {
            updateBannerCallback?.Invoke($"ℹ️ Sigue el orden del sistema: coloca primero {BlockFullNames[nextExpected]}", new Color(0.32f, 0.20f, 0.04f, 0.94f));
            return;
        }

        Vector3 spawnPos;
        if (hasSurfaceHit)
        {
            spawnPos = latestSurfacePose.position;
        }
        else
        {
#if UNITY_EDITOR
            spawnPos = arCamera != null
                ? arCamera.transform.position + arCamera.transform.forward * 1.1f + arCamera.transform.right * (((int)type - 1.5f) * 0.28f) - Vector3.up * 0.2f
                : Vector3.zero;
#else
            updateBannerCallback?.Invoke("⚠️ Apunta lentamente a la mesa o el piso hasta ver el círculo cian", new Color(0.32f, 0.20f, 0.04f, 0.94f));
            return;
#endif
        }

        SpawnBlock(type, spawnPos);
        SelectBlock(type);
        InvalidateVerification();
        RefreshBlockButtonStyles();
        UpdateDefaultLabBanner();
    }

    private void SpawnBlock(BlockType type, Vector3 worldPos)
    {
        GameObject prefab = GetPrefabForType(type);
        if (prefab == null)
        {
            Debug.LogError($"[ARBlockLab] No se encontró prefab para {type}");
            return;
        }

        // WrapperRoot tiene su pivote EXACTO en el centro inferior (sobre el círculo azul)
        GameObject wrapper = new GameObject($"ARBlock_{type}");
        wrapper.transform.position = worldPos;

        // Orientar inicialmente hacia el usuario
        if (arCamera != null)
        {
            Vector3 toUser = arCamera.transform.position - worldPos;
            toUser.y = 0f;
            if (toUser.sqrMagnitude > 0.001f)
            {
                wrapper.transform.rotation = Quaternion.LookRotation(toUser.normalized, Vector3.up);
            }
        }

        GameObject model = Instantiate(prefab, wrapper.transform);
        model.name = "Model";
        model.transform.localPosition = Vector3.zero;
        model.transform.localRotation = type == BlockType.PanelSolar ? Quaternion.Euler(0f, -90f, 0f) : Quaternion.identity;

        PanelExploder exploder = model.GetComponentInChildren<PanelExploder>(true);
        if (exploder != null) exploder.enabled = false;

        // Aplicar los materiales reales del patio 3D al Inversor y la Batería (evita que salgan blancos)
        ApplyOfficialBlockMaterials(type, model);

        // Normalizar tamaño para mesa/piso (~16–24 cm) y centrar al milímetro en (0, 0, 0) local
        NormalizeAndCenterChildModel(wrapper.transform, model, TargetTabletopSize[(int)type]);

        // Agregar BoxCollider al wrapper para selección y cableado táctil preciso
        BoxCollider col = wrapper.AddComponent<BoxCollider>();
        float s = TargetTabletopSize[(int)type];
        col.center = new Vector3(0f, s * 0.5f, 0f);
        col.size = new Vector3(s * 1.15f, s * 1.15f, s * 1.15f);

        // Anillo/borde luminoso en la base (indica selección o verificación verde)
        GameObject ring = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        ring.name = "SelectionRing";
        Destroy(ring.GetComponent<Collider>());
        ring.transform.SetParent(wrapper.transform, false);
        ring.transform.localPosition = new Vector3(0f, 0.003f, 0f);
        ring.transform.localScale = new Vector3(s * 1.18f, 0.0025f, s * 1.18f);
        MeshRenderer ringMr = ring.GetComponent<MeshRenderer>();
        ringMr.sharedMaterial = matRingIdle;
        ringMr.shadowCastingMode = ShadowCastingMode.Off;

        PlacedBlock pb = new PlacedBlock
        {
            type = type,
            wrapperRoot = wrapper,
            modelInstance = model,
            selectionRing = ring,
            baseScale = Vector3.one,
            userScaleFactor = 1f,
            userEuler = wrapper.transform.eulerAngles,
            baseSurfaceY = worldPos.y
        };

        placedBlocks[type] = pb;
    }

    private void NormalizeAndCenterChildModel(Transform wrapper, GameObject model, float targetMaxDim)
    {
        Renderer[] renderers = model.GetComponentsInChildren<Renderer>(true);
        if (renderers == null || renderers.Length == 0) return;

        Bounds b = renderers[0].bounds;
        for (int i = 1; i < renderers.Length; i++)
        {
            if (renderers[i] != null) b.Encapsulate(renderers[i].bounds);
        }

        float maxDim = Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));
        if (maxDim > 0.0001f)
        {
            float scaleRatio = targetMaxDim / maxDim;
            model.transform.localScale *= scaleRatio;
        }

        // Recalcular bounds ya escalado y centrar X, Z y apoyar min.y en wrapper.position
        renderers = model.GetComponentsInChildren<Renderer>(true);
        b = renderers[0].bounds;
        for (int i = 1; i < renderers.Length; i++)
        {
            if (renderers[i] != null) b.Encapsulate(renderers[i].bounds);
        }

        Vector3 worldOffset = new Vector3(
            wrapper.position.x - b.center.x,
            wrapper.position.y - b.min.y,
            wrapper.position.z - b.center.z);
        model.transform.position += worldOffset;
    }

    private void ApplyOfficialBlockMaterials(BlockType type, GameObject model)
    {
        if (type == BlockType.PanelSolar) return;

        Shader lit = Shader.Find("Universal Render Pipeline/Lit");
        if (lit == null) lit = Shader.Find("Standard");

        Material blackMat = matBlackAsset != null ? matBlackAsset : CreateLitMat(lit, new Color(0.08f, 0.09f, 0.11f, 1f), 0.15f, 0.45f);
        Material whiteMat = matWhitePlasticAsset != null ? matWhitePlasticAsset : CreateLitMat(lit, new Color(0.90f, 0.92f, 0.95f, 1f), 0.05f, 0.65f);
        Material displayMat = matDisplayAsset != null ? matDisplayAsset : CreateLitMat(lit, new Color(0.06f, 0.25f, 0.88f, 1f), 0.10f, 0.85f);

        Renderer[] renderers = model.GetComponentsInChildren<Renderer>(true);
        if (type == BlockType.Bateria)
        {
            foreach (Renderer r in renderers)
            {
                if (r != null) r.sharedMaterial = blackMat;
            }
        }
        else if (type == BlockType.Inversor)
        {
            foreach (Renderer r in renderers)
            {
                if (r == null) continue;
                string n = r.gameObject.name.ToLowerInvariant();
                if (n.Contains("display") && !n.Contains("borde"))
                {
                    r.sharedMaterial = displayMat;
                }
                else if (n.Contains("inversor"))
                {
                    r.sharedMaterial = whiteMat;
                }
                else
                {
                    r.sharedMaterial = blackMat;
                }
            }
        }
    }

    private static Material CreateLitMat(Shader shader, Color baseCol, float metallic, float smoothness)
    {
        Material m = new Material(shader);
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", baseCol);
        else m.color = baseCol;
        if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metallic);
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smoothness);
        return m;
    }

    private GameObject GetPrefabForType(BlockType type)
    {
        switch (type)
        {
            case BlockType.PanelSolar: return panelSolarPrefab;
            case BlockType.Inversor: return inversorPrefab;
            case BlockType.Bateria: return bateriaPrefab;
            default: return null;
        }
    }

    // ========================================================================
    // SELECCIÓN, TRASLADO, ESCALADO Y ROTACIÓN X / Y / Z
    // ========================================================================

    private void SelectBlock(BlockType? type)
    {
        selectedBlock = type;
        RefreshSelectionRings();
        RefreshTransformPanel();
    }

    private void RefreshSelectionRings()
    {
        foreach (var kv in placedBlocks)
        {
            if (kv.Value.selectionRing == null) continue;
            MeshRenderer mr = kv.Value.selectionRing.GetComponent<MeshRenderer>();
            if (mr == null) continue;

            if (isCircuitVerified)
            {
                mr.sharedMaterial = matRingGreen;
            }
            else if (selectedBlock.HasValue && selectedBlock.Value == kv.Key)
            {
                mr.sharedMaterial = matRingCyan;
            }
            else
            {
                mr.sharedMaterial = matRingIdle;
            }
        }
    }

    private void RefreshTransformPanel()
    {
        if (transformPanel == null) return;

        bool show = isLabActive && selectedBlock.HasValue && placedBlocks.ContainsKey(selectedBlock.Value) && !isCablingMode;
        transformPanel.SetActive(show);
        if (!show) return;

        PlacedBlock pb = placedBlocks[selectedBlock.Value];
        if (selectedBlockTitle != null) selectedBlockTitle.text = BlockFullNames[(int)pb.type];

        suppressSliderEvents = true;
        if (scaleSlider != null) scaleSlider.value = pb.userScaleFactor;
        if (rotXSlider != null) rotXSlider.value = NormalizeAngle180(pb.userEuler.x);
        if (rotYSlider != null) rotYSlider.value = NormalizeAngle180(pb.userEuler.y);
        if (rotZSlider != null) rotZSlider.value = NormalizeAngle180(pb.userEuler.z);
        suppressSliderEvents = false;

        UpdateTransformLabels(pb);
    }

    private void UpdateTransformLabels(PlacedBlock pb)
    {
        if (scaleValText != null) scaleValText.text = $"Tamaño: {pb.userScaleFactor:0.0}x";
        if (rotXValText != null) rotXValText.text = $"Rot X: {Mathf.RoundToInt(NormalizeAngle180(pb.userEuler.x))}°";
        if (rotYValText != null) rotYValText.text = $"Rot Y: {Mathf.RoundToInt(NormalizeAngle180(pb.userEuler.y))}°";
        if (rotZValText != null) rotZValText.text = $"Rot Z: {Mathf.RoundToInt(NormalizeAngle180(pb.userEuler.z))}°";
    }

    private void OnTransformSliderChanged()
    {
        if (suppressSliderEvents || !selectedBlock.HasValue || !placedBlocks.ContainsKey(selectedBlock.Value)) return;

        PlacedBlock pb = placedBlocks[selectedBlock.Value];
        pb.userScaleFactor = scaleSlider != null ? scaleSlider.value : 1f;
        pb.userEuler = new Vector3(
            rotXSlider != null ? rotXSlider.value : 0f,
            rotYSlider != null ? rotYSlider.value : 0f,
            rotZSlider != null ? rotZSlider.value : 0f);

        pb.wrapperRoot.transform.localScale = pb.baseScale * pb.userScaleFactor;
        pb.wrapperRoot.transform.rotation = Quaternion.Euler(pb.userEuler);
        UpdateTransformLabels(pb);
    }

    private void OnMoveSelectedToReticleClicked()
    {
        if (!selectedBlock.HasValue || !placedBlocks.ContainsKey(selectedBlock.Value)) return;

        if (!hasSurfaceHit)
        {
            updateBannerCallback?.Invoke("⚠️ Apunta a la mesa o piso hasta ver el círculo cian para mover aquí", new Color(0.32f, 0.20f, 0.04f, 0.94f));
            return;
        }

        PlacedBlock pb = placedBlocks[selectedBlock.Value];
        pb.wrapperRoot.transform.position = latestSurfacePose.position;
        pb.baseSurfaceY = latestSurfacePose.position.y;
    }

    private void OnResetSelectedTransformClicked()
    {
        if (!selectedBlock.HasValue || !placedBlocks.ContainsKey(selectedBlock.Value)) return;

        PlacedBlock pb = placedBlocks[selectedBlock.Value];
        pb.userScaleFactor = 1f;
        pb.userEuler = Vector3.zero;
        pb.wrapperRoot.transform.localScale = pb.baseScale;
        pb.wrapperRoot.transform.rotation = Quaternion.identity;
        RefreshTransformPanel();
    }

    private void HandleTouchInteraction()
    {
        if (arCamera == null) return;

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

        // Ignorar toques sobre áreas de UI (parte inferior, barra superior y panel derecho)
        bool overUI = IsPointerOverLabUI(pointerPos);

        if (isPressed && !wasPointerDown && !overUI)
        {
            BlockType? hitBlock = RaycastPlacedBlock(pointerPos);
            if (isCablingMode)
            {
                if (hitBlock.HasValue)
                {
                    HandleCableTapOnBlock(hitBlock.Value);
                }
            }
            else if (hitBlock.HasValue)
            {
                SelectBlock(hitBlock.Value);
                isDraggingBlock = true;
            }
        }
        else if (isPressed && wasPointerDown && isDraggingBlock && !overUI && selectedBlock.HasValue)
        {
            // Trasladar el bloque seleccionado sobre el plano escaneado siguiendo el dedo
            if (raycastManager != null)
            {
                raycastHits.Clear();
                if (raycastManager.Raycast(pointerPos, raycastHits, TrackableType.PlaneWithinPolygon))
                {
                    PlacedBlock pb = placedBlocks[selectedBlock.Value];
                    pb.wrapperRoot.transform.position = raycastHits[0].pose.position;
                    pb.baseSurfaceY = raycastHits[0].pose.position.y;
                }
            }
        }
        else if (!isPressed)
        {
            isDraggingBlock = false;
        }

        wasPointerDown = isPressed;
    }

    private BlockType? RaycastPlacedBlock(Vector2 screenPos)
    {
        Ray ray = arCamera.ScreenPointToRay(screenPos);
        if (Physics.Raycast(ray, out RaycastHit hit, 15f))
        {
            foreach (var kv in placedBlocks)
            {
                if (hit.transform == kv.Value.wrapperRoot.transform || hit.transform.IsChildOf(kv.Value.wrapperRoot.transform))
                {
                    return kv.Key;
                }
            }
        }
        return null;
    }

    private bool IsPointerOverLabUI(Vector2 screenPos)
    {
        if (screenPos.y < Screen.height * 0.17f) return true; // Dock inferior
        if (screenPos.y > Screen.height * 0.86f) return true; // Barra superior
        if (transformPanel != null && transformPanel.activeInHierarchy && screenPos.x > Screen.width * 0.76f) return true;
        return false;
    }

    // ========================================================================
    // CABLEADO INTERACTIVO Y VERIFICACIÓN DEL CIRCUITO
    // ========================================================================

    private void OnToggleCableModeClicked()
    {
        if (placedBlocks.Count < 2)
        {
            updateBannerCallback?.Invoke("ℹ️ Coloca al menos 2 bloques antes de empezar a cablear", new Color(0.32f, 0.20f, 0.04f, 0.94f));
            return;
        }

        isCablingMode = !isCablingMode;
        cableStartBlock = null;
        RefreshCableButtonVisual();
        RefreshTransformPanel();
        UpdateDefaultLabBanner();
    }

    private void HandleCableTapOnBlock(BlockType tapped)
    {
        if (!cableStartBlock.HasValue)
        {
            cableStartBlock = tapped;
            SelectBlock(tapped);
            UpdateDefaultLabBanner();
            return;
        }

        BlockType start = cableStartBlock.Value;
        if (start == tapped)
        {
            cableStartBlock = null;
            UpdateDefaultLabBanner();
            return;
        }

        AddOrSkipCable(start, tapped);
        cableStartBlock = null;
        InvalidateVerification();
        UpdateDefaultLabBanner();
    }

    private void AddOrSkipCable(BlockType a, BlockType b)
    {
        // Evitar duplicados entre los mismos 2 bloques
        foreach (var existing in cables)
        {
            if ((existing.from == a && existing.to == b) || (existing.from == b && existing.to == a))
            {
                updateBannerCallback?.Invoke("ℹ️ Esos dos bloques ya están conectados por un cable", new Color(0.18f, 0.24f, 0.34f, 0.92f));
                return;
            }
        }

        GameObject cableGO = new GameObject($"AR_Cable_{a}_{b}");
        LineRenderer lr = cableGO.AddComponent<LineRenderer>();
        lr.positionCount = 14;
        lr.startWidth = 0.012f;
        lr.endWidth = 0.012f;
        lr.numCapVertices = 4;
        lr.useWorldSpace = true;
        lr.sharedMaterial = matCableNormal;
        lr.shadowCastingMode = ShadowCastingMode.Off;

        CableConnection conn = new CableConnection
        {
            from = a,
            to = b,
            cableGO = cableGO,
            line = lr
        };

        // Crear 3 pulsos de energía por cable (se muestran solo cuando el circuito es verificado en verde)
        for (int i = 0; i < 3; i++)
        {
            GameObject pulse = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            pulse.name = $"EnergyPulse_{i}";
            Destroy(pulse.GetComponent<Collider>());
            pulse.transform.localScale = Vector3.one * 0.024f;
            MeshRenderer pmr = pulse.GetComponent<MeshRenderer>();
            pmr.sharedMaterial = matPulseGold;
            pmr.shadowCastingMode = ShadowCastingMode.Off;
            pulse.SetActive(false);
            conn.pulses.Add(pulse);
        }

        cables.Add(conn);
        UpdateSingleCableCurve(conn);
    }

    private void OnClearCablesClicked()
    {
        foreach (var c in cables)
        {
            if (c.cableGO != null) Destroy(c.cableGO);
            foreach (var p in c.pulses) if (p != null) Destroy(p);
        }
        cables.Clear();
        cableStartBlock = null;
        InvalidateVerification();
        UpdateDefaultLabBanner();
    }

    private void OnVerifyCircuitClicked()
    {
        if (placedBlocks.Count < 3)
        {
            InvalidateVerification();
            updateBannerCallback?.Invoke($"⚠️ Faltan bloques ({placedBlocks.Count}/3). Coloca Panel Solar, Inversor y Batería 12V.", new Color(0.38f, 0.14f, 0.08f, 0.94f));
            return;
        }

        bool hasPanelInversor = HasConnection(BlockType.PanelSolar, BlockType.Inversor);
        bool hasInversorBateria = HasConnection(BlockType.Inversor, BlockType.Bateria);
        bool badDirectPanelBattery = HasConnection(BlockType.PanelSolar, BlockType.Bateria);

        bool isValidFlow = hasPanelInversor && hasInversorBateria && !badDirectPanelBattery;

        if (isValidFlow)
        {
            isCircuitVerified = true;
            isCablingMode = false;
            cableStartBlock = null;
            RefreshCableButtonVisual();
            RefreshSelectionRings();
            RefreshTransformPanel();

            foreach (var c in cables)
            {
                if (c.line != null) c.line.sharedMaterial = matCableGreen;
                foreach (var p in c.pulses) if (p != null) p.SetActive(true);
            }

            if (verifiedCheckBadge != null) verifiedCheckBadge.SetActive(true);
            UpdateDefaultLabBanner();
        }
        else
        {
            InvalidateVerification();
            string hint;
            if (badDirectPanelBattery)
                hint = "❌ Error: El Panel no debe ir directo a la Batería sin pasar por el Inversor. Borra cables y corrige.";
            else if (!hasPanelInversor)
                hint = "⚠️ Falta conectar: ☀️ Panel Solar ➔ ⚙️ Inversor. Sigue modificando el cableado.";
            else
                hint = "⚠️ Falta conectar: ⚙️ Inversor ➔ 🔋 Batería 12V. Sigue modificando el cableado.";

            updateBannerCallback?.Invoke(hint, new Color(0.38f, 0.16f, 0.06f, 0.95f));
        }
    }

    private bool HasConnection(BlockType a, BlockType b)
    {
        foreach (var c in cables)
        {
            if ((c.from == a && c.to == b) || (c.from == b && c.to == a)) return true;
        }
        return false;
    }

    private void InvalidateVerification()
    {
        isCircuitVerified = false;
        if (verifiedCheckBadge != null) verifiedCheckBadge.SetActive(false);

        foreach (var c in cables)
        {
            if (c.line != null) c.line.sharedMaterial = matCableNormal;
            foreach (var p in c.pulses) if (p != null) p.SetActive(false);
        }
        RefreshSelectionRings();
    }

    private void UpdateCablesVisuals()
    {
        for (int i = 0; i < cables.Count; i++)
        {
            UpdateSingleCableCurve(cables[i]);
        }
    }

    private void UpdateSingleCableCurve(CableConnection conn)
    {
        if (!placedBlocks.ContainsKey(conn.from) || !placedBlocks.ContainsKey(conn.to)) return;

        Vector3 p0 = placedBlocks[conn.from].wrapperRoot.transform.position + Vector3.up * 0.045f;
        Vector3 p2 = placedBlocks[conn.to].wrapperRoot.transform.position + Vector3.up * 0.045f;
        Vector3 mid = (p0 + p2) * 0.5f + Vector3.up * 0.06f;

        int count = conn.line.positionCount;
        for (int i = 0; i < count; i++)
        {
            float t = i / (float)(count - 1);
            Vector3 pt = (1 - t) * (1 - t) * p0 + 2 * (1 - t) * t * mid + t * t * p2;
            conn.line.SetPosition(i, pt);
        }
    }

    private void AnimateEnergyPulses()
    {
        if (!isCircuitVerified) return;

        float baseTime = Time.time * 0.55f;
        foreach (var c in cables)
        {
            if (!placedBlocks.ContainsKey(c.from) || !placedBlocks.ContainsKey(c.to)) continue;

            // Flujo siempre en el sentido real (menor índice -> mayor índice: Panel -> Inversor -> Batería -> Vivienda)
            BlockType src = (int)c.from < (int)c.to ? c.from : c.to;
            BlockType dst = (int)c.from < (int)c.to ? c.to : c.from;

            Vector3 p0 = placedBlocks[src].wrapperRoot.transform.position + Vector3.up * 0.045f;
            Vector3 p2 = placedBlocks[dst].wrapperRoot.transform.position + Vector3.up * 0.045f;
            Vector3 mid = (p0 + p2) * 0.5f + Vector3.up * 0.06f;

            for (int i = 0; i < c.pulses.Count; i++)
            {
                if (c.pulses[i] == null) continue;
                float t = Mathf.Repeat(baseTime + (i / (float)c.pulses.Count), 1f);
                Vector3 pt = (1 - t) * (1 - t) * p0 + 2 * (1 - t) * t * mid + t * t * p2;
                c.pulses[i].transform.position = pt;
            }
        }
    }

    // ========================================================================
    // INTERFAZ UI DEL LABORATORIO DE ARMADO
    // ========================================================================

    private void BuildLabUI()
    {
        labUIRoot = new GameObject("AR_BlockLab_UI");
        labUIRoot.transform.SetParent(hudCanvas.transform, false);
        RectTransform rtRoot = labUIRoot.AddComponent<RectTransform>();
        rtRoot.anchorMin = Vector2.zero;
        rtRoot.anchorMax = Vector2.one;
        rtRoot.sizeDelta = Vector2.zero;

        // 1. Dock Inferior con 3 botones de bloques (Panel, Inversor, Batería) + Cablear + Borrar Cables + Verificar
        GameObject dock = new GameObject("LabBottomDock");
        dock.transform.SetParent(labUIRoot.transform, false);
        RectTransform rtDock = dock.AddComponent<RectTransform>();
        rtDock.anchorMin = new Vector2(0.5f, 0f);
        rtDock.anchorMax = new Vector2(0.5f, 0f);
        rtDock.pivot = new Vector2(0.5f, 0f);
        rtDock.anchoredPosition = new Vector2(0f, 18f);
        rtDock.sizeDelta = new Vector2(1240f, 84f);

        Image dockBg = dock.AddComponent<Image>();
        dockBg.sprite = pillSprite;
        dockBg.type = Image.Type.Sliced;
        dockBg.color = new Color(0.04f, 0.11f, 0.20f, 0.90f);

        Outline dockOut = dock.AddComponent<Outline>();
        dockOut.effectColor = new Color(0.0f, 0.84f, 1.0f, 0.60f);
        dockOut.effectDistance = new Vector2(1.5f, -1.5f);

        float startX = -505f;
        for (int i = 0; i < 3; i++)
        {
            BlockType captured = (BlockType)i;
            Button btn = CreateDockButton(
                dock.transform, $"Btn_Block_{i}", BlockLabels[i],
                new Vector2(startX + i * 200f, 0f), new Vector2(188f, 60f),
                new Color(0.08f, 0.22f, 0.36f, 0.95f),
                new Color(0.0f, 0.84f, 1.0f, 0.80f),
                Color.white,
                () => OnBlockButtonClicked(captured));
            blockButtons[i] = btn;
            blockButtonBgs[i] = btn.GetComponent<Image>();
        }

        // Botón Cablear
        cableModeButton = CreateDockButton(
            dock.transform, "Btn_CableMode", "🔌 Cablear",
            new Vector2(105f, 0f), new Vector2(185f, 60f),
            new Color(0.18f, 0.24f, 0.38f, 0.95f),
            new Color(1.0f, 0.80f, 0.22f, 0.90f),
            new Color(1.0f, 0.92f, 0.55f, 1f),
            OnToggleCableModeClicked);
        cableModeBg = cableModeButton.GetComponent<Image>();
        cableModeText = cableModeButton.GetComponentInChildren<Text>(true);

        // Botón Borrar Cables
        clearCablesButton = CreateDockButton(
            dock.transform, "Btn_ClearCables", "🗑️ Cables",
            new Vector2(295f, 0f), new Vector2(165f, 60f),
            new Color(0.28f, 0.12f, 0.14f, 0.95f),
            new Color(0.95f, 0.42f, 0.42f, 0.85f),
            Color.white,
            OnClearCablesClicked);

        // Botón Verificar
        verifyButton = CreateDockButton(
            dock.transform, "Btn_VerifyCircuit", "✅ Verificar",
            new Vector2(495f, 0f), new Vector2(205f, 60f),
            new Color(0.06f, 0.65f, 0.40f, 0.96f),
            new Color(0.30f, 1.0f, 0.68f, 0.95f),
            Color.white,
            OnVerifyCircuitClicked);

        // 2. Panel Derecho de Transformación (Escala + Rot X, Y, Z + Mover Aquí + Reset)
        BuildTransformPanel(labUIRoot.transform);

        // 3. Insignia de Palomita Verde (se muestra al verificar correctamente)
        BuildVerifiedCheckBadge(labUIRoot.transform);
    }

    private void BuildTransformPanel(Transform parent)
    {
        transformPanel = new GameObject("AR_BlockTransformPanel");
        transformPanel.transform.SetParent(parent, false);
        RectTransform rt = transformPanel.AddComponent<RectTransform>();
        rt.anchorMin = new Vector2(1f, 0.5f);
        rt.anchorMax = new Vector2(1f, 0.5f);
        rt.pivot = new Vector2(1f, 0.5f);
        rt.anchoredPosition = new Vector2(-24f, 15f);
        rt.sizeDelta = new Vector2(290f, 430f);

        Image bg = transformPanel.AddComponent<Image>();
        bg.sprite = pillSprite;
        bg.type = Image.Type.Sliced;
        bg.color = new Color(0.04f, 0.12f, 0.22f, 0.92f);

        Outline outline = transformPanel.AddComponent<Outline>();
        outline.effectColor = new Color(0.0f, 0.84f, 1.0f, 0.78f);
        outline.effectDistance = new Vector2(1.5f, -1.5f);

        // Título del bloque seleccionado
        GameObject tGO = new GameObject("SelectedTitle");
        tGO.transform.SetParent(transformPanel.transform, false);
        RectTransform rtT = tGO.AddComponent<RectTransform>();
        rtT.anchorMin = new Vector2(0f, 1f);
        rtT.anchorMax = new Vector2(1f, 1f);
        rtT.pivot = new Vector2(0.5f, 1f);
        rtT.anchoredPosition = new Vector2(0f, -10f);
        rtT.sizeDelta = new Vector2(-16f, 34f);
        selectedBlockTitle = tGO.AddComponent<Text>();
        selectedBlockTitle.font = boldFont;
        selectedBlockTitle.fontSize = 16;
        selectedBlockTitle.fontStyle = FontStyle.Bold;
        selectedBlockTitle.alignment = TextAnchor.MiddleCenter;
        selectedBlockTitle.color = new Color(1.0f, 0.88f, 0.35f, 1f);

        // Sliders: Tamaño, Rot X, Rot Y, Rot Z
        scaleSlider = CreateLabeledHorizontalSlider(transformPanel.transform, "Tamaño: 1.0x", -52f, 0.5f, 2.0f, 1.0f, out scaleValText);
        rotXSlider = CreateLabeledHorizontalSlider(transformPanel.transform, "Rot X: 0°", -118f, -180f, 180f, 0f, out rotXValText);
        rotYSlider = CreateLabeledHorizontalSlider(transformPanel.transform, "Rot Y: 0°", -184f, -180f, 180f, 0f, out rotYValText);
        rotZSlider = CreateLabeledHorizontalSlider(transformPanel.transform, "Rot Z: 0°", -250f, -180f, 180f, 0f, out rotZValText);

        // Botones inferiores dentro del panel: Mover Aquí y Resetear
        CreateDockButton(
            transformPanel.transform, "Btn_MoveToReticle", "📍 Mover al Círculo",
            new Vector2(0f, -135f), new Vector2(246f, 44f),
            new Color(0.08f, 0.32f, 0.44f, 0.95f),
            new Color(0.0f, 0.88f, 1.0f, 0.85f),
            Color.white,
            OnMoveSelectedToReticleClicked);

        CreateDockButton(
            transformPanel.transform, "Btn_ResetBlock", "↺ Resetear Escala/Giro",
            new Vector2(0f, -186f), new Vector2(246f, 40f),
            new Color(0.14f, 0.20f, 0.30f, 0.95f),
            new Color(0.70f, 0.80f, 0.90f, 0.70f),
            new Color(0.88f, 0.94f, 1f, 1f),
            OnResetSelectedTransformClicked);

        transformPanel.SetActive(false);
    }

    private Slider CreateLabeledHorizontalSlider(Transform parent, string labelText, float yFromTop, float min, float max, float initial, out Text valText)
    {
        GameObject lblGO = new GameObject("Lbl_" + labelText);
        lblGO.transform.SetParent(parent, false);
        RectTransform rtLbl = lblGO.AddComponent<RectTransform>();
        rtLbl.anchorMin = new Vector2(0f, 1f);
        rtLbl.anchorMax = new Vector2(1f, 1f);
        rtLbl.pivot = new Vector2(0.5f, 1f);
        rtLbl.anchoredPosition = new Vector2(0f, yFromTop);
        rtLbl.sizeDelta = new Vector2(-28f, 24f);

        valText = lblGO.AddComponent<Text>();
        valText.text = labelText;
        valText.font = regFont;
        valText.fontSize = 14;
        valText.alignment = TextAnchor.MiddleLeft;
        valText.color = new Color(0.82f, 0.94f, 1f, 1f);

        GameObject sliderGO = new GameObject("Slider_" + labelText);
        sliderGO.transform.SetParent(parent, false);
        RectTransform rtS = sliderGO.AddComponent<RectTransform>();
        rtS.anchorMin = new Vector2(0f, 1f);
        rtS.anchorMax = new Vector2(1f, 1f);
        rtS.pivot = new Vector2(0.5f, 1f);
        rtS.anchoredPosition = new Vector2(0f, yFromTop - 26f);
        rtS.sizeDelta = new Vector2(-32f, 28f);

        Slider s = sliderGO.AddComponent<Slider>();
        s.minValue = min;
        s.maxValue = max;
        s.value = initial;

        GameObject bg = new GameObject("Background");
        bg.transform.SetParent(sliderGO.transform, false);
        RectTransform rtBg = bg.AddComponent<RectTransform>();
        rtBg.anchorMin = new Vector2(0f, 0.35f);
        rtBg.anchorMax = new Vector2(1f, 0.65f);
        rtBg.sizeDelta = Vector2.zero;
        Image imgBg = bg.AddComponent<Image>();
        imgBg.sprite = pillSprite;
        imgBg.type = Image.Type.Sliced;
        imgBg.color = new Color(0.16f, 0.28f, 0.42f, 0.95f);

        GameObject fillArea = new GameObject("Fill Area");
        fillArea.transform.SetParent(sliderGO.transform, false);
        RectTransform rtFA = fillArea.AddComponent<RectTransform>();
        rtFA.anchorMin = new Vector2(0f, 0.35f);
        rtFA.anchorMax = new Vector2(1f, 0.65f);
        rtFA.sizeDelta = Vector2.zero;

        GameObject fill = new GameObject("Fill");
        fill.transform.SetParent(fillArea.transform, false);
        RectTransform rtF = fill.AddComponent<RectTransform>();
        rtF.anchorMin = Vector2.zero;
        rtF.anchorMax = Vector2.one;
        rtF.sizeDelta = Vector2.zero;
        Image imgF = fill.AddComponent<Image>();
        imgF.sprite = pillSprite;
        imgF.type = Image.Type.Sliced;
        imgF.color = new Color(0.0f, 0.85f, 1.0f, 1f);

        GameObject handleArea = new GameObject("Handle Slide Area");
        handleArea.transform.SetParent(sliderGO.transform, false);
        RectTransform rtHA = handleArea.AddComponent<RectTransform>();
        rtHA.anchorMin = Vector2.zero;
        rtHA.anchorMax = Vector2.one;
        rtHA.sizeDelta = Vector2.zero;

        GameObject handle = new GameObject("Handle");
        handle.transform.SetParent(handleArea.transform, false);
        RectTransform rtH = handle.AddComponent<RectTransform>();
        rtH.sizeDelta = new Vector2(28f, 28f);
        Image imgH = handle.AddComponent<Image>();
        imgH.sprite = knobSprite;
        imgH.color = Color.white;

        s.fillRect = rtF;
        s.handleRect = rtH;
        s.targetGraphic = imgH;
        s.onValueChanged.AddListener(_ => OnTransformSliderChanged());
        return s;
    }

    private void BuildVerifiedCheckBadge(Transform parent)
    {
        verifiedCheckBadge = new GameObject("AR_VerifiedGreenBadge");
        verifiedCheckBadge.transform.SetParent(parent, false);
        RectTransform rt = verifiedCheckBadge.AddComponent<RectTransform>();
        rt.anchorMin = new Vector2(0f, 0.5f);
        rt.anchorMax = new Vector2(0f, 0.5f);
        rt.pivot = new Vector2(0f, 0.5f);
        rt.anchoredPosition = new Vector2(28f, 40f);
        rt.sizeDelta = new Vector2(260f, 125f);

        Image bg = verifiedCheckBadge.AddComponent<Image>();
        bg.sprite = pillSprite;
        bg.type = Image.Type.Sliced;
        bg.color = new Color(0.04f, 0.42f, 0.22f, 0.94f);

        Outline outline = verifiedCheckBadge.AddComponent<Outline>();
        outline.effectColor = new Color(0.28f, 1.0f, 0.62f, 1f);
        outline.effectDistance = new Vector2(2.5f, -2.5f);

        GameObject txtGO = new GameObject("CheckText");
        txtGO.transform.SetParent(verifiedCheckBadge.transform, false);
        RectTransform rtTxt = txtGO.AddComponent<RectTransform>();
        rtTxt.anchorMin = Vector2.zero;
        rtTxt.anchorMax = Vector2.one;
        rtTxt.offsetMin = new Vector2(10f, 8f);
        rtTxt.offsetMax = new Vector2(-10f, -8f);

        Text txt = txtGO.AddComponent<Text>();
        txt.text = "✅\n¡CONEXIÓN CORRECTA!\nEnergía Solar Activa";
        txt.font = boldFont;
        txt.fontSize = 18;
        txt.fontStyle = FontStyle.Bold;
        txt.alignment = TextAnchor.MiddleCenter;
        txt.color = Color.white;

        verifiedCheckBadge.SetActive(false);
    }

    private Button CreateDockButton(
        Transform parent, string name, string label,
        Vector2 anchoredPos, Vector2 size,
        Color bgColor, Color borderColor, Color textColor,
        UnityEngine.Events.UnityAction onClick)
    {
        GameObject go = new GameObject(name);
        go.transform.SetParent(parent, false);
        RectTransform rt = go.AddComponent<RectTransform>();
        rt.anchorMin = new Vector2(0.5f, 0.5f);
        rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = anchoredPos;
        rt.sizeDelta = size;

        Image img = go.AddComponent<Image>();
        img.sprite = pillSprite;
        img.type = Image.Type.Sliced;
        img.color = bgColor;

        Outline outline = go.AddComponent<Outline>();
        outline.effectColor = borderColor;
        outline.effectDistance = new Vector2(1.5f, -1.5f);

        Button btn = go.AddComponent<Button>();
        btn.targetGraphic = img;
        btn.onClick.AddListener(onClick);

        GameObject txtGO = new GameObject("Text");
        txtGO.transform.SetParent(go.transform, false);
        RectTransform rtTxt = txtGO.AddComponent<RectTransform>();
        rtTxt.anchorMin = Vector2.zero;
        rtTxt.anchorMax = Vector2.one;
        rtTxt.offsetMin = new Vector2(6f, 2f);
        rtTxt.offsetMax = new Vector2(-6f, -2f);

        Text txt = txtGO.AddComponent<Text>();
        txt.text = label;
        txt.font = boldFont;
        txt.fontSize = 15;
        txt.fontStyle = FontStyle.Bold;
        txt.alignment = TextAnchor.MiddleCenter;
        txt.color = textColor;
        txt.raycastTarget = false;

        return btn;
    }

    private void RefreshBlockButtonStyles()
    {
        for (int i = 0; i < 3; i++)
        {
            if (blockButtonBgs[i] == null) continue;
            bool isPlaced = placedBlocks.ContainsKey((BlockType)i);
            blockButtonBgs[i].color = isPlaced
                ? new Color(0.06f, 0.40f, 0.34f, 0.96f)
                : new Color(0.08f, 0.20f, 0.34f, 0.94f);
        }
    }

    private void RefreshCableButtonVisual()
    {
        if (cableModeBg != null)
        {
            cableModeBg.color = isCablingMode
                ? new Color(0.88f, 0.62f, 0.08f, 0.98f)
                : new Color(0.18f, 0.24f, 0.38f, 0.95f);
        }
        if (cableModeText != null)
        {
            cableModeText.text = isCablingMode ? "🔌 Cableando..." : "🔌 Cablear";
            cableModeText.color = isCablingMode ? Color.black : new Color(1.0f, 0.92f, 0.55f, 1f);
        }
    }

    private void CreateLabReticle()
    {
        labReticle = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        labReticle.name = "AR_LabPlacementReticle";
        Destroy(labReticle.GetComponent<Collider>());
        labReticle.transform.localScale = new Vector3(0.22f, 0.002f, 0.22f);
        MeshRenderer mr = labReticle.GetComponent<MeshRenderer>();
        mr.sharedMaterial = matRingCyan;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        labReticle.SetActive(false);
    }

    private void InitMaterials()
    {
        Shader unlit = Shader.Find("Universal Render Pipeline/Unlit");
        if (unlit == null) unlit = Shader.Find("Unlit/Color");

        matRingCyan = CreateUnlitMat(unlit, new Color(0.0f, 0.88f, 1.0f, 0.78f));
        matRingGreen = CreateUnlitMat(unlit, new Color(0.10f, 0.98f, 0.48f, 0.92f));
        matRingIdle = CreateUnlitMat(unlit, new Color(0.75f, 0.85f, 0.95f, 0.35f));
        matCableNormal = CreateUnlitMat(unlit, new Color(0.15f, 0.65f, 1.0f, 1f));
        matCableGreen = CreateUnlitMat(unlit, new Color(0.08f, 0.98f, 0.45f, 1f));
        matPulseGold = CreateUnlitMat(unlit, new Color(1.0f, 0.90f, 0.20f, 1f));
    }

    private static Material CreateUnlitMat(Shader shader, Color col)
    {
        Material m = new Material(shader);
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", col);
        else m.color = col;
        return m;
    }

    private static float NormalizeAngle180(float angle)
    {
        angle %= 360f;
        if (angle > 180f) angle -= 360f;
        if (angle < -180f) angle += 360f;
        return angle;
    }
}
