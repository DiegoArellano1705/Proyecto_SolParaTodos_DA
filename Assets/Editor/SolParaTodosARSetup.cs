using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.XR.ARSubsystems;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.InputSystem.XR;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
using Unity.XR.CoreUtils;

/// <summary>
/// Herramienta automática de Editor para armar el modo Realidad Aumentada (AR Foundation + ARCore)
/// de "Sol Para Todos":
/// - Configura el logo Assets/AR/Logo_SolParaTodos_AR.jpg y crea SolParaTodos_ImageLibrary.asset.
/// - Crea el visualizador de superficies horizontales (ARPlaneVisualizer.prefab).
/// - Genera Assets/Scenes/ARScene.unity con AR Session, XR Origin, TrackedImageManager, PlaneManager,
///   RaycastManager y ARSolarPanelController enlazado a CeldaFotovoltaica.prefab.
/// - Registra SampleScene y ARScene en Build Settings.
/// </summary>
public static class SolParaTodosARSetup
{
    private const string LogoPath = "Assets/AR/Logo_SolParaTodos_AR.jpg";
    private const string LibraryPath = "Assets/AR/SolParaTodos_ImageLibrary.asset";
    private const string PlaneMatPath = "Assets/AR/ARPlaneVisualizer.mat";
    private const string PlanePrefabPath = "Assets/AR/ARPlaneVisualizer.prefab";
    private const string SolarPrefabPath = "Assets/Prefabs/CeldaFotovoltaica.prefab";
    private const string ARScenePath = "Assets/Scenes/ARScene.unity";
    private const string MainScenePath = "Assets/Scenes/SampleScene.unity";

