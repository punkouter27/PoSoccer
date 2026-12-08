Shader "PoSoccer/TurfFluidSheen"
{
    // Item 14: Animated Turf Dew, Directional Rain Streaks & Frost Micro-Glints.
    // Budget: 1 additive micro-pass, <= 32 ALU, zero extra texture lookups.
    Properties
    {
        _WeatherMode ("Weather Mode", Float) = 0
        _Intensity ("Intensity", Range(0, 1)) = 0.42
        _WindDir ("Wind Direction", Vector) = (0.3, -1.0, 0, 0)
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" }
        Blend One One
        Cull Off
        ZWrite Off

        Pass
        {
            Name "TurfFluidSheen2D"
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };

            CBUFFER_START(UnityPerMaterial)
                float _WeatherMode;
                half _Intensity;
                float4 _WindDir;
            CBUFFER_END

            half Hash21(float2 p)
            {
                p = frac(p * float2(234.34, 435.345));
                p += dot(p, p + 34.23);
                return frac(p.x * p.y);
            }

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = IN.uv;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                if (_WeatherMode < 0.5) return half4(0, 0, 0, 0);

                float t = _Time.y;
                half3 outCol = half3(0, 0, 0);

                if (_WeatherMode < 1.5)
                {
                    // Wet rain runoff sheen + specular puddle glints.
                    float2 flow = IN.uv * float2(18.0, 28.0) - _WindDir.xy * (t * 0.9);
                    half glint = pow(Hash21(floor(flow)), 6.0h);
                    float wave = sin(IN.uv.x * 24.0 + IN.uv.y * 16.0 - t * 2.2) * 0.5 + 0.5;
                    outCol = half3(0.45h, 0.72h, 0.98h) * (glint * 0.55h + (half)wave * 0.08h);
                }
                else if (_WeatherMode < 2.5)
                {
                    // Muddy standing-water pools.
                    float pool = sin(IN.uv.x * 11.0 + 1.2) * cos(IN.uv.y * 15.0 - 0.7);
                    half sheen = saturate((half)(pool - 0.35)) * 0.22h;
                    outCol = half3(0.48h, 0.42h, 0.32h) * sheen;
                }
                else
                {
                    // Snowy crystalline frost micro-facets.
                    half sparkle = pow(Hash21(floor(IN.uv * 95.0) + floor(t * 2.0) * 0.13), 10.0h);
                    outCol = half3(0.85h, 0.94h, 1.0h) * sparkle * 0.85h;
                }

                return half4(outCol * _Intensity, 1.0h);
            }
            ENDHLSL
        }
    }
}
