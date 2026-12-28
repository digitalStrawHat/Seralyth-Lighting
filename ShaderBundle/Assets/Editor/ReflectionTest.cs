// Renders a small scene (objects floating above and standing on a floor) with the reflections shader and saves a PNG, so
// shader changes can be checked without starting the game. Run WITHOUT -nographics:
//   Unity.exe -batchmode -quit -projectPath ShaderBundle -executeMethod ReflectionTest.Run -testOutput <file.png>

using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

public static class ReflectionTest
{
    private static Pass pass;

    public static void Run()
    {
        string[] args = System.Environment.GetCommandLineArgs();
        int index = System.Array.IndexOf(args, "-testOutput");
        string output = index >= 0 ? args[index + 1] : Path.GetFullPath("Build/reflection-test.png");

        ShaderUtil.allowAsyncCompilation = false;
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(0.45f, 0.45f, 0.5f);

        Light sun = new GameObject("Sun").AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.transform.rotation = Quaternion.Euler(50f, 30f, 0f);

        Add(PrimitiveType.Plane, new Vector3(0f, 0f, 5f), new Vector3(3f, 1f, 3f), new Color(0.35f, 0.35f, 0.38f));
        Add(PrimitiveType.Sphere, new Vector3(-1.6f, 1.0f, 4f), Vector3.one, Color.red);               // Floating
        Add(PrimitiveType.Cube, new Vector3(0f, 0.8f, 4f), Vector3.one * 0.6f, Color.green);           // Floating
        Add(PrimitiveType.Sphere, new Vector3(1.6f, 0.5f, 5f), Vector3.one, Color.yellow);             // On the floor
        Add(PrimitiveType.Cylinder, new Vector3(3f, 1f, 6f), new Vector3(0.3f, 1f, 0.3f), Color.cyan); // Standing

        // Top row: old shader (if present), bottom row: current one. Left: eye level, right: looking down from higher up
        Camera camera = new GameObject("Camera").AddComponent<Camera>();
        camera.fieldOfView = 70f;
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = new Color(0.5f, 0.7f, 0.9f);
        const int width = 900, height = 675;
        RenderTexture target = new RenderTexture(width, height, 24);
        camera.targetTexture = target;
        Texture2D image = new Texture2D(width * 2, height * 2, TextureFormat.RGB24, false);

        (string path, float thickness, int row)[] shaders =
        {
            ("Assets/Shaders/ReflectionsOld.shader", 0.35f, 1),
            ("Assets/Shaders/SeralythReflections.shader", 0.05f, 0),
        };
        (Vector3 position, float pitch)[] views = { (new Vector3(0.4f, 1.2f, 0f), 12f), (new Vector3(0.4f, 3f, 0.5f), 32f) };

        int runs = 0;
        RenderPipelineManager.beginCameraRendering += Enqueue;
        foreach ((string path, float thickness, int row) in shaders)
        {
            Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
            if (shader == null)
                continue;

            Material material = new Material(shader);
            material.SetFloat("_SSRStrength", 1f);
            material.SetFloat("_SSRMaxDistance", 12f);
            material.SetFloat("_SSRThickness", thickness);
            material.SetFloat("_SSRFloorsOnly", 1f);
            material.SetFloat("_SSRMaxViewDistance", 35f);
            pass = new Pass(material);

            for (int view = 0; view < views.Length; view++)
            {
                camera.transform.position = views[view].position;
                camera.transform.rotation = Quaternion.Euler(views[view].pitch, 0f, 0f);
                camera.Render();
                camera.Render();
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, width, height), view * width, row * height);
            }
            runs += pass.Runs;
        }
        RenderPipelineManager.beginCameraRendering -= Enqueue;

        image.Apply();
        File.WriteAllBytes(output, image.EncodeToPNG());
        Debug.Log($"[ReflectionTest] {SystemInfo.graphicsDeviceType}, pass ran {runs}x, saved {output}");
    }

    private static void Add(PrimitiveType type, Vector3 position, Vector3 scale, Color color)
    {
        GameObject item = GameObject.CreatePrimitive(type);
        item.transform.position = position;
        item.transform.localScale = scale;
        Material material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
        material.SetColor("_BaseColor", color);
        material.SetFloat("_Smoothness", 0f);
        item.GetComponent<Renderer>().sharedMaterial = material;
    }

    private static void Enqueue(ScriptableRenderContext context, Camera camera)
    {
        if (camera.cameraType == CameraType.Game)
            camera.GetUniversalAdditionalCameraData().scriptableRenderer.EnqueuePass(pass);
    }

    private class Pass : ScriptableRenderPass
    {
        public int Runs;
        private readonly Material material;

        private class PassData
        {
            public Material material;
        }

        public Pass(Material material)
        {
            this.material = material;
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
            ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Color);
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            UniversalResourceData resources = frameData.Get<UniversalResourceData>();
            if (!resources.cameraDepthTexture.IsValid() || !resources.cameraOpaqueTexture.IsValid())
                return;

            Runs++;
            using IRasterRenderGraphBuilder builder = renderGraph.AddRasterRenderPass("Reflection test", out PassData data);
            data.material = material;
            builder.UseTexture(resources.cameraDepthTexture);
            builder.UseTexture(resources.cameraOpaqueTexture);
            builder.SetRenderAttachment(resources.activeColorTexture, 0);
            builder.SetRenderFunc((PassData passData, RasterGraphContext context) =>
                Blitter.BlitTexture(context.cmd, new Vector4(1f, 1f, 0f, 0f), passData.material, 0));
        }
    }
}
