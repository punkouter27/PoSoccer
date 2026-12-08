Shader "PoSoccer/VolumetricBeam"
{
    // Item 15: Volumetric Floodlight Mist Cones & Stadium Atmosphere.
    // Budget: 1 single-mesh additive pass (4 corner cones), <= 36 ALU, 2-octave scrolled mist.
    Properties
    {
        _BeamColor ("Beam Color", Color) = (0.85, 0.93, 1.0, 1.0)
        _Density ("Mist Density", Range(0, 1)) = 0.24
    }
    SubShader
    {
        Tags { "Queue" = "Transparent+4" "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" }
        Blend One One
        Cull Off
        ZWrite Off

        Pass
        {
            Name "VolumetricBeam2D"
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; half4 color : COLOR; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; half4 color : COLOR; };

            CBUFFER_START(UnityPerMaterial)
                half4 _BeamColor;
                half _Density;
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
                // uv.y = distance along beam from tower (0) to pitch center (1)
                // uv.x = across cone (0..1)
                float across = abs(IN.uv.x * 2.0 - 1.0);
                float coneWidth = lerp(0.18, 1.0, IN.uv.y);
                float radial = saturate(1.0 - across / max(0.05, coneWidth));
                radial *= radial;

                float along = saturate(1.0 - IN.uv.y) * smoothstep(0.0, 0.12, IN.uv.y);

                // 2-octave scrolled atmospheric fog filaments.
                float t = _Time.y * 0.35;
                float mist1 = sin(IN.uv.x * 9.0 + IN.uv.y * 6.0 - t) * 0.5 + 0.5;
                float mist2 = cos(IN.uv.x * 17.0 - IN.uv.y * 11.0 + t * 1.4) * 0.5 + 0.5;
                half mist = (half)(0.68 + 0.32 * (mist1 * 0.6 + mist2 * 0.4));

                half3 col = _BeamColor.rgb * IN.color.rgb * (half)(radial * along) * mist * _Density;
                return half4(col, 1.0h);
            }
            ENDHLSL
        }
    }
}
