// Builds the shader asset bundle the menu loads for ray traced shadows.
// Run from the command line (see ShaderBundle/README.md) or from the Seralyth menu in the editor.

using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

public static class BuildBundle
{
    private const string BundleName = "seralythshaders";
    private static readonly string[] ShaderPaths =
    {
        "Assets/Shaders/SeralythRayTracedShadows.shader",
        "Assets/Shaders/SeralythGodRays.shader",
        "Assets/Shaders/SeralythAmbientOcclusion.shader",
        "Assets/Shaders/SeralythReflections.shader",
    };

    [MenuItem("Seralyth/Build Shader Bundle")]
    public static void Build()
    {
        // Gorilla Tag PC runs on DirectX 11; 12 and Vulkan are included in case that ever changes
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64,
            new[] { GraphicsDeviceType.Direct3D11, GraphicsDeviceType.Direct3D12, GraphicsDeviceType.Vulkan });

        // URP strips every variant of a URP shader when the project has no URP asset, so one is set up here
        EnsureUrpAsset();

        // Newly added shader files need importing before they can be put in the bundle
        AssetDatabase.Refresh();
        foreach (string shaderPath in ShaderPaths)
            AssetImporter.GetAtPath(shaderPath).assetBundleName = BundleName;

        string output = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Build"));
        Directory.CreateDirectory(output);

        AssetBundleManifest manifest = BuildPipeline.BuildAssetBundles(output, BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.ForceRebuildAssetBundle, BuildTarget.StandaloneWindows64);
        if (manifest == null)
            throw new System.Exception("Shader bundle build failed.");

        // Copied straight into the plugin's embedded resources so the next plugin build picks it up
        string menuResources = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "Resources", BundleName));
        File.Copy(Path.Combine(output, BundleName), menuResources, true);
        Debug.Log($"[Seralyth] Built {BundleName} and copied it to {menuResources}");
    }

    private static void EnsureUrpAsset()
    {
        const string rendererPath = "Assets/Settings/URP_Renderer.asset";
        const string pipelinePath = "Assets/Settings/URP_Pipeline.asset";

        UniversalRenderPipelineAsset pipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(pipelinePath);
        if (pipeline == null)
        {
            Directory.CreateDirectory(Path.Combine(Application.dataPath, "Settings"));

            UniversalRendererData renderer = ScriptableObject.CreateInstance<UniversalRendererData>();
            AssetDatabase.CreateAsset(renderer, rendererPath);

            pipeline = UniversalRenderPipelineAsset.Create(renderer);
            AssetDatabase.CreateAsset(pipeline, pipelinePath);
            AssetDatabase.SaveAssets();
        }

        GraphicsSettings.defaultRenderPipeline = pipeline;
        QualitySettings.renderPipeline = pipeline;
    }
}
