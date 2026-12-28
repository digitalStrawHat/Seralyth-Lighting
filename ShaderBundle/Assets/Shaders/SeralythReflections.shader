// Seralyth - screen-space reflections.
//
// For every pixel it bounces the view ray off the surface (rebuilt from the depth buffer) and marches the reflected ray
// across the screen until it touches a surface, then shows the colour found there. Only what's on screen can be
// reflected, so reflections fade out near the screen edges and with distance instead of popping.
//
// Gorilla Tag's materials don't say how shiny they are, so by default only floors (upward-facing surfaces) reflect, and
// mostly at grazing angles (Fresnel), which reads as polished or wet ground rather than mirrors everywhere.
// Built for single-pass instanced VR like the other Seralyth shaders.

Shader "Hidden/Seralyth/Reflections"
{
    SubShader
    {
        Tags { "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "Reflections"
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
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"

            #define STEPS 40
            #define REFINE_STEPS 8

            float _SSRStrength;    // Reflection strength at grazing angles (0..1)
            float _SSRMaxDistance; // How far a reflected ray travels, in metres
            float _SSRThickness;   // How closely (metres) the ray must match a surface to count as a hit
            float _SSRFloorsOnly;  // 1 = only upward-facing surfaces reflect, 0 = everything
            float _SSRMaxViewDistance;

            float SceneEyeDepth(float2 uv)
            {
                float raw = SAMPLE_TEXTURE2D_X_LOD(_CameraDepthTexture, sampler_CameraDepthTexture, UnityStereoTransformScreenSpaceTex(uv), 0).r;
                return LinearEyeDepth(raw, _ZBufferParams);
            }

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
                    return 0;
                #else
                if (depth >= 0.999999)
                    return 0;
                #endif

                float3 position = ComputeWorldSpacePosition(uv, depth, UNITY_MATRIX_I_VP);
                float distanceToCamera = distance(position, _WorldSpaceCameraPos);
                if (distanceToCamera > _SSRMaxViewDistance)
                    return 0;

                float3 normal = normalize(cross(ddy(position), ddx(position)));
                if (dot(normal, _WorldSpaceCameraPos - position) < 0)
                    normal = -normal;

                float floorMask = lerp(1, saturate((normal.y - 0.6) / 0.3), _SSRFloorsOnly);
                if (floorMask <= 0)
                    return 0;

                float3 view = normalize(position - _WorldSpaceCameraPos);
                float3 reflected = reflect(view, normal);

                // Schlick Fresnel: weak looking straight down, strong at grazing angles
                float cosTheta = saturate(dot(-view, normal));
                float fresnel = 0.04 + 0.96 * pow(1 - cosTheta, 5);

                float noise = InterleavedGradientNoise(input.positionCS.xy, 0);
                float3 origin = position + normal * 0.02;

                // Steps grow along the ray: fine detail up close, reach further away
                float startT = 0.05;
                float lastT = 0;
                float hitT = -1;
                bool wasBehind = false;
                [loop] for (int i = 0; i < STEPS; i++)
                {
                    float t = startT * pow(max(_SSRMaxDistance / startT, 1.0), (i + noise) / STEPS);
                    float rayDepth;
                    float2 rayUV = WorldToUV(origin + reflected * t, rayDepth);
                    if (any(rayUV < 0) || any(rayUV > 1) || rayDepth <= 0)
                        break; // Left the screen: nothing to reflect

                    // Only a ray going from in front of the picture to behind it can have hit something
                    bool isBehind = rayDepth > SceneEyeDepth(rayUV);
                    if (isBehind && !wasBehind)
                    {
                        // Narrow down where exactly that happened
                        float lo = lastT, hi = t;
                        [unroll] for (int j = 0; j < REFINE_STEPS; j++)
                        {
                            float mid = (lo + hi) * 0.5;
                            float midDepth;
                            float2 midUV = WorldToUV(origin + reflected * mid, midDepth);
                            if (midDepth > SceneEyeDepth(midUV))
                                hi = mid;
                            else
                                lo = mid;
                        }

                        // Did it touch a surface, or just slip behind the outline of something floating in front of it?
                        // On a real surface the picture's depth is smooth here and matches the ray. At an outline it
                        // jumps from the background to the object; counting that as a hit smears the object's edge all
                        // the way down to the floor. Keep going instead: the ray may still hit something further on.
                        float loDepth, hiDepth;
                        float2 loUV = WorldToUV(origin + reflected * lo, loDepth);
                        float2 hiUV = WorldToUV(origin + reflected * hi, hiDepth);
                        float loScene = SceneEyeDepth(loUV);
                        float hiScene = SceneEyeDepth(hiUV);
                        float tolerance = _SSRThickness + hiDepth * 0.01;
                        if (hiDepth - hiScene < tolerance && abs(loScene - hiScene) < tolerance)
                        {
                            hitT = hi;
                            break;
                        }
                    }
                    wasBehind = isBehind;
                    lastT = t;
                }

                if (hitT < 0)
                    return 0;

                float hitDepth;
                float2 hitUV = WorldToUV(origin + reflected * hitT, hitDepth);
                half3 color = SAMPLE_TEXTURE2D_X_LOD(_CameraOpaqueTexture, sampler_CameraOpaqueTexture, UnityStereoTransformScreenSpaceTex(hitUV), 0).rgb;

                // Fade near the screen edges and the end of the ray, so missing info never shows as a hard cut
                float2 edge = min(hitUV, 1 - hitUV);
                float edgeFade = saturate(min(edge.x, edge.y) * 10);
                float rayFade = 1 - saturate(hitT / _SSRMaxDistance);
                float viewFade = saturate((_SSRMaxViewDistance - distanceToCamera) / 5);

                float alpha = _SSRStrength * lerp(0.25, 1, fresnel) * floorMask * edgeFade * rayFade * viewFade;
                return half4(color, saturate(alpha));
            }
            ENDHLSL
        }
    }
}
