Shader "PoSoccer/FluidAdvect"
{
    // Item 13: 2D Semi-Lagrangian Fluid Advection & Puddle Wake Surface.
    // Budget: 1 combined advect + curl-damping ping-pong step @ 30 Hz (96x144), <= 48 ALU.
    Properties
    {
        _MainTex ("Fluid State (RG=Vel, B=Wake, A=Spec)", 2D) = "black" {}
        _Dt ("Timestep", Range(0.005, 0.08)) = 0.033
        _Damping ("Viscosity Damping", Range(0.85, 0.995)) = 0.94
        _StampCount ("Wake Count", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        Cull Off ZWrite Off ZTest Always

        Pass
        {
            Name "SemiLagrangianAdvect"
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            CBUFFER_START(UnityPerMaterial)
                float _Dt;
                float _Damping;
                float _StampCount;
            CBUFFER_END

            // _WakePosVel[i] = (uvX, uvY, velX, velY)
            float4 _WakePosVel[10];

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = IN.uv;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                half4 cur = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, IN.uv);
                float2 vel = (cur.rg * 2.0 - 1.0);

                // Semi-Lagrangian backward streamline advection.
                float2 backUv = saturate(IN.uv - vel * _Dt * 0.22);
                half4 adv = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, backUv);
                float2 newVel = (adv.rg * 2.0 - 1.0) * _Damping;
                float wake = adv.b * (_Damping * 0.99);

                // Inject player & ball hydrodynamic wakes.
                int count = (int)_StampCount;
                [loop]
                for (int i = 0; i < 10; i++)
                {
                    if (i >= count) break;
                    float2 d = IN.uv - _WakePosVel[i].xy;
                    float distSq = dot(d, d);
                    float w = exp(-distSq * 1650.0);
                    newVel += _WakePosVel[i].zw * w * 0.45;
                    wake = saturate(wake + w * length(_WakePosVel[i].zw) * 0.65);
                }

                newVel = clamp(newVel, -1.0, 1.0);
                half2 packedVel = (half2)(newVel * 0.5 + 0.5);
                half specAlpha = saturate((half)wake * 0.55h);
                return half4(packedVel.x, packedVel.y, (half)wake, specAlpha);
            }
            ENDHLSL
        }
    }
}
