// Seralyth Menu - ray traced shadows.
//
// A full-screen pass drawn after the scene. For every pixel it rebuilds the world position from the depth buffer, then
// traces a ray towards each light (the sun/moon sky point and nearby light points) against a simplified copy of every
// gorilla (capsules that follow its skeleton) and nearby objects (spheres). Where a ray passes close to a capsule the
// pixel darkens, with a soft edge that widens with distance, like a real penumbra.
//
// Capsules are grouped per caster with a bounding sphere, so a ray that misses a player skips all of its capsules.
// Built for single-pass instanced VR (both eyes in one draw), which is what Gorilla Tag uses on PC.

Shader "Hidden/Seralyth/RayTracedShadows"
{
    SubShader
    {
        Tags { "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "RayTracedShadows"
            ZTest Always
            ZWrite Off
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Fragment
            #pragma target 4.5
            // Unity strips its own stereo keyword from projects without a VR plugin, so the menu turns this one on for
            // the headset camera instead, and it switches on single-pass instanced stereo before the includes.
            #pragma multi_compile_local _ SERALYTH_STEREO_INSTANCING
            #if defined(SERALYTH_STEREO_INSTANCING) && !defined(STEREO_INSTANCING_ON)
                #define STEREO_INSTANCING_ON
            #endif

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            #define MAX_CAPSULES 320
            #define MAX_GROUPS 48
            #define MAX_LIGHTS 4

            // Capsule i: [2i] = end A (xyz) + radius (w), [2i+1] = end B (xyz). A sphere has A == B.
            float4 _Capsules[MAX_CAPSULES * 2];
            // Group g: bounds centre (xyz) + radius (w); first capsule (x) and count (y); how lit it is by each light.
            float4 _GroupBounds[MAX_GROUPS];
            float4 _GroupRanges[MAX_GROUPS];
            float4 _GroupLit[MAX_GROUPS];
            int _GroupCount;

            // Light l: xyz = direction towards the light (w = 0) or the light's position (w = 1).
            // Params: x = strength, y = range (point lights), z = softness (penumbra growth per metre).
            float4 _Lights[MAX_LIGHTS];
            float4 _LightParams[MAX_LIGHTS];
            int _LightCount;

            float _ShadowOpacity;
            float _MaxDistance;
            float _FadeRange; // Distance from caster to surface at which a shadow has faded out completely

            float CapsuleDistance(float3 p, float3 a, float3 b, float r)
            {
                float3 ab = b - a;
                float s = saturate(dot(p - a, ab) / max(dot(ab, ab), 1e-6));
                return length(p - (a + ab * s)) - r;
            }

            // How much a capsule blocks a ray from origin along dir (0 = not at all, 1 = fully), with a soft edge.
            float CapsuleOcclusion(float3 origin, float3 dir, float maxT, float3 a, float3 b, float r, float softness)
            {
                float3 ab = b - a;
                float abLength = max(dot(ab, ab), 1e-6);

                // Closest approach between the ray and the segment, refined twice
                float s = 0.5;
                float t = 0;
                [unroll] for (int i = 0; i < 2; i++)
                {
                    t = clamp(dot(a + ab * s - origin, dir), 0, maxT);
                    s = saturate(dot(origin + dir * t - a, ab) / abLength);
                }
                t = clamp(dot(a + ab * s - origin, dir), 0, maxT);
                // t == 0 means the capsule's nearest point is level with or behind the ray's start. Don't skip it: with a
                // low light (a lamp a few metres away) the ray from a floor pixel right under a hand can start inside the
                // hand, and skipping it cut a lit crescent out of the shadow. At t == 0 this measures how far the ray's
                // start is from the capsule, so only a start point inside (or touching) the capsule gets darkened.

                // How far the ray passes from the capsule's centre line, and how wide the blurry edge is at that distance.
                // The further the caster is from the surface (t), the wider the blur, like a real light source.
                float axisDistance = length(origin + dir * t - (a + ab * s));
                float penumbra = softness * t + 0.004;

                // Soft edge spanning [r - penumbra, r + penumbra]: sharp up close, blurry further away
                float occlusion = 1 - smoothstep(r - penumbra, r + penumbra, axisDistance);

                // Once the blur is wider than the part itself, the light gets around it and the core lightens
                occlusion *= saturate(r * 1.5 / penumbra);

                // And everything fades with distance, so a hand held high casts a faint shadow
                occlusion *= saturate(1 - t / _FadeRange);
                return occlusion;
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
                if (distance(position, _WorldSpaceCameraPos) > _MaxDistance)
                    return 0;

                // Surface normal from neighbouring pixels; rays start slightly off the surface to avoid self-hits
                float3 normal = normalize(cross(ddy(position), ddx(position)));
                if (dot(normal, _WorldSpaceCameraPos - position) < 0)
                    normal = -normal;
                float3 origin = position + normal * 0.02;

                float shadow = 0;
                for (int l = 0; l < _LightCount && l < MAX_LIGHTS; l++)
                {
                    float4 light = _Lights[l];
                    float4 lightParams = _LightParams[l];

                    float3 dir;
                    float maxT;
                    float strength = lightParams.x;
                    if (light.w > 0.5)
                    {
                        float3 toLight = light.xyz - origin;
                        maxT = length(toLight) - 0.1;
                        dir = toLight / max(length(toLight), 1e-4);
                        strength *= saturate(1 - length(toLight) / lightParams.y);
                    }
                    else
                    {
                        dir = light.xyz;
                        maxT = 40;
                    }

                    if (strength <= 0.01 || maxT <= 0)
                        continue;

                    float occlusion = 0;
                    for (int g = 0; g < _GroupCount && g < MAX_GROUPS; g++)
                    {
                        float lit = _GroupLit[g][l];
                        if (lit <= 0.01)
                            continue;

                        // Skip the whole caster if the ray can't come near its bounding sphere
                        float4 bounds = _GroupBounds[g];
                        float tc = clamp(dot(bounds.xyz - origin, dir), 0, maxT);
                        float reach = bounds.w + lightParams.z * tc + 0.05;
                        // (tc is clamped to 0, so a ray starting inside the bounds is never skipped, even when the
                        // centre is behind it, e.g. a hand reaching out towards a low lamp)
                        if (length(origin + dir * tc - bounds.xyz) > reach)
                            continue;

                        int first = (int)_GroupRanges[g].x;
                        int count = (int)_GroupRanges[g].y;
                        for (int c = first; c < first + count && c < MAX_CAPSULES; c++)
                        {
                            float4 a = _Capsules[c * 2];
                            float3 b = _Capsules[c * 2 + 1].xyz;

                            // Where is this pixel relative to the capsule?
                            float3 ab = b - a.xyz;
                            float3 closest = a.xyz + ab * saturate(dot(position - a.xyz, ab) / max(dot(ab, ab), 1e-6));
                            float3 radial = position - closest;
                            float surfaceDistance = length(radial) - a.w;

                            if (surfaceDistance < 0.04)
                            {
                                // A pixel on the gorilla's own skin faces away from its bone; that's the caster itself.
                                // A floor or wall pixel under a hand faces back towards it, so it still gets shaded.
                                float facing = dot(normal, radial / max(length(radial), 1e-5));
                                if (facing > 0)
                                    continue;

                                // A floor pixel inside the capsule (fingers sunk into the ground) is in full contact shadow
                                if (surfaceDistance <= 0)
                                {
                                    occlusion = max(occlusion, lit);
                                    continue;
                                }
                            }

                            occlusion = max(occlusion, CapsuleOcclusion(origin, dir, maxT, a.xyz, b, a.w, lightParams.z) * lit);
                        }
                    }

                    shadow = max(shadow, occlusion * strength);
                }

                // Fade out towards the edge of the traced range instead of cutting off
                float fade = saturate((_MaxDistance - distance(position, _WorldSpaceCameraPos)) / 5);
                return half4(0, 0, 0, shadow * _ShadowOpacity * fade);
            }
            ENDHLSL
        }
    }
}
