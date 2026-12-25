// City buildings: one extruded mesh per block, drawn with a procedural window grid.
//
// uv.x runs along the wall in metres, uv.y is the height above the building's foot; roofs have
// uv.y below zero. The vertex colour is the wall tint, its alpha a random number per building.
// Sun and ambient are already pre-exposed by the time-of-day system, so only the lit windows
// multiply by the exposure themselves. Distance haze is the time-of-day fog pass.
Shader "SoraFlightLab/City"
{
    Properties
    {
        _WindowLight ("Lit window radiance", Float) = 0.05
        _LitShare ("Share of windows lit at night", Range(0, 1)) = 0.35
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float _WindowLight, _LitShare;
        CBUFFER_END
        ENDHLSL

        Pass
        {
            Name "UniversalForward"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            float4 _TOD_Exposure, _TOD_Up, _TOD_SunDir;

            struct A { float4 p : POSITION; float3 n : NORMAL; float2 uv : TEXCOORD0; half4 c : COLOR; };
            struct V { float4 cs : SV_POSITION; float3 ws : TEXCOORD0; float3 n : TEXCOORD1; float2 uv : TEXCOORD2; nointerpolation half4 c : TEXCOORD3; };

            V Vert(A i)
            {
                V o; o.ws = TransformObjectToWorld(i.p.xyz); o.cs = TransformWorldToHClip(o.ws); o.n = TransformObjectToWorldNormal(i.n); o.uv = i.uv; o.c = i.c;
                return o;
            }

            float Hash(float2 p) { p = frac(p * float2(0.1031, 0.1030)); p += dot(p, p.yx + 33.33); return frac((p.x + p.y) * p.x * 43.37); }
            // Share of a pixel of width w that lies between a and b, for a pattern of period 1.
            float Band(float x, float a, float b, float w) { return saturate((min(x + 0.5 * w, b) - max(x - 0.5 * w, a)) / w); }

            half4 Frag(V i) : SV_Target
            {
                float3 n = normalize(i.n), v = normalize(_WorldSpaceCameraPos - i.ws);
                bool wall = i.uv.y >= 0;
                float seed = i.c.a, curtain = step(0.6, seed);          // some towers are nearly all glass
                float2 cell = i.uv / float2(lerp(3.0, 1.6, curtain), 3.7), id = floor(cell), f = cell - id, w = max(fwidth(cell), 1e-4);
                float2 lo = lerp(float2(0.18, 0.28), float2(0.05, 0.12), curtain), hi = lerp(float2(0.82, 0.80), float2(0.95, 0.94), curtain);
                float mean = (hi.x - lo.x) * (hi.y - lo.y), blur = saturate(max(w.x, w.y) * 1.5 - 0.5);
                float glass = lerp(Band(f.x, lo.x, hi.x, min(w.x, 1)) * Band(f.y, lo.y, hi.y, min(w.y, 1)), mean, blur);
                glass *= wall ? 1 : 0;

                half3 albedo = wall ? lerp(i.c.rgb, half3(0.10, 0.13, 0.16), glass) : half3(0.30, 0.30, 0.29) * (0.8 + 0.4 * seed);
                Light sun = GetMainLight(TransformWorldToShadowCoord(i.ws));
                half3 direct = sun.color * sun.shadowAttenuation;
                half3 color = albedo * (SampleSH(n) + direct * saturate(dot(n, sun.direction)));

                // Glass mirrors the sky, more so at a grazing angle, and flashes in the sun.
                float3 r = reflect(-v, n);
                // Coated office glass reflects about a quarter even head-on.
                half fresnel = 0.25 + 0.75 * pow(1 - saturate(dot(n, v)), 5);
                color += glass * fresnel * (SampleSH(r) * 1.1 + direct * 6 * pow(saturate(dot(r, sun.direction)), 260));

                float night = saturate(0.35 - dot(_TOD_Up.xyz, _TOD_SunDir.xyz) * 6);
                float lit = lerp(step(1 - _LitShare, Hash(id + seed * 517.0)), _LitShare, blur);
                half3 lamp = lerp(half3(1.0, 0.72, 0.42), half3(0.85, 0.95, 1.0), lerp(step(0.5, Hash(id.yy + seed * 91.0)), 0.5, blur));
                color += lamp * (glass * lit * night * _WindowLight * (_TOD_Exposure.x > 0 ? _TOD_Exposure.x : 1));
                return half4(color, 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ColorMask 0
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            float4 Vert(float4 p : POSITION, float3 n : NORMAL) : SV_POSITION
            {
                float4 cs = TransformWorldToHClip(ApplyShadowBias(TransformObjectToWorld(p.xyz), TransformObjectToWorldNormal(n), _LightDirection));
            #if UNITY_REVERSED_Z
                cs.z = min(cs.z, UNITY_NEAR_CLIP_VALUE);
            #else
                cs.z = max(cs.z, UNITY_NEAR_CLIP_VALUE);
            #endif
                return cs;
            }
            half4 Frag() : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Vert(float4 p : POSITION) : SV_POSITION { return TransformObjectToHClip(p.xyz); }
            half4 Frag() : SV_Target { return 0; }
            ENDHLSL
        }
    }
}
