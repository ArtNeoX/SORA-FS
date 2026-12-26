// The aircraft on the Design page: lit by lamps that move with the camera, so it reads the same at any time of day.
Shader "SORA/Studio"
{
    Properties { [MainColor] _BaseColor("Colour", Color) = (1,1,1,1) }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" "Queue" = "Geometry" }
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        CBUFFER_START(UnityPerMaterial)
        half4 _BaseColor;
        CBUFFER_END
        struct A { float4 p : POSITION; float3 n : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
        struct V { float4 cs : SV_POSITION; float3 ws : TEXCOORD0; float3 n : TEXCOORD1; };
        V Vert(A i) { V o; UNITY_SETUP_INSTANCE_ID(i); o.ws = TransformObjectToWorld(i.p.xyz); o.cs = TransformWorldToHClip(o.ws); o.n = TransformObjectToWorldNormal(i.n); return o; }
        ENDHLSL

        Pass
        {
            Name "Forward" Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            half4 Frag(V i) : SV_Target
            {
                float3 n = normalize(i.n), v = GetWorldSpaceNormalizeViewDir(i.ws);
                float3 right = UNITY_MATRIX_V[0].xyz, up = UNITY_MATRIX_V[1].xyz, back = UNITY_MATRIX_V[2].xyz;
                float3 key = normalize(-0.55 * right + 0.75 * up + 0.55 * back), fill = normalize(0.9 * right + 0.1 * up + 0.35 * back);
                half sky = 0.5 + 0.5 * n.y, k = saturate(dot(n, key) * 0.85 + 0.15), f = saturate(dot(n, fill));
                half3 c = _BaseColor.rgb * (lerp(half3(0.10, 0.10, 0.11), half3(0.22, 0.24, 0.27), sky) + 0.60 * k * half3(1, 0.98, 0.95) + 0.14 * f * half3(0.8, 0.9, 1));
                // A soft highlight and a bright edge show how a surface curves.
                half shine = pow(saturate(dot(n, normalize(key + v))), 60), edge = pow(1 - saturate(dot(n, v)), 4);
                return half4(c + 0.16 * shine + 0.10 * edge * sky, 1);
            }
            ENDHLSL
        }
        Pass
        {
            Name "DepthOnly" Tags { "LightMode" = "DepthOnly" } ColorMask R
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            half Frag(V i) : SV_Target { return i.cs.z; }
            ENDHLSL
        }
        Pass
        {
            Name "DepthNormals" Tags { "LightMode" = "DepthNormals" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            half4 Frag(V i) : SV_Target { return half4(normalize(i.n), 0); }
            ENDHLSL
        }
    }
}
