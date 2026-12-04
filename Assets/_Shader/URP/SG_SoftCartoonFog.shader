Shader "Shader Graphs/SG_SoftCartoonFog"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        [HideInInspector] _RendererColor ("RendererColor", Color) = (1,1,1,1)
        [HideInInspector] _Flip ("Flip", Vector) = (1,1,1,1)

        _FogColor ("Fog Color", Color) = (0.72, 0.78, 0.86, 1)
        _Opacity ("Opacity", Range(0, 1)) = 0.4
        _NoiseScale ("Noise Scale", Float) = 4
        _NoiseStrength ("Noise Strength", Range(0, 1)) = 0.35
        _ScrollSpeed ("Horizontal Scroll Speed", Float) = 0.15
        _EdgeSoftness ("Edge Softness", Range(0.001, 0.5)) = 0.18
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "RenderType" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "CanUseSpriteAtlas" = "True"
            "IgnoreProjector" = "True"
        }

        Cull Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            Name "SpriteUnlit2D"
            Tags { "LightMode" = "Universal2D" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                float4 _FogColor;
                float4 _RendererColor;
                float _Opacity;
                float _NoiseScale;
                float _NoiseStrength;
                float _ScrollSpeed;
                float _EdgeSoftness;
            CBUFFER_END

            float2 UnityHash22(float2 p)
            {
                p = float2(dot(p, float2(127.1, 311.7)), dot(p, float2(269.5, 183.3)));
                return -1.0 + 2.0 * frac(sin(p) * 43758.5453123);
            }

            float SimpleNoise(float2 uv)
            {
                float2 i = floor(uv);
                float2 f = frac(uv);

                float2 u = f * f * (3.0 - 2.0 * f);

                float a = dot(UnityHash22(i + float2(0.0, 0.0)), f - float2(0.0, 0.0));
                float b = dot(UnityHash22(i + float2(1.0, 0.0)), f - float2(1.0, 0.0));
                float c = dot(UnityHash22(i + float2(0.0, 1.0)), f - float2(0.0, 1.0));
                float d = dot(UnityHash22(i + float2(1.0, 1.0)), f - float2(1.0, 1.0));

                float noise = lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
                return noise * 0.5 + 0.5; // remap to 0..1
            }

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);

                output.positionHCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = TRANSFORM_TEX(input.uv, _MainTex);
                output.color = input.color * _RendererColor;
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);

                float2 uv = input.uv;

                // Horizontal scrolling procedural noise (UV + Time).
                float2 noiseUV = uv * max(_NoiseScale, 0.001);
                noiseUV.x += _Time.y * _ScrollSpeed;
                float noise = SimpleNoise(noiseUV);

                // Soft silhouette/edge mask: fades near sprite edges to avoid hard rectangular borders.
                float2 edgeDist = min(uv, 1.0 - uv);
                float edgeMask = smoothstep(0.0, _EdgeSoftness, edgeDist.x) * smoothstep(0.0, _EdgeSoftness, edgeDist.y);
                edgeMask = saturate(edgeMask);

                // Blend base fog with noise variation.
                float fogBody = lerp(1.0, noise, saturate(_NoiseStrength));

                // Sprite texture alpha can be used as an additional shape mask while preserving tint/alpha behavior.
                half4 texSample = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv);
                half spriteAlpha = texSample.a * input.color.a;

                half alpha = saturate(fogBody * edgeMask * _Opacity) * spriteAlpha;

                half3 baseColor = _FogColor.rgb * input.color.rgb;
                return half4(baseColor, alpha);
            }
            ENDHLSL
        }
    }

    Fallback "Sprites/Default"
}