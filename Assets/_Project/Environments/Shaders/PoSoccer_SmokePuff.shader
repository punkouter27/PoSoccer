Shader "PoSoccer/SmokePuff"
{
    // Item 16: Bounded Soft-Smoke Pyrotechnic Flares & Cold-Breath Vapor Plumes.
    // Budget: 1 GPU-instanced transparent particle pass (max 96 quads), <= 34 ALU.
    Properties
    {
        _Softness ("Edge Softness", Range(0.2, 2.0)) = 0.85
        _RimBoost ("Floodlight Rim", Range(0, 1)) = 0.35
    }
    SubShader
    {
        Tags { "Queue" = "Transparent+6" "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" }
        Blend SrcAlpha OneMinusSrcAlpha
        Cull Off
        ZWrite Off

        Pass
        {
            Name "SmokePuff2D"
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; half4 color : COLOR; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; half4 color : COLOR; };

            CBUFFER_START(UnityPerMaterial)
                half _Softness;
                half _RimBoost;
            CBUFFER_END

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = IN.uv;
                OUT.color = IN.color;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                float2 p = IN.uv * 2.0 - 1.0;
                float r = length(p);
                if (r > 1.0) discard;

                // Procedural curl-like billow erosion driven by particle alpha (lifetime).
                float swirl = sin(p.x * 5.0 + _Time.y * 1.4) * cos(p.y * 5.0 - _Time.y * 1.1) * 0.16;
                half mask = saturate(1.0h - (half)((r + swirl) * _Softness));
                mask *= mask;

                // Subtle top-left floodlight rim highlight so smoke reads with volume.
                half rim = saturate((half)(-p.x * 0.4 + p.y * 0.6)) * _RimBoost;
                half3 col = saturate(IN.color.rgb + rim);
                return half4(col, mask * IN.color.a);
            }
            ENDHLSL
        }
    }
}
