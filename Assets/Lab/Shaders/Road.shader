// Roads and railways as ribbons laid over the terrain.
//
// uv0: x metres across from the centre line, y metres along, z width, w kind (0 road, 1 rail,
// 2 path). uv1.x: metres to the nearer end, so lane paint stops short of a junction.
// The ribbon is pulled a little toward the camera, which keeps it above the terrain mesh at
// distances where the terrain is coarser than the road.
Shader "SoraFlightLab/Road"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry+1" "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "UniversalForward"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            float4 _TOD_Up;
            struct A { float4 p : POSITION; float4 uv : TEXCOORD0; float2 end : TEXCOORD1; };
            struct V { float4 cs : SV_POSITION; float3 ws : TEXCOORD0; float4 uv : TEXCOORD1; float end : TEXCOORD2; };

            V Vert(A i)
            {
                V o; o.ws = TransformObjectToWorld(i.p.xyz); float3 c = _WorldSpaceCameraPos - o.ws; float d = length(c);
                o.cs = TransformWorldToHClip(o.ws + c / max(d, 1e-3) * min(d * 0.004, 6)); o.uv = i.uv; o.end = i.end.x;
                return o;
            }

            // Coverage of a line of half width h at x = c.
            float Line(float x, float c, float h, float w) { return saturate((h - abs(x - c)) / w + 0.5); }

            half4 Frag(V i) : SV_Target
            {
                float x = i.uv.x, along = i.uv.y, width = i.uv.z, w = max(fwidth(x), 1e-3), side = 0.5 * width - 0.3;
                half3 albedo = half3(0.060, 0.061, 0.064);
                if (i.uv.w > 1.5) albedo = half3(0.23, 0.22, 0.20);
                else if (i.uv.w > 0.5)
                {
                    albedo = lerp(half3(0.16, 0.14, 0.12), half3(0.10, 0.09, 0.08), step(0.5, frac(along / 0.65)) * saturate(1 - w * 3));
                    albedo = lerp(albedo, 0.33, Line(abs(x), 0.55, 0.05, w));
                }
                else if (width > 5)
                {
                    float lanes = max(2, round(width / 3.4)), lane = width / lanes, k = round(x / lane + 0.5 * lanes), at = (k - 0.5 * lanes) * lane;
                    float middle = abs(k - 0.5 * lanes) < 0.1 ? 1 : step(0.5, frac(along / 10));
                    float paint = max(k > 0.5 && k < lanes - 0.5 ? Line(x, at, 0.07, w) * middle : 0, Line(abs(x), side, 0.07, w));
                    albedo = lerp(albedo, 0.62, paint * saturate((i.end - 7) * 0.5));
                }
                Light sun = GetMainLight(TransformWorldToShadowCoord(i.ws));
                float3 up = normalize(_TOD_Up.xyz + float3(0, 1e-4, 0));
                return half4(albedo * (SampleSH(up) + sun.color * sun.shadowAttenuation * saturate(dot(up, sun.direction))), 1);
            }
            ENDHLSL
        }
    }
}
