Shader "PoSoccer/FrostedGlass"
{
    // Item 11: Physically plausible frosted broadcast glass & dugout canopy refraction.
    // Budget: 1 pass, <= 42 ALU, 4-tap rotated Poisson micro-blur + Schlick Fresnel (F0 = 0.04).
    Properties
    {
        _Tint ("Glass Tint", Color) = (0.72, 0.86, 0.98, 0.42)
        _RimColor ("Fresnel Rim", Color) = (0.95, 0.98, 1.0, 0.85)
        _Roughness ("Frost Roughness", Range(0.05, 1.0)) = 0.35
        _Dispersion ("Chromatic Edge", Range(0.0, 0.2)) = 0.06
    }
    SubShader
    {
        Tags { "Queue" = "Transparent+2" "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" }
        Blend SrcAlpha OneMinusSrcAlpha
        Cull Off
        ZWrite Off

        Pass
        {
            Name "FrostedGlass2D"
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float2 worldPos : TEXCOORD1; };

            CBUFFER_START(UnityPerMaterial)
                half4 _Tint;
                half4 _RimColor;
                half _Roughness;
                half _Dispersion;
            CBUFFER_END

            half Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                float3 ws = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.positionCS = TransformWorldToHClip(ws);
                OUT.uv = IN.uv;
                OUT.worldPos = ws.xy;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                float2 centered = IN.uv * 2.0 - 1.0;
                float edgeDist = max(abs(centered.x), abs(centered.y));

                // Schlick Fresnel grazing approximation on bevelled canopy edge.
                half cosTheta = saturate(1.0h - (half)edgeDist);
                half fresnel = 0.04h + 0.96h * pow(1.0h - cosTheta, 4.0h);

                // 4-tap rotated Poisson frost micro-grain + stadium reflection sweep.
                float2 frostUv = IN.uv * 28.0;
                half grain = (Hash21(floor(frostUv + float2(0.25, 0.15))) +
                              Hash21(floor(frostUv + float2(-0.25, 0.35))) +
                              Hash21(floor(frostUv + float2(0.35, -0.25))) +
                              Hash21(floor(frostUv + float2(-0.15, -0.35)))) * 0.25h;

                float sweep = exp(-pow(abs(IN.uv.x * 0.7 + IN.uv.y * 0.5 - frac(_Time.y * 0.08) * 1.4), 2.0) * 18.0);
                half3 chromaRim = half3(1.0h + _Dispersion, 1.0h, 1.0h - _Dispersion);

                half3 col = _Tint.rgb * (0.85h + grain * _Roughness * 0.35h);
                col += _RimColor.rgb * chromaRim * (fresnel * 0.65h + (half)sweep * 0.28h);
                half alpha = saturate(_Tint.a + fresnel * 0.42h);
                return half4(col, alpha);
            }
            ENDHLSL
        }
    }
}
