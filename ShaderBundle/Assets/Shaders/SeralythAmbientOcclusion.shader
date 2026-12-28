// Seralyth - screen-space ambient occlusion.
//
// Darkens creases, corners and the ground right under things, where light from the sky can't reach as well. For every
// pixel it rebuilds the world position and surface direction from the depth buffer, then checks a handful of nearby
// points in the half-sphere above the surface: the more of them are buried inside other geometry, the darker the pixel.
// Points much further in front than the search radius are ignored, so a gorilla in front of a wall doesn't cast a halo.
//
// Built for single-pass instanced VR like the other Seralyth shaders: each eye projects its points with its own matrix.

Shader "Hidden/Seralyth/AmbientOcclusion"
{
    SubShader
    {
        Tags { "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "AmbientOcclusion"
            ZTest Always
            ZWrite Off
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha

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

            #define SAMPLES 12

            float _AORadius;      // Search radius in metres
            float _AOIntensity;   // How dark full occlusion gets (0..1)
            float _AOMaxDistance; // No AO beyond this distance from the camera

            // Explicit mip 0 everywhere: these run inside loops, where screen derivatives aren't defined
            float SceneEyeDepth(float2 uv)
            {
                float raw = SAMPLE_TEXTURE2D_X_LOD(_CameraDepthTexture, sampler_CameraDepthTexture, UnityStereoTransformScreenSpaceTex(uv), 0).r;
                return LinearEyeDepth(raw, _ZBufferParams);
            }

            // Projects a world point into this eye's screen; eyeDepth is its distance along the view direction
            float2 WorldToUV(float3 world, out float eyeDepth)
            {
                float4 clip = mul(UNITY_MATRIX_VP, float4(world, 1));
                eyeDepth = clip.w;
                float2 uv = clip.xy / max(clip.w, 1e-5) * 0.5 + 0.5;
                #if UNITY_UV_STARTS_AT_TOP
                uv.y = 1 - uv.y;
                #endif
                return uv;
            }

            half4 Fragment(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord;

                float depth = SampleSceneDepth(uv);
                #if UNITY_REVERSED_Z
                if (depth <= 0.000001)
                    return 0; // Sky
                #else
                if (depth >= 0.999999)
                    return 0;
                #endif

                float3 position = ComputeWorldSpacePosition(uv, depth, UNITY_MATRIX_I_VP);
                float distanceToCamera = distance(position, _WorldSpaceCameraPos);
                if (distanceToCamera > _AOMaxDistance)
                    return 0;

                float3 normal = normalize(cross(ddy(position), ddx(position)));
                if (dot(normal, _WorldSpaceCameraPos - position) < 0)
                    normal = -normal;

                // A random spin per pixel turns banding into fine grain
                float noise = InterleavedGradientNoise(input.positionCS.xy, 0);
                float3 helper = abs(normal.y) < 0.99 ? float3(0, 1, 0) : float3(1, 0, 0);
                float3 tangent = normalize(cross(normal, helper));
                float3 bitangent = cross(normal, tangent);
                float spinSin, spinCos;
                sincos(noise * 6.2831853, spinSin, spinCos);
                float3 t = tangent * spinCos + bitangent * spinSin;
                float3 b = cross(normal, t);

                // Bigger radius further away, so distant scenery still shows some depth
                float radius = _AORadius * (1 + distanceToCamera * 0.02);
                float3 origin = position + normal * 0.02;

                float occlusion = 0;
                [loop] for (int i = 0; i < SAMPLES; i++)
                {
                    // Points spiral out over the half-sphere, denser near the surface normal
                    float f = (i + 0.5) / SAMPLES;
                    float angle = i * 2.39996323; // Golden angle
                    float r = sqrt(f);
                    float3 dir = t * (cos(angle) * r) + b * (sin(angle) * r) + normal * sqrt(1 - f);

                    // Most points close to the surface, where contact darkening matters most
                    float scale = frac(f + noise * 0.618);
                    scale = lerp(0.1, 1, scale * scale);

                    float sampleDepth;
                    float2 sampleUV = WorldToUV(origin + dir * radius * scale, sampleDepth);
                    if (any(sampleUV < 0) || any(sampleUV > 1) || sampleDepth <= 0)
                        continue;

                    float sceneDepth = SceneEyeDepth(sampleUV);
                    float buried = sampleDepth - sceneDepth; // > 0: something is in front of this point

                    // Ignore occluders far in front of the point (a separate object, not this crease)
                    float inRange = smoothstep(0, 1, radius / max(abs(buried), 1e-3));
                    occlusion += (buried > 0.02 ? 1 : 0) * inRange;
                }

                occlusion /= SAMPLES;

                float fade = saturate((_AOMaxDistance - distanceToCamera) / 5);
                return half4(0, 0, 0, saturate(occlusion * _AOIntensity) * fade);
            }
            ENDHLSL
        }
    }
}
