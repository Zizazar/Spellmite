Shader "Spellmite/Enemy Ash"
{
    Properties
    {
        _BaseMap("Source Albedo", 2D) = "white" {}
        _BaseColor("Source Tint", Color) = (1, 1, 1, 1)
        _AlphaCutoff("Source Alpha Cutoff", Float) = 0
        _PointSample("Point Sample", Float) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }

        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                float _AlphaCutoff;
                float _PointSample;
            CBUFFER_END

            struct Attributes
            {
                float4 position : POSITION;
                float4 sourceUV : COLOR;
                float3 uvAndAge : TEXCOORD0;
            };

            struct Varyings
            {
                float4 position : SV_POSITION;
                float3 uvAndAge : TEXCOORD0;
                half4 albedo : TEXCOORD1;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.position = TransformObjectToHClip(input.position.xyz);
                output.uvAndAge = input.uvAndAge;
                // Color carries the original mesh UV as two unsigned 16-bit values.
                float4 bytes = round(input.sourceUV * 255.0);
                float2 uv = (bytes.xz * 256.0 + bytes.yw) / 65535.0;
                if (_PointSample > 0.5)
                    output.albedo = SAMPLE_TEXTURE2D_LOD(_BaseMap, sampler_PointRepeat, uv, 0) * _BaseColor;
                else
                    output.albedo = SAMPLE_TEXTURE2D_LOD(_BaseMap, sampler_BaseMap, uv, 0) * _BaseColor;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                clip(input.albedo.a - _AlphaCutoff);
                float2 p = input.uvAndAge.xy * 2.0 - 1.0;
                float shape = 1.0 - smoothstep(0.35, 0.95, abs(p.x) * 0.38 + abs(p.y) * 0.3 + dot(p, p) * 0.5);
                float age = saturate(input.uvAndAge.z);
                half ash = 0.025 + dot(input.albedo.rgb, half3(0.2126, 0.7152, 0.0722)) * 0.08;
                half3 color = lerp(input.albedo.rgb, ash.xxx, smoothstep(0.0, 0.62, age));
                return half4(color, shape * (1.0 - smoothstep(0.35, 1.0, age)));
            }
            ENDHLSL
        }
    }
}
