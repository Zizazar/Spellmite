Shader "Spellmite/Lift Beam"
{
    Properties
    {
        _Tint("Tint", Color) = (0.886, 0.941, 1, 1)
        _Opacity("Opacity", Range(0, 1)) = 0.22
        [HideInInspector] _Visibility("Visibility", Range(0, 1)) = 1
        [HideInInspector] _PreviewTime("Preview Time", Float) = -1
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent+1" }

        Pass
        {
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Blend One OneMinusSrcAlpha, Zero One
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Tint;
                half _Opacity;
                half _Visibility;
                float _PreviewTime;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
                float3 flowPosition : TEXCOORD2;
                float2 heightAndDepth : TEXCOORD3;
            };

            Varyings Vert(Attributes input)
            {
                VertexPositionInputs position = GetVertexPositionInputs(input.positionOS);
                Varyings output;
                output.positionCS = position.positionCS;
                output.positionWS = position.positionWS;
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.flowPosition = input.positionOS;
                output.heightAndDepth = float2(input.uv.y, -position.positionVS.z);
                return output;
            }

            float Hash(float2 p)
            {
                p = frac(p * float2(0.1031, 0.11369));
                p += dot(p, p.yx + 19.19);
                return frac(p.x * p.y);
            }

            float Noise(float2 p)
            {
                float2 cell = floor(p);
                float2 f = frac(p);
                f *= f * (3.0 - 2.0 * f);
                float low = lerp(Hash(cell), Hash(cell + float2(1, 0)), f.x);
                float high = lerp(Hash(cell + float2(0, 1)), Hash(cell + float2(1, 1)), f.x);
                return lerp(low, high, f.y);
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float height = input.heightAndDepth.x;
                half ends = smoothstep(0.0, 0.16, height) * (1.0 - smoothstep(0.54, 1.0, height));
                half facing = abs(dot(normalize(input.normalWS), GetWorldSpaceNormalizeViewDir(input.positionWS)));
                half sides = smoothstep(0.04, 0.86, facing);

                float eyeDepth = input.heightAndDepth.y;
                float depth = SampleSceneDepth(GetNormalizedScreenSpaceUV(input.positionCS));
                float surfaceDepth = IsPerspectiveProjection() ? LinearEyeDepth(depth, _ZBufferParams) : LinearDepthToEyeDepth(depth);
                half intersection = saturate((surfaceDepth - eyeDepth) * 2.7);
                half nearFade = smoothstep(0.15, 0.8, eyeDepth);

                float3 p = input.flowPosition;
                float time = _PreviewTime >= 0.0 ? _PreviewTime : _Time.y;
                float crossBeam = dot(p.xz, float2(1.6, 1.2));
                float drift = p.y * 0.82 - time * 0.33;
                half flow = Noise(float2(crossBeam, drift));
                half filaments = Noise(float2(-p.z * 2.7 + p.x * 1.3 + flow, drift * 0.4 + 7.1));
                half movement = lerp(0.65, 1.0, flow * 0.45 + filaments * 0.55);
                half pulse = 0.91 + 0.09 * sin(time * 1.5);

                // Attenuate fog drawn behind the column, while keeping its light and soft edges.
                half coverage = _Tint.a * _Visibility * ends * sides * intersection * nearFade;
                half alpha = coverage * saturate(_Opacity * 4.45);
                half3 glow = _Tint.rgb * coverage * _Opacity * (0.72 + 0.63 * movement * pulse);
                return half4(glow, alpha);
            }
            ENDHLSL
        }
    }
}