    [MenuItem("Sol Para Todos/Configurar Escena AR (AR Foundation)")]
    public static void SetupARSceneAndAssets()
    {
        // Guardar escena actual antes de crear/abrir ARScene
        string previousScenePath = SceneManager.GetActiveScene().path;
        EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo();

        // 1. Configurar textura del logo y crear Reference Image Library
        Texture2D logoTex = ConfigureLogoTexture();
        XRReferenceImageLibrary imageLibrary = CreateOrUpdateImageLibrary(logoTex);

        // 2. Crear prefab visualizador de superficies horizontales (piso/mesa)
        GameObject planePrefab = CreateOrUpdatePlanePrefab();

        // 3. Cargar prefab de la Celda Solar de la casa maya
        GameObject solarPanelPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(SolarPrefabPath);
        if (solarPanelPrefab == null)
        {
            Debug.LogError($"[SolParaTodos AR] No se encontró el prefab en {SolarPrefabPath}.");
        }

        // 4. Crear nueva escena ARScene.unity
        Scene arScene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        // 4.1 Directional Light
        GameObject lightGO = new GameObject("Directional Light");
        Light dirLight = lightGO.AddComponent<Light>();
        dirLight.type = LightType.Directional;
        dirLight.intensity = 1.25f;
        dirLight.color = new Color(1.0f, 0.96f, 0.88f, 1f);
        dirLight.shadows = LightShadows.Soft;
        lightGO.transform.rotation = Quaternion.Euler(50f, -30f, 0f);

        // 4.2 AR Session
        GameObject sessionGO = new GameObject("AR Session");
        ARSession arSession = sessionGO.AddComponent<ARSession>();
        sessionGO.AddComponent<ARInputManager>();

        // 4.3 XR Origin (AR Rig) + Camera Offset + Main Camera
        GameObject xrOriginGO = new GameObject("XR Origin (AR Rig)");
        XROrigin xrOrigin = xrOriginGO.AddComponent<XROrigin>();

        GameObject camOffsetGO = new GameObject("Camera Offset");
        camOffsetGO.transform.SetParent(xrOriginGO.transform, false);

        GameObject camGO = new GameObject("Main Camera");
        camGO.tag = "MainCamera";
        camGO.transform.SetParent(camOffsetGO.transform, false);

        Camera arCam = camGO.AddComponent<Camera>();
        arCam.clearFlags = CameraClearFlags.SolidColor;
        arCam.backgroundColor = Color.black;
        arCam.nearClipPlane = 0.05f;
        arCam.farClipPlane = 30f;

        camGO.AddComponent<ARCameraManager>();
        camGO.AddComponent<ARCameraBackground>();

        TrackedPoseDriver poseDriver = camGO.AddComponent<TrackedPoseDriver>();
        InputAction posAction = new InputAction("ARPosition", InputActionType.Value, expectedControlType: "Vector3");
        posAction.AddBinding("<HandheldARInputDevice>/devicePosition");
        posAction.AddBinding("<XRHMD>/centerEyePosition");
        poseDriver.positionInput = new InputActionProperty(posAction);

        InputAction rotAction = new InputAction("ARRotation", InputActionType.Value, expectedControlType: "Quaternion");
        rotAction.AddBinding("<HandheldARInputDevice>/deviceRotation");
        rotAction.AddBinding("<XRHMD>/centerEyeRotation");
        poseDriver.rotationInput = new InputActionProperty(rotAction);

        UniversalAdditionalCameraData camData = camGO.AddComponent<UniversalAdditionalCameraData>();
        camData.renderPostProcessing = false;

        xrOrigin.CameraFloorOffsetObject = camOffsetGO;
        xrOrigin.Camera = arCam;
        xrOrigin.RequestedTrackingOriginMode = XROrigin.TrackingOriginMode.Device;

        // 4.4 AR Managers en XR Origin
        ARPlaneManager planeManager = xrOriginGO.AddComponent<ARPlaneManager>();
        planeManager.requestedDetectionMode = PlaneDetectionMode.Horizontal;
        planeManager.planePrefab = planePrefab;

        ARRaycastManager raycastManager = xrOriginGO.AddComponent<ARRaycastManager>();

        ARTrackedImageManager imageManager = xrOriginGO.AddComponent<ARTrackedImageManager>();
        imageManager.referenceLibrary = imageLibrary;
        imageManager.requestedMaxNumberOfMovingImages = 1;
        SerializedObject soImgMgr = new SerializedObject(imageManager);
        SerializedProperty libProp = soImgMgr.FindProperty("m_SerializedLibrary");
        if (libProp != null) libProp.objectReferenceValue = imageLibrary;
        SerializedProperty maxMovingProp = soImgMgr.FindProperty("m_MaxNumberOfMovingImages");
        if (maxMovingProp != null) maxMovingProp.intValue = 1;
        soImgMgr.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(imageManager);

        // Desactivar PlaneManager al inicio para que no aparezcan planos azules antes de escanear el logo
        planeManager.enabled = false;

        // 4.5 EventSystem (Input System nuevo)
        GameObject esGO = new GameObject("EventSystem");
        esGO.AddComponent<EventSystem>();
        InputSystemUIInputModule uiModule = esGO.AddComponent<InputSystemUIInputModule>();
        uiModule.AssignDefaultActions();

        // 4.6 ARSolarPanelController
        GameObject controllerGO = new GameObject("ARController");
        ARSolarPanelController arController = controllerGO.AddComponent<ARSolarPanelController>();
        SerializedObject soCtrl = new SerializedObject(arController);
        soCtrl.FindProperty("arSession").objectReferenceValue = arSession;
        soCtrl.FindProperty("xrOrigin").objectReferenceValue = xrOrigin;
        soCtrl.FindProperty("trackedImageManager").objectReferenceValue = imageManager;
        soCtrl.FindProperty("referenceImageLibrary").objectReferenceValue = imageLibrary;
        soCtrl.FindProperty("planeManager").objectReferenceValue = planeManager;
        soCtrl.FindProperty("raycastManager").objectReferenceValue = raycastManager;
        soCtrl.FindProperty("arCamera").objectReferenceValue = arCam;
        soCtrl.FindProperty("solarPanelPrefab").objectReferenceValue = solarPanelPrefab;
        soCtrl.FindProperty("inversorPrefab").objectReferenceValue = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/DocumentosFBX/inversor_solar.fbx");
        soCtrl.FindProperty("bateriaPrefab").objectReferenceValue = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/DocumentosFBX/bateria_solar.fbx");
        soCtrl.FindProperty("matBlack").objectReferenceValue = AssetDatabase.LoadAssetAtPath<Material>("Assets/Materials/Black.mat");
        soCtrl.FindProperty("matWhitePlastic").objectReferenceValue = AssetDatabase.LoadAssetAtPath<Material>("Assets/Materials/WhitePlastic.mat");
        soCtrl.FindProperty("matDisplay").objectReferenceValue = AssetDatabase.LoadAssetAtPath<Material>("Assets/Materials/MaterialDisplay.mat");
        soCtrl.ApplyModifiedProperties();

        // 5. Marcar escena como sucia y guardar ARScene.unity
        EditorSceneManager.MarkSceneDirty(arScene);
        EditorSceneManager.SaveScene(arScene, ARScenePath);

        // 6. Registrar SampleScene y ARScene en EditorBuildSettings
        RegisterScenesInBuildSettings();

        // 7. Volver a abrir SampleScene para dejar al usuario en su escena principal
        if (!string.IsNullOrEmpty(previousScenePath) && System.IO.File.Exists(previousScenePath))
        {
            EditorSceneManager.OpenScene(previousScenePath, OpenSceneMode.Single);
        }
        else if (System.IO.File.Exists(MainScenePath))
        {
            EditorSceneManager.OpenScene(MainScenePath, OpenSceneMode.Single);
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Debug.Log("<color=cyan><b>[SolParaTodos AR]</b> ¡Escena ARScene, Reference Image Library y Build Settings configurados exitosamente!</color>");
        EditorUtility.DisplayDialog(
            "Sol Para Todos — AR Listo",
            "Se creó y configuró automáticamente:\n\n" +
            "• Assets/AR/SolParaTodos_ImageLibrary.asset (con el logo)\n" +
            "• Assets/AR/ARPlaneVisualizer.prefab\n" +
            "• Assets/Scenes/ARScene.unity (AR Session + XR Origin + Managers)\n" +
            "• SampleScene y ARScene registradas en Build Settings\n\n" +
            "Ya puedes compilar tu nuevo APK para Android.",
            "¡Excelente!");
    }

    private static Texture2D ConfigureLogoTexture()
    {
        AssetDatabase.ImportAsset(LogoPath, ImportAssetOptions.ForceSynchronousImport);
        TextureImporter importer = AssetImporter.GetAtPath(LogoPath) as TextureImporter;
        if (importer != null)
        {
            importer.textureType = TextureImporterType.Default;
            importer.isReadable = true;
            importer.npotScale = TextureImporterNPOTScale.None;
            importer.mipmapEnabled = false;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.SaveAndReimport();
        }
        return AssetDatabase.LoadAssetAtPath<Texture2D>(LogoPath);
    }

    private static XRReferenceImageLibrary CreateOrUpdateImageLibrary(Texture2D logoTex)
    {
        XRReferenceImageLibrary lib = AssetDatabase.LoadAssetAtPath<XRReferenceImageLibrary>(LibraryPath);
        if (lib == null)
        {
            lib = ScriptableObject.CreateInstance<XRReferenceImageLibrary>();
            AssetDatabase.CreateAsset(lib, LibraryPath);
        }

        if (lib.count == 0)
        {
            lib.Add();
        }

        if (logoTex != null)
        {
            lib.SetName(0, "Logo_SolParaTodos");
            lib.SetTexture(0, logoTex, true);
            lib.SetSpecifySize(0, true);
            lib.SetSize(0, new Vector2(0.15f, 0.15f));
        }

        EditorUtility.SetDirty(lib);
        AssetDatabase.SaveAssets();
        return lib;
    }

    private static GameObject CreateOrUpdatePlanePrefab()
    {
        Material planeMat = AssetDatabase.LoadAssetAtPath<Material>(PlaneMatPath);
        if (planeMat == null)
        {
            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit");
            if (unlit == null) unlit = Shader.Find("Unlit/Color");
            planeMat = new Material(unlit);
            planeMat.SetFloat("_Surface", 1f); // Transparent en URP
            planeMat.SetFloat("_Blend", 0f);
            planeMat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            planeMat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            planeMat.SetInt("_ZWrite", 0);
            planeMat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            planeMat.renderQueue = (int)RenderQueue.Transparent;
            if (planeMat.HasProperty("_BaseColor"))
            {
                planeMat.SetColor("_BaseColor", new Color(0.0f, 0.85f, 1.0f, 0.22f));
            }
            AssetDatabase.CreateAsset(planeMat, PlaneMatPath);
        }

        GameObject tempPlane = new GameObject("ARPlaneVisualizer");
        tempPlane.AddComponent<ARPlane>();
        tempPlane.AddComponent<ARPlaneMeshVisualizer>();
        tempPlane.AddComponent<MeshFilter>();
        MeshRenderer mr = tempPlane.AddComponent<MeshRenderer>();
        mr.sharedMaterial = planeMat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        tempPlane.AddComponent<MeshCollider>();

        GameObject savedPrefab = PrefabUtility.SaveAsPrefabAsset(tempPlane, PlanePrefabPath);
        Object.DestroyImmediate(tempPlane);
        return savedPrefab;
    }

    private static void RegisterScenesInBuildSettings()
    {
        List<EditorBuildSettingsScene> scenes = new List<EditorBuildSettingsScene>
        {
            new EditorBuildSettingsScene(MainScenePath, true),
            new EditorBuildSettingsScene(ARScenePath, true)
        };
        EditorBuildSettings.scenes = scenes.ToArray();
    }
}
