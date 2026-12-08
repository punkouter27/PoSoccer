Shader "PoSoccer/RefractionLens"
{
    // Item 12: Physical Goal-Shockwave & Heat-Haze Refraction Lens Ring.
    // Budget: 1 pass (enabled only during ~0.7 s impact events), <= 38 ALU, chromatic dispersion rim.
    Properties
    {
        _RingColor ("Ring Color", Color) = (0.4, 0.75, 1.0, 1.0)
        _Progress ("Progress", Range(0, 1)) = 0.0
        _Thickness ("Ring Thickness", Range(0.02, 0.35)) = 0.14
        _Dispersion ("Chromatic Split", Range(0.0, 0.12)) = 0.045
    }
    SubShader
    {
        Tags { "Queue" = "Transparent+5" "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" }
        Blend One One
        Cull Off
        ZWrite Off

        Pass
        {
            Name "RefractionLens2D"
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };

            CBUFFER_START(UnityPerMaterial)
                half4 _RingColor;
                half _Progress;
                half _Thickness;
                half _Dispersion;
            CBUFFER_END

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = IN.uv;
                return OUT;
            }

            half RingBand(float dist, float radius, float width)
            {
                float d = (dist - radius) / max(0.01, width);
                return (half)exp(-d * d * 4.5);
            }

            half4 frag(Varyings IN) : SV_Target
            {
                float2 p = IN.uv * 2.0 - 1.0;
                float r = length(p);
                float angle = atan2(p.y, p.x);

                // Analytic heat-haze radial ripple perturbation.
                float haze = sin(angle * 12.0 + _Time.y * 14.0) * 0.012 * (1.0 - _Progress);
                float waveRadius = lerp(0.08, 0.92, _Progress);

                // RGB chromatic dispersion bands mimicking refractive wave crest.
                half bandR = RingBand(r + haze, waveRadius + _Dispersion, _Thickness);
                half bandG = RingBand(r + haze, waveRadius, _Thickness);
                half bandB = RingBand(r + haze, waveRadius - _Dispersion, _Thickness);

                half fade = saturate(1.0h - _Progress);
                fade *= fade;
                half3 col = half3(bandR, bandG, bandB) * lerp(half3(1, 1, 1), _RingColor.rgb, 0.65h) * fade * 0.95h;
                return half4(col, 1.0h);
            }
            ENDHLSL
        }
    }
}
