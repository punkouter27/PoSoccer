Shader "PoSoccer/TurfSim"
{
    Properties
    {
        _MainTex ("Prev Sim", 2D) = "black" {}
        _Decay ("Decay", Range(0.95, 1.0)) = 0.996
        _StampCount ("Stamp Count", Float) = 0
        _WeatherMode ("Weather Mode", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        Cull Off ZWrite Off ZTest Always

        Pass
        {
            Name "TurfSimStep"
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            CBUFFER_START(UnityPerMaterial)
                float _Decay;
                float _StampCount;
                float _WeatherMode;
            CBUFFER_END

            // Up to 10 dynamic stamps per frame: (uvX, uvY, radiusUV, intensity)
            float4 _Stamps[10];

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = IN.uv;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                // Channels: R = wear/rut depth, G = puddle ripple wave, B = snow trench, A = display alpha
                half4 prev = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, IN.uv);
                half wear = prev.r * (half)_Decay;
                half ripple = prev.g * 0.91h;
                half snow = prev.b * 0.9985h;

                int count = (int)_StampCount;
                [loop]
                for (int i = 0; i < 10; i++)
                {
                    if (i >= count) break;
                    float2 d = IN.uv - _Stamps[i].xy;
                    float r = max(0.004, _Stamps[i].z);
                    float dist = length(d) / r;
                    float falloff = saturate(1.0 - dist);
                    float amt = falloff * falloff * _Stamps[i].w;
                    wear = saturate(wear + (half)(amt * 0.45));
                    // Ring wave for wet puddles
                    float ring = exp(-pow(abs(dist - 0.72) * 5.0, 2.0)) * _Stamps[i].w;
                    ripple = saturate(ripple + (half)(ring * 0.6));
                    snow = saturate(snow + (half)(amt * 0.65));
                }

                // Weather-adaptive visual channel encoding for direct display.
                half visAlpha = 0.0h;
                if (_WeatherMode < 0.5) visAlpha = wear * 0.32h;
                else if (_WeatherMode < 1.5) visAlpha = max(wear * 0.25h, ripple * 0.48h);
                else if (_WeatherMode < 2.5) visAlpha = wear * 0.52h;
                else visAlpha = snow * 0.45h;

                return half4(wear, ripple, snow, saturate(visAlpha));
            }
            ENDHLSL
        }
    }
}
