// Seralyth Menu - god rays (prototype).
//
// A full-screen pass drawn after the scene. For every pixel it walks across the screen towards where the sun/moon is,
// counting how much open sky it passes over. Pixels whose path to the sun crosses lots of sky glow; pixels whose path is
// blocked by a tree, wall or gorilla stay dark. Added on top of the picture, that makes beams that fan out from the sun
// and get cut by anything in front of it (screen-space light scattering, as in GPU Gems 3, chapter 13).
//
// "Sky" is anything the depth buffer says is at the far plane or further than _SkyDistance, so it works with both a
// real skybox and the big sky dome meshes the maps use. Built for single-pass instanced VR like the shadow shader: the
// sun is projected separately for each eye, so the beams line up in both.

Shader "Hidden/Seralyth/GodRays"
{
    SubShader
    {
        Tags { "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "GodRays"
            ZTest Always
            ZWrite Off
            Cull Off
            Blend One One // Light is added on top of the picture

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Fragment
            #pragma target 4.5
            #pragma multi_compile_local _ SERALYTH_STEREO_INSTANCING
            #if defined(SERALYTH_STEREO_INSTANCING) && !defined(STEREO_INSTANCING_ON)
                #define STEREO_INSTANCING_ON
            #endif

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            #define SAMPLES 40

            float3 _SunDirection;  // Unit vector towards the sun/moon
            float4 _RayColor;      // rgb = colour, a = overall strength
            float _RayDensity;     // How much of the way to the sun each pixel looks (0..1)
            float _RayDecay;       // How fast samples further along count less
            float _SkyDistance;    // Anything further than this (metres) counts as sky

            float SkyMask(float2 uv)
            {
                // Explicit mip 0: a plain sample needs screen derivatives, which aren't defined inside the march loop
                float depth = SAMPLE_TEXTURE2D_X_LOD(_CameraDepthTexture, sampler_CameraDepthTexture, UnityStereoTransformScreenSpaceTex(uv), 0).r;
                #if UNITY_REVERSED_Z
                if (depth <= 0.000001)
                    return 1;
                #else
                if (depth >= 0.999999)
                    return 1;
                #endif
                return saturate((LinearEyeDepth(depth, _ZBufferParams) - _SkyDistance) / (_SkyDistance * 0.25));
            }

            half4 Fragment(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord;

                // Where the sun is on this eye's screen. A direction (w = 0) projects to the point at infinity.
                float4 sunClip = mul(UNITY_MATRIX_VP, float4(_SunDirection, 0));
                if (sunClip.w <= 0.0001)
                    return 0; // Sun is behind you
                float2 sunUV = sunClip.xy / sunClip.w * 0.5 + 0.5;
                #if UNITY_UV_STARTS_AT_TOP
                sunUV.y = 1 - sunUV.y;
                #endif

                // Fade out as the sun leaves the screen, so beams don't pop when you turn away
                float2 offscreen = max(0, abs(sunUV - 0.5) - 0.5);
                float onScreen = saturate(1 - length(offscreen) * 1.5);
                if (onScreen <= 0)
                    return 0;

                float2 delta = (sunUV - uv) * (_RayDensity / SAMPLES);
                // Per-pixel jitter hides the banding from taking few samples
                float jitter = InterleavedGradientNoise(input.positionCS.xy, 0);
                float2 sampleUV = uv + delta * jitter;

                float illumination = 0;
                float weight = 1;
                float total = 0;
                [loop] for (int i = 0; i < SAMPLES; i++)
                {
                    if (any(sampleUV < 0) || any(sampleUV > 1))
                        break;
                    illumination += SkyMask(sampleUV) * weight;
                    total += weight;
                    weight *= _RayDecay;
                    sampleUV += delta;
                }
                illumination /= max(total, 1e-4);

                // Brightest close to the sun on screen, and no extra glow on the sky itself (it's already bright)
                float nearSun = saturate(1 - distance(uv, sunUV) * 1.2);
                float beams = illumination * nearSun * nearSun * (1 - SkyMask(uv) * 0.7);

                return half4(_RayColor.rgb * beams * _RayColor.a * onScreen, 0);
            }
            ENDHLSL
        }
    }
}
